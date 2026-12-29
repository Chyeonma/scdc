using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal sealed class MessageMutator(IMessageData data, IMessagingAuthority access, IMessagingProfiles profiles, TimeProvider clock, IContentDetector? detector = null) : IMessageMutator
{
    public async Task<Result<MessageResponse>> MutateAsync(MutateMessage command, CancellationToken token)
    {
        try
        {
            var review = new Review();
            if (!command.Delete && TextContent.Validate(command.Content) is { Error: null, Content: { } text })
                review = await Review.CheckAsync(detector, text, null, command.Confirmed, token);
            var permit = await access.AcquireAsync(new(command.ActorId, command.SessionId, command.SecurityStamp, command.AccessExpiresAt),
                command.Delete ? IdentityPurpose.DmDeleteOwn : IdentityPurpose.DmEditOwn, command.ConversationId, token);
            var people = await profiles.ReadAsync(new[] { command.ActorId }, token);
            await using var owner = await data.BeginAsync(permit, token);
            if (command.Kind == ConversationKind.Group)
            {
                if (await data.LockGroupAsync(command.ActorId, command.ConversationId, true, token) is null) return Missing();
            }
            else
            {
            var pair = await data.ReadPairAsync(command.ConversationId, token);
            if (pair == null || pair.UserLowId != command.ActorId && pair.UserHighId != command.ActorId) return Missing();
            await data.LockSpaceAsync(command.ConversationId, true, token);
            var space = await data.HasActiveSpaceAsync(command.ConversationId, token);
            var members = await data.ReadMembersAsync(command.ConversationId, token);
            if (!space || members.Count != 2 || !members.Contains(pair.UserLowId) || !members.Contains(pair.UserHighId)) return Missing();
            }
            var message = await data.TrackMessageAsync(command.MessageId, command.ConversationId, token);
            if (message == null) return Missing();
            if (message.AuthorUserId != command.ActorId) return Fail(Error.Forbidden("AUTHOR_REQUIRED", "Only the author can change this message."));
            if (string.IsNullOrEmpty(command.ExpectedVersion) || command.ExpectedVersion[0] == '0'
                || !command.ExpectedVersion.All(c => c is >= '0' and <= '9')
                || !BigInteger.TryParse(command.ExpectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var expected))
                return Fail(Error.Validation("Common.ValidationFailed", "expectedVersion must be a positive decimal string."));
            if (!command.Delete && message.DeletedAt != null) return Fail(Error.Conflict("MESSAGE_DELETED", "This message was deleted."));
            if (message.DeletedAt == null)
            {
                if (expected != message.Version) return Fail(Error.Conflict("VERSION_CONFLICT", "Reload the current message before changing it."));
                string? content = null;
                if (!command.Delete)
                {
                    var validated = TextContent.Validate(command.Content);
                    if (validated.Error != null) return Fail(validated.Error);
                    if (message.Action is "IMAGE" or "HIDE")
                        return Fail(Error.Validation("IMAGE_EDIT_DISABLED", "Send the image again to change the caption."));
                    if (review.Error is not null) return Fail(review.Error);
                    content = validated.Content;
                }
                if (command.Delete || message.Content != content)
                {
                    if (message.Version == int.MaxValue) return Unavailable();
                    var time = clock.GetUtcNow();
                    // PostgreSQL stores microseconds; return the same timestamp on a later no-op/replay.
                    var now = new DateTimeOffset(time.Ticks - time.Ticks % 10, time.Offset); message.Version++;
                    message.Content = content;
                    review.Apply(message);
                    if (command.Delete) message.DeletedAt = now;
                    else message.EditedAt = now;
                    data.Add(new MessageOutbox
                    {
                        Id = Guid.CreateVersion7(),
                        AggregateId = message.Id,
                        AggregateVersion = message.Version,
                        SpaceId = message.SpaceId,
                        OccurredAt = now,
                        AvailableAt = now,
                        Payload = JsonSerializer.Serialize(new
                        {
                            messageId = message.Id,
                            conversationId = message.SpaceId,
                            version = message.Version.ToString(CultureInfo.InvariantCulture)
                        })
                    });
                    await data.SaveAsync(token);
                }
            }
            var response = new MessageResponse(message.Id, message.SpaceId, people[command.ActorId], message.ClientMessageId,
                message.ConversationSequence.ToString(CultureInfo.InvariantCulture), message.Version.ToString(CultureInfo.InvariantCulture),
                message.DeletedAt == null ? message.Content : null, message.CreatedAt, message.EditedAt, message.DeletedAt, Moderation: message.Action);
            await owner.CommitAsync(token); return Result.Success(response);

        }
        catch (MessagingAccessFailure e) { return Fail(e.Error); }
        catch (MessagingUnavailableException) { return Unavailable(); }
    }
    private static Result<MessageResponse> Fail(Error e) => Result.Failure<MessageResponse>(e);
    private static Result<MessageResponse> Missing() => Fail(Error.NotFound("RESOURCE_NOT_FOUND", "The requested message is not available."));
    private static Result<MessageResponse> Unavailable() => Fail(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request."));
}
