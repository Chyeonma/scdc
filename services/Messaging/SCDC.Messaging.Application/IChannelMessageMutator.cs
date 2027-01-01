using SCDC.BuildingBlocks.Application.Results;

namespace SCDC.Messaging.Application;

public sealed record MutateChannelMessage(
    Guid ActorId,
    Guid SessionId,
    Guid SecurityStamp,
    Guid ServerId,
    Guid ChannelId,
    Guid MessageId,
    string? ExpectedVersion,
    string? Content,
    bool Delete,
    DateTimeOffset AccessExpiresAt = default,
    bool Confirmed = false);

public interface IChannelMessageMutator
{
    Task<Result<ChannelMessageResponse>> MutateAsync(MutateChannelMessage command, CancellationToken cancellationToken);
}

