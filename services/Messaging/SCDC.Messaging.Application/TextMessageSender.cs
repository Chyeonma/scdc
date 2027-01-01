using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal sealed class TextMessageSender(IMessageData data, IMessagingAuthority access, IMessagingProfiles profiles, IMessageFingerprints fingerprints, TimeProvider clock, IContentDetector? detector = null) : ITextMessageSender
{
    public async Task<Result<MessageResponse>> SendAsync(SendTextMessage command, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await SendOnceAsync(command, cancellationToken); }
            catch (MessagingTransactionTimeoutException) when (attempt == 0 && !cancellationToken.IsCancellationRequested)
            {
                // SQLSTATE 25P04 confirms the transaction was aborted. Keep the client ID.
                data.ClearChanges();
            }
            catch (MessagingLockContentionException) when (attempt < 2)
            {
                // PostgreSQL confirmed a lock timeout and rolled the transaction back.
                // Re-read hints and acquire a fresh permit; never retry ambiguous connection/commit failures.
                data.ClearChanges();
            }
            catch (MessagingUnavailableException) { return Unavailable(); }
        }
    }

    private async Task<Result<MessageResponse>> SendOnceAsync(SendTextMessage command, CancellationToken cancellationToken)
    {
        try
        {
            var actor = new AuthenticatedSession(command.ActorId, command.SessionId, command.SecurityStamp, command.AccessExpiresAt);
            var group = command.Kind == ConversationKind.Group;
            var hint = group ? null : await data.ReadPairAsync(command.ConversationId, cancellationToken);
            var belongsHint = hint is not null && (hint.UserLowId == command.ActorId || hint.UserHighId == command.ActorId);
            var peerHint = belongsHint ? (hint!.UserLowId == command.ActorId ? hint.UserHighId : hint.UserLowId) : (Guid?)null;
            var replayHint = await data.HasSendOperationAsync(command.ConversationId, command.ActorId, command.ClientMessageId, cancellationToken);
            // Never wait for inference inside the fenced transaction. A replay reuses its stored decision.
            Review? review = null;
            if (!replayHint && (group || belongsHint) && TextContent.Validate(command.Content) is { Error: null, Content: { } body })
                review = await Review.CheckAsync(detector, body, command.Image, command.Confirmed, cancellationToken);
            var purpose = group ? IdentityPurpose.DmRead : !belongsHint ? IdentityPurpose.DmRead : replayHint ? IdentityPurpose.DmReplay : IdentityPurpose.DmSendNew;
            IdentityPermit permit;
            try
            {
                permit = await access.AcquireAsync(actor, purpose, command.ConversationId, cancellationToken, purpose == IdentityPurpose.DmSendNew ? peerHint : null);
            }
            catch (MessagingAccessFailure e) when (purpose == IdentityPurpose.DmSendNew && e.Error.Code == "RESOURCE_NOT_FOUND")
            {
                // A concurrent request may have committed this operation before the peer became unavailable.
                // Reclassify only an existing operation; the transaction still forbids creating with a replay permit.
                if (!await data.HasSendOperationAsync(command.ConversationId, command.ActorId, command.ClientMessageId, cancellationToken)) throw;
                permit = await access.AcquireAsync(actor, IdentityPurpose.DmReplay, command.ConversationId, cancellationToken);
            }
            var people = await profiles.ReadAsync(new[] { command.ActorId }, cancellationToken);
            await using var owner = await data.BeginAsync(permit, cancellationToken);
            ChatSpace? space;
            if (group)
            {
                space = await data.LockGroupAsync(command.ActorId, command.ConversationId, true, cancellationToken);
                if (space is null) return NotFound();
            }
            else
            {
            // Revalidate the local hint under the owner transaction before taking the space lock.
            var pair = await data.ReadPairAsync(command.ConversationId, cancellationToken);
            var belongs = pair is not null && (pair.UserLowId == command.ActorId || pair.UserHighId == command.ActorId);
            var peer = belongs ? (pair!.UserLowId == command.ActorId ? pair.UserHighId : pair.UserLowId) : command.ActorId;
            if (!belongs) return NotFound();
            if (peerHint != peer) return Fail(Error.Conflict("ACCESS_CHANGED", "The conversation changed. Reload before sending."));
            await data.LockSpaceAsync(command.ConversationId, true, cancellationToken);
            space = await data.TrackActiveSpaceAsync(command.ConversationId, cancellationToken);
            var members = await data.ReadMembersAsync(command.ConversationId, cancellationToken);
            if (space is null || members.Count != 2 || !members.Contains(command.ActorId) || !members.Contains(peer)) return NotFound();
            }
            if (command.ClientMessageId == Guid.Empty || command.ClientMessageId.Version != 4)
                return Fail(Error.Validation("Common.ValidationFailed", "clientMessageId must be a UUID v4."));
            var validated = TextContent.Validate(command.Content);
            if (validated.Error is not null) return Fail(validated.Error);
            var content = validated.Content!;
            // NUL is excluded by TextContent. Preserve fingerprints for all existing text-only sends.
            var fingerprintInput = Review.FingerprintInput(content, command.Image);
            var operation = await data.ReadSendOperationAsync(command.ConversationId, command.ActorId, command.ClientMessageId, cancellationToken);
            TextMessage message;
            MessageReply? reply = null;
            if (operation is not null)
            {
                if (operation.FingerprintVersion != 1 || operation.KeyId is null || operation.Fingerprint is null)
                    return Fail(Error.Conflict("OPERATION_UNVERIFIABLE", "This operation has no verifiable original fingerprint."));
                var hash = fingerprints.Compute(operation.KeyId, command.ConversationId, command.ActorId, command.ClientMessageId, fingerprintInput);
                if (hash is null) return KeyUnavailable();
                if (!CryptographicOperations.FixedTimeEquals(hash, operation.Fingerprint))
                    return Fail(Error.Conflict("OPERATION_CONFLICT", "This clientMessageId was used for different content."));
                message = await data.ReadReplayedMessageAsync(operation.MessageId, command.ConversationId, cancellationToken);
                if (message.ReplyToMessageId != command.ReplyToMessageId)
                    return Fail(Error.Conflict("OPERATION_CONFLICT", "This clientMessageId was used for a different reply target."));
            }
            else
            {
                if (permit.Request.Purpose != (group ? IdentityPurpose.DmRead : IdentityPurpose.DmSendNew)) return Fail(Error.Conflict("ACCESS_CHANGED", "The original operation changed. Reconcile before sending."));
                if (review is null) return Unavailable();
                if (review.Error is not null) return Fail(review.Error);
                var keyId = fingerprints.ActiveKeyId;
                var hash = fingerprints.Compute(keyId, command.ConversationId, command.ActorId, command.ClientMessageId, fingerprintInput);
                if (hash is null) return KeyUnavailable();
                if (command.ReplyToMessageId is Guid parent)
                {
                    reply = (await data.ReadRepliesAsync(space.Id, [parent], cancellationToken)).GetValueOrDefault(parent);
                    if (reply is null || reply.IsDeleted) return Fail(Error.NotFound("REPLY_TARGET_NOT_FOUND", "The message being replied to is not available."));
                }
                if (space.LastMessageSequence == long.MaxValue) return Unavailable();
                var now = clock.GetUtcNow();
                message = new TextMessage
                {
                    Id = Guid.CreateVersion7(),
                    SpaceId = space.Id,
                    AuthorUserId = command.ActorId,
                    ClientMessageId = command.ClientMessageId,
                    Content = content,
                    ReplyToMessageId = command.ReplyToMessageId,
                    CreatedAt = now,
                    ConversationSequence = (space.LastMessageSequence ?? 0) + 1
                };
                review.Apply(message);
                data.Add(message);
                await data.SaveAsync(cancellationToken);
                data.Add(new SendOperation
                {
                    SpaceId = space.Id,
                    AuthorUserId = command.ActorId,
                    ClientMessageId = command.ClientMessageId,
                    MessageId = message.Id,
                    FingerprintVersion = 1,
                    KeyId = keyId,
                    Fingerprint = hash,
                    CreatedAt = now
                });
                data.Add(new MessageOutbox
                {
                    Id = Guid.CreateVersion7(),
                    AggregateId = message.Id,
                    SpaceId = space.Id,
                    OccurredAt = now,
                    AvailableAt = now,
                    Payload = JsonSerializer.Serialize(new { messageId = message.Id, conversationId = space.Id, version = "1" })
                });
                space.LastMessageSequence = message.ConversationSequence;
                space.LastMessageId = message.Id;
                space.LastActivityAt = now;
                await data.SaveAsync(cancellationToken);
            }
            if (message.ReplyToMessageId is Guid replyId && reply is null)
                reply = (await data.ReadRepliesAsync(message.SpaceId, [replyId], cancellationToken)).GetValueOrDefault(replyId);
            var response = new MessageResponse(message.Id, message.SpaceId, people[command.ActorId], message.ClientMessageId,
                message.ConversationSequence.ToString(CultureInfo.InvariantCulture), message.Version.ToString(CultureInfo.InvariantCulture),
                message.Content, message.CreatedAt, message.EditedAt, message.DeletedAt, Reply: message.DeletedAt is null ? reply : null, Moderation: message.Action);
            await owner.CommitAsync(cancellationToken);
            return Result.Success(response);

        }
        catch (MessagingAccessFailure e) { return Fail(e.Error); }
    }
    private static Result<MessageResponse> Fail(Error error) => Result.Failure<MessageResponse>(error);
    private static Result<MessageResponse> NotFound() => Fail(Error.NotFound("RESOURCE_NOT_FOUND", "The requested conversation is not available."));
    private static Result<MessageResponse> Unavailable() => Fail(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request. Please try again."));
    private static Result<MessageResponse> KeyUnavailable() => Fail(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation fingerprint key is not available."));
}
