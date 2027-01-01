using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal sealed class ChannelMessageSender(
    IChannelMessageData data,
    IMessagingChannelAuthority access,
    IMessagingProfiles profiles,
    IMessageFingerprints fingerprints,
    TimeProvider clock,
    IContentDetector? detector = null) : IChannelMessageSender
{
    public async Task<Result<ChannelMessageResponse>> SendAsync(SendChannelMessage command, CancellationToken cancellationToken)
    {
        if (command.ServerId == Guid.Empty || command.ChannelId == Guid.Empty)
            return Fail(Error.Validation("Common.ValidationFailed", "serverId and channelId are required."));

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await SendOnceAsync(command, cancellationToken);
            }
            catch (MessagingLockContentionException) when (attempt < 2)
            {
                // PostgreSQL confirmed a lock timeout and rolled the transaction back.
                // Re-read operation hints and acquire fresh permits; never retry ambiguous connection/commit failures.
                data.ClearChanges();
            }
            catch (MessagingLockContentionException)
            {
                return Unavailable();
            }
        }
    }

    private async Task<Result<ChannelMessageResponse>> SendOnceAsync(SendChannelMessage command, CancellationToken cancellationToken)
    {
        try
        {
            var actor = new AuthenticatedSession(command.ActorId, command.SessionId, command.SecurityStamp, command.AccessExpiresAt);
            var replayHint = command.ClientMessageId != Guid.Empty && command.ClientMessageId.Version == 4
                && await data.HasSendOperationAsync(command.ChannelId, command.ActorId, command.ClientMessageId, cancellationToken);
            // Run inference before the short-lived access permits and database locks.
            Review? review = null;
            if (!replayHint && TextContent.Validate(command.Content) is { Error: null, Content: { } body })
                review = await Review.CheckAsync(detector, body, command.Image, command.Confirmed, cancellationToken);
            var purpose = replayHint ? IdentityPurpose.ChannelReplay : IdentityPurpose.ChannelSend;

            var (identityPermit, communityPermit) = await access.AcquireAsync(
                actor,
                purpose,
                command.ServerId,
                command.ChannelId,
                cancellationToken);

            var people = await profiles.ReadAsync([command.ActorId], cancellationToken);
            if (!people.TryGetValue(command.ActorId, out var authorProfile))
                return Unavailable();

            await using var owner = await data.BeginChannelAsync(identityPermit, communityPermit, cancellationToken);
            var space = await data.LockChannelSpaceAsync(command.ServerId, command.ChannelId, writer: true, cancellationToken);
            if (space is null) return NotFound();

            if (command.ClientMessageId == Guid.Empty || command.ClientMessageId.Version != 4)
                return Fail(Error.Validation("Common.ValidationFailed", "clientMessageId must be a UUID v4."));
            if (command.ReplyToMessageId is not null)
                return Fail(Error.Validation("Common.ValidationFailed", "Channel message replies are not supported in v1."));

            var validated = TextContent.Validate(command.Content);
            if (validated.Error is not null) return Fail(validated.Error);
            var content = validated.Content!;
            var fingerprintInput = Review.FingerprintInput(content, command.Image);

            var operation = await data.ReadSendOperationAsync(space.Id, command.ActorId, command.ClientMessageId, cancellationToken);
            TextMessage message;
            if (operation is not null)
            {
                if (operation.FingerprintVersion != 1 || operation.KeyId is null || operation.Fingerprint is null)
                    return Fail(Error.Conflict("OPERATION_UNVERIFIABLE", "This operation has no verifiable original fingerprint."));

                var hash = fingerprints.Compute(operation.KeyId, space.Id, command.ActorId, command.ClientMessageId, fingerprintInput);
                if (hash is null) return KeyUnavailable();
                if (!CryptographicOperations.FixedTimeEquals(hash, operation.Fingerprint))
                    return Fail(Error.Conflict("OPERATION_CONFLICT", "This clientMessageId was used for different content."));

                message = await data.ReadReplayedMessageAsync(operation.MessageId, space.Id, cancellationToken);
            }
            else
            {
                if (identityPermit.Request.Purpose != IdentityPurpose.ChannelSend
                    || communityPermit.Request.Purpose != IdentityPurpose.ChannelSend)
                    return Fail(Error.Conflict("ACCESS_CHANGED", "The original operation changed. Reconcile before sending."));

                if (review is null) return Unavailable();
                if (review.Error is not null) return Fail(review.Error);
                var keyId = fingerprints.ActiveKeyId;
                var hash = fingerprints.Compute(keyId, space.Id, command.ActorId, command.ClientMessageId, fingerprintInput);
                if (hash is null) return KeyUnavailable();
                if (space.LastMessageSequence == long.MaxValue) return Unavailable();

                var now = clock.GetUtcNow();
                message = new TextMessage
                {
                    Id = Guid.CreateVersion7(),
                    SpaceId = space.Id,
                    AuthorUserId = command.ActorId,
                    ClientMessageId = command.ClientMessageId,
                    Content = content,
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
                    EventType = "Messaging.ChannelMessageChanged",
                    AggregateType = "Message",
                    AggregateId = message.Id,
                    AggregateVersion = 1,
                    SpaceId = space.Id,
                    OccurredAt = now,
                    AvailableAt = now,
                    Payload = JsonSerializer.Serialize(new
                    {
                        messageId = message.Id,
                        serverId = command.ServerId,
                        channelId = space.Id,
                        version = "1"
                    })
                });
                space.LastMessageSequence = message.ConversationSequence;
                space.LastMessageId = message.Id;
                space.LastActivityAt = now;
                await data.SaveAsync(cancellationToken);
            }

            var response = new ChannelMessageResponse(
                message.Id,
                space.Id,
                authorProfile,
                message.ClientMessageId,
                message.ConversationSequence.ToString(CultureInfo.InvariantCulture),
                message.Version.ToString(CultureInfo.InvariantCulture),
                message.DeletedAt is null ? message.Content : null,
                message.CreatedAt,
                message.EditedAt,
                message.DeletedAt, message.Action);

            await owner.CommitAsync(cancellationToken);
            return Result.Success(response);
        }
        catch (MessagingAccessFailure failure)
        {
            return Fail(failure.Error);
        }
        catch (MessagingUnavailableException failure) when (failure is not MessagingLockContentionException)
        {
            return Unavailable();
        }
    }

    private static Result<ChannelMessageResponse> Fail(Error error) => Result.Failure<ChannelMessageResponse>(error);
    private static Result<ChannelMessageResponse> NotFound() =>
        Fail(Error.NotFound("RESOURCE_NOT_FOUND", "The requested channel is not available."));
    private static Result<ChannelMessageResponse> Unavailable() =>
        Fail(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request. Please try again."));
    private static Result<ChannelMessageResponse> KeyUnavailable() =>
        Fail(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation fingerprint key is not available."));
}
