using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;

namespace SCDC.Modules.Community.Features.Channels.Application;

internal interface IChannelQueries
{
    Task<Result<ChannelPage>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct);
    Task<Result<ChannelView>> GetAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct);
    Task<Result<ChannelAccess>> AccessAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct);
}
internal interface IChannelProvisioningOperations
{
    Task<CreateChannelResult> CreateAsync(AccountActor actor, Guid server, CreateChannelCommand command, CancellationToken ct);
    Task<ChannelCreationStatus?> ReadStatusAsync(AccountActor actor, Guid server, Guid operation, CancellationToken ct);
}
internal interface IChannelUpdateTransactions
{
    Task<IChannelUpdateTransaction> OpenAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct);
}
internal interface IChannelUpdateTransaction : IAsyncDisposable
{
    ChannelView Current { get; }
    int Version { get; }
    int AccessVersion { get; }
    int ServerVersion { get; }
    int ServerAccessVersion { get; }
    Task CheckNameAsync(string normalizedName, CancellationToken ct);
    Task UpdateAsync(string name, string? topic, CancellationToken ct);
    Task AppendUpdatedAsync(CancellationToken ct);
    Task<ChannelView> ReadAsync(CancellationToken ct);
    Task CommitAsync(CancellationToken ct);
}
