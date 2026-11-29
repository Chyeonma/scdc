using static SCDC.Modules.Community.Infrastructure.Channels.ChannelPersistence;
using static SCDC.Modules.Community.Features.Channels.Application.ChannelRules;
using System.Globalization;
using SCDC.Modules.Community.Infrastructure.Access;
using Microsoft.Extensions.Logging;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Paging;

namespace SCDC.Modules.Community.Infrastructure.Channels;

using SCDC.Modules.Community.Features.Channels.Application;

internal sealed class ChannelQueries(RelationalWorkScopeFactory scopes, CommunityManagementGuard management, CommunityChannelGuard guard, ChannelReader reader, ConfigurationCursorCodec cursors, ILogger<ChannelQueries> logger) : IChannelQueries
{
    public Task<Result<ChannelPage>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (limit is < 1 or > 50) throw Invalid("limit", "Limit must be between 1 and 50.");
        var last = cursor is null ? (Guid?)null : cursors.Decode("Channels", cursor, actor.UserId, server, limit);
        var permit=await management.PrepareAsync(actor,server,false,ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await management.AcquireAsync(scope, actor, server, false, false, ct, permit, requiredPermission: null);
        var items = await reader.ListAsync(scope, actor.UserId, server, lease, limit, last, ct);
        string? next = null;
        if (items.Count > limit) { items.RemoveAt(items.Count - 1); next = cursors.Encode("Channels", actor.UserId, server, limit, items[^1].Id); }
        await CommunityScopeStore.CheckAsync(scope,items.SelectMany(item=>new[]{CommunityScopeStore.Channel(actor.UserId,server,item.Id,lease.MembershipId),CommunityScopeStore.Lifecycle(server,item.Id)}),null,ct);
        await management.EnsureAsync(scope,lease.Account,ct); await scope.CommitAsync(ct);
        return new ChannelPage(items, next);
    });
    public Task<Result<ChannelView>> GetAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => ExecuteAsync(async () =>
    {
        var permit=await management.PrepareAsync(actor,server,false,ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, false, null, ct, permit);
        await management.EnsureAsync(scope,lease.Server.Account,ct); await scope.CommitAsync(ct);
        return lease.Channel.View;
    });
    public Task<Result<ChannelAccess>> AccessAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => ExecuteAsync(async () =>
    {
        var permit=await management.PrepareAsync(actor,server,false,ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, false, "manage_channel_access", ct, permit);
        var result = await reader.AccessAsync(scope, server, lease.Channel, ct);
        await management.EnsureAsync(scope,lease.Server.Account,ct); await scope.CommitAsync(ct); return result;
    });
    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Result.Success(await ChannelRequestErrors.RunAsync(action, logger)); }
        catch (PermissionFailure failure) { return Result.Failure<T>(failure.Error); }
    }
}
