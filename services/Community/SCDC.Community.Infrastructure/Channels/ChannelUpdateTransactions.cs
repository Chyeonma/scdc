using Microsoft.Extensions.Logging;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Channels.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Persistence;
using static SCDC.Modules.Community.Infrastructure.Channels.ChannelPersistence;

namespace SCDC.Modules.Community.Infrastructure.Channels;

internal sealed class ChannelUpdateTransactions(RelationalWorkScopeFactory scopes, CommunityManagementGuard management,
    CommunityChannelGuard guard, ChannelReader reader, ChannelPersistence writes, ILogger<ChannelUpdateTransactions> logger) : IChannelUpdateTransactions
{
    public Task<IChannelUpdateTransaction> OpenAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => ChannelRequestErrors.RunAsync(async () =>
    {
        var permit = await management.PrepareAsync(actor, server, true, ct);
        var scope = await scopes.OpenAsync(ct);
        try
        {
            var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, true, "manage_channels", ct, permit);
            return (IChannelUpdateTransaction)new Work(scope, server, channel, lease, management, reader, writes, logger);
        }
        catch { await scope.DisposeAsync(); throw; }
    }, logger);
    private sealed class Work(RelationalWorkScope scope, Guid server, Guid channel, ChannelLease lease,
        CommunityManagementGuard management, ChannelReader reader, ChannelPersistence writes, ILogger logger) : IChannelUpdateTransaction
    {
        public ChannelView Current => lease.Channel.View;
        public int Version => lease.Channel.Version;
        public int AccessVersion => lease.Channel.AccessVersion;
        public int ServerVersion => lease.Server.ServerVersion;
        public int ServerAccessVersion => lease.Server.AccessVersion;
        public Task CheckNameAsync(string normalizedName, CancellationToken ct) => ChannelRequestErrors.RunAsync(async () =>
        { await ChannelProvisionCoordinator.CheckNameAsync(scope, server, normalizedName, channel, ct); return true; }, logger);
        public Task UpdateAsync(string name, string? topic, CancellationToken ct) => ChannelRequestErrors.RunAsync(async () =>
        {
            await Write(scope, "UPDATE community.channels SET name=@name,name_key=@key,topic=@topic WHERE space_id=@channel", ct,
                ("name", name), ("key", SCDC.BuildingBlocks.Application.Text.UnicodeTextPolicy.NormalizeNameKey(name)), ("topic", (object?)topic ?? DBNull.Value), ("channel", channel));
            return true;
        }, logger);
        public Task AppendUpdatedAsync(CancellationToken ct) => ChannelRequestErrors.RunAsync(async () =>
        { await writes.ChangedAsync(scope, server, channel, lease.Server, "channel_updated", lease.Channel.AccessVersion, ct); return true; }, logger);
        public Task<ChannelView> ReadAsync(CancellationToken ct) => ChannelRequestErrors.RunAsync(async () =>
            (await reader.StateAsync(scope, server, channel, false, ct) ?? throw new InvalidOperationException("Updated channel missing.")).View, logger);
        public Task CommitAsync(CancellationToken ct) => ChannelRequestErrors.RunAsync(async () =>
        { await management.EnsureAsync(scope, lease.Server.Account, ct); await scope.CommitAsync(ct); return true; }, logger);
        public async ValueTask DisposeAsync() => await ChannelRequestErrors.RunAsync(async () => { await scope.DisposeAsync(); return true; }, logger);
    }
}

internal sealed class ChannelProvisioningOperations(ChannelProvisionCoordinator coordinator, ILogger<ChannelProvisioningOperations> logger) : IChannelProvisioningOperations
{
    public Task<CreateChannelResult> CreateAsync(AccountActor actor, Guid server, CreateChannelCommand command, CancellationToken ct)
        => ChannelRequestErrors.RunAsync(() => coordinator.CreateAsync(actor, server, command, ct), logger);
    public Task<ChannelCreationStatus?> ReadStatusAsync(AccountActor actor, Guid server, Guid operation, CancellationToken ct)
        => ChannelRequestErrors.RunAsync(() => coordinator.ReadStatusAsync(actor, server, operation, ct), logger);
}
