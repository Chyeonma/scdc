using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal sealed class ChannelMessageMutator(
    IChannelMessageData data,
    IMessagingChannelAuthority access,
    IMessagingProfiles profiles,
    TimeProvider clock,
    IContentDetector? detector = null) : IChannelMessageMutator
{
    public async Task<Result<ChannelMessageResponse>> MutateAsync(MutateChannelMessage command, CancellationToken cancellationToken)
    {
        if (command.ServerId == Guid.Empty || command.ChannelId == Guid.Empty || command.MessageId == Guid.Empty)
            return Fail(Error.Validation("Common.ValidationFailed", "serverId, channelId and messageId are required."));

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await MutateOnceAsync(command, cancellationToken);
            }
            catch (MessagingLockContentionException) when (attempt < 2)
            {
                // PostgreSQL confirmed a lock timeout and rolled the transaction back.
                // Re-acquire fresh permits and re-read current message version; never retry ambiguous commit failures.
                data.ClearChanges();
            }
            catch (MessagingLockContentionException)
            {
                return Unavailable();
            }
        }
    }

    private async Task<Result<ChannelMessageResponse>> MutateOnceAsync(MutateChannelMessage command, CancellationToken cancellationToken)
    {
        try
        {
            var actor = new AuthenticatedSession(command.ActorId, command.SessionId, command.SecurityStamp, command.AccessExpiresAt);
            var review = new Review();
            if (!command.Delete && TextContent.Validate(command.Content) is { Error: null, Content: { } body })
                review = await Review.CheckAsync(detector, body, null, command.Confirmed, cancellationToken);
            var purpose = command.Delete ? IdentityPurpose.ChannelDeleteOwn : IdentityPurpose.ChannelEditOwn;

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
            if (space is null) return Missing();

            var message = await data.TrackMessageAsync(command.MessageId, space.Id, cancellationToken);
            if (message is null || message.ClientMessageId == Guid.Empty || message.AuthorUserId == Guid.Empty)
                return Missing();

            if (message.AuthorUserId != command.ActorId)
                return Fail(Error.Forbidden("AUTHOR_REQUIRED", "Only the author can change this message."));

            if (string.IsNullOrEmpty(command.ExpectedVersion)
                || command.ExpectedVersion[0] == '0'
                || !command.ExpectedVersion.All(c => c is >= '0' and <= '9')
                || !BigInteger.TryParse(command.ExpectedVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var expected))
                return Fail(Error.Validation("Common.ValidationFailed", "expectedVersion must be a positive decimal string."));

            if (!command.Delete && message.DeletedAt is not null)
                return Fail(Error.Conflict("MESSAGE_DELETED", "This message was deleted."));

            if (message.DeletedAt is null)
            {
                if (expected != message.Version)
                    return Fail(Error.Conflict("VERSION_CONFLICT", "Reload the current message before changing it."));

                string? content = null;
                if (!command.Delete)
                {
                    var validated = TextContent.Validate(command.Content);
                    if (validated.Error is not null) return Fail(validated.Error);
                    if (message.Action is "IMAGE" or "HIDE")
                        return Fail(Error.Validation("IMAGE_EDIT_DISABLED", "Send the image again to change the caption."));
                    if (review.Error is not null) return Fail(review.Error);
                    content = validated.Content;
                }

                if (command.Delete || message.Content != content)
                {
                    if (message.Version == int.MaxValue) return Unavailable();

                    var time = clock.GetUtcNow();
                    // PostgreSQL stores microseconds; truncate sub-microsecond ticks for deterministic round-trips.
                    var now = new DateTimeOffset(time.Ticks - time.Ticks % 10, time.Offset);
                    message.Version++;
                    review.Apply(message);
                    message.Content = content;
                    if (command.Delete) message.DeletedAt = now;
                    else message.EditedAt = now;

                    data.Add(new MessageOutbox
                    {
                        Id = Guid.CreateVersion7(),
                        EventType = "Messaging.ChannelMessageChanged",
                        AggregateType = "Message",
                        AggregateId = message.Id,
                        AggregateVersion = message.Version,
                        SpaceId = space.Id,
                        OccurredAt = now,
                        AvailableAt = now,
                        Payload = JsonSerializer.Serialize(new
                        {
                            messageId = message.Id,
                            serverId = command.ServerId,
                            channelId = space.Id,
                            version = message.Version.ToString(CultureInfo.InvariantCulture)
                        })
                    });
                    await data.SaveAsync(cancellationToken);
                }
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
    private static Result<ChannelMessageResponse> Missing() =>
        Fail(Error.NotFound("RESOURCE_NOT_FOUND", "The requested message or channel is not available."));
    private static Result<ChannelMessageResponse> Unavailable() =>
        Fail(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request. Please try again."));
}

