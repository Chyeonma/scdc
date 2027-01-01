using SCDC.BuildingBlocks.Application.Results;

namespace SCDC.Messaging.Application;

public sealed record SendChannelMessage(
    Guid ActorId,
    Guid SessionId,
    Guid SecurityStamp,
    Guid ServerId,
    Guid ChannelId,
    Guid ClientMessageId,
    string? Content,
    DateTimeOffset AccessExpiresAt = default,
    Guid? ReplyToMessageId = null,
    byte[]? Image = null,
    bool Confirmed = false);

public interface IChannelMessageSender
{
    Task<Result<ChannelMessageResponse>> SendAsync(SendChannelMessage command, CancellationToken cancellationToken);
}

