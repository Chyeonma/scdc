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

internal sealed class ChannelService(RelationalWorkScopeFactory scopes, CommunityManagementGuard management,
    CommunityPolicyCoordinator coordinator, CommunityChannelGuard guard, ChannelReader reader, ConfigurationCursorCodec cursors,
    ChannelProvisionCoordinator provisions, ChannelPersistence writes,
    ILogger<ChannelService> logger) : IChannelService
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
    public Task<Result<CreateChannelResult>> CreateAsync(AccountActor actor, Guid server, CreateChannelCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (command.ClientOperationId.Version != 4 || (command.ClientOperationId.ToByteArray(true)[8] & 0xc0) != 0x80)
            throw Invalid("clientOperationId", "A UUIDv4 with RFC variant is required.");
        var name = Name(command.Name); var topic = Topic(command.Topic);
        if (command.Kind is not (null or "text")) throw Invalid("kind", "This package supports text channels only.");
        return await provisions.CreateAsync(actor, server, command with { Name = name, Topic = topic, Kind = "text" }, ct);
    });
    public Task<Result<ChannelCreationStatus>> CreationStatusAsync(AccountActor actor, Guid server, Guid clientOperationId, CancellationToken ct) => ExecuteAsync(async () =>
        await provisions.ReadStatusAsync(actor, server, clientOperationId, ct) ?? throw PermissionFailure.Missing());
    public Task<Result<ChannelView>> UpdateAsync(AccountActor actor, Guid server, Guid channel, UpdateChannelCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        var expected = Version(command.ExpectedVersion, "expectedVersion");
        if (!command.HasName && !command.HasTopic) throw Invalid("name", "Specify a name or topic to update.");
        var name = command.HasName ? Name(command.Name) : null; var topic = command.HasTopic ? Topic(command.Topic) : null;
        var permit=await management.PrepareAsync(actor,server,true,ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, true, "manage_channels", ct, permit);
        var current = lease.Channel;
        if (current.Version != expected) throw PermissionFailure.Conflict("VERSION_CONFLICT", "The channel has changed. Reload before saving.");
        name ??= current.View.Name; if (!command.HasTopic) topic = current.View.Topic;
        if (name == current.View.Name && topic == current.View.Topic)
        { await management.EnsureAsync(scope,lease.Server.Account,ct); await scope.CommitAsync(ct); return current.View; }
        Capacity(lease.Server, current.Version);
        await ChannelProvisionCoordinator.CheckNameAsync(scope, server, UnicodeTextPolicy.NormalizeNameKey(name), channel, ct);
        await Write(scope, "UPDATE community.channels SET name=@name,name_key=@key,topic=@topic WHERE space_id=@channel", ct,
            ("name", name), ("key", UnicodeTextPolicy.NormalizeNameKey(name)), ("topic", (object?)topic ?? DBNull.Value), ("channel", channel));
        await writes.ChangedAsync(scope, server, channel, lease.Server, "channel_updated", current.AccessVersion, ct);
        var result = await reader.StateAsync(scope, server, channel, false, ct) ?? throw new InvalidOperationException("Updated channel missing.");
        await management.EnsureAsync(scope,lease.Server.Account,ct); await scope.CommitAsync(ct); return result.View;
    });
    public Task<Result<ChannelAccess>> AccessAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => ExecuteAsync(async () =>
    {
        var permit=await management.PrepareAsync(actor,server,false,ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, false, "manage_channel_access", ct, permit);
        var result = await reader.AccessAsync(scope, server, lease.Channel, ct);
        await management.EnsureAsync(scope,lease.Server.Account,ct); await scope.CommitAsync(ct); return result;
    });
    public Task<Result<ChannelAccess>> ReplaceAccessAsync(AccountActor actor, Guid server, Guid channel, ReplaceChannelAccessCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        Version(command.ExpectedAccessVersion,"expectedAccessVersion");
        var normalized=command with {RoleOverrides=command.RoleOverrides?.OrderBy(r=>r?.RoleId).ToArray(),MemberOverrides=command.MemberOverrides?.OrderBy(m=>m?.UserId).ToArray()};
        return await coordinator.ExecuteAsync<ChannelAccess>(actor,server,CommunityPolicyCommand.Create("channel_access",channel,normalized),ct);
    });
    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Result.Success(await action()); }
        catch (PermissionFailure ex) { return Result.Failure<T>(ex.Error); }
        catch (FingerprintKeyUnavailableException) { return Result.Failure<T>(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation key is unavailable.")); }
        catch (InvalidCursorException) { return Result.Failure<T>(Error.Validation("CURSOR_INVALID", "Cursor is invalid or expired.")); }
        catch (CursorKeyUnavailableException) { return Result.Failure<T>(Error.ServiceUnavailable("CURSOR_KEY_UNAVAILABLE", "Cursor keys are unavailable.")); }
        catch (PostgresException ex) when (ex is { SqlState: "23505", ConstraintName: "ux_channel_active_name_key" })
        { return Result.Failure<T>(Error.Conflict("NAME_CONFLICT", "A channel with this name already exists.")); }
        catch (NpgsqlException ex) when (ex.IsTransient || ex is PostgresException { SqlState: "55P03" or "40P01" or "40001" or "57014" or "25P04" })
        {
            logger.LogWarning("Community channel operation was interrupted ({FailureType}).", ex.GetType().Name);
            return Result.Failure<T>(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE", "Community is temporarily unavailable. Reload current state before retrying."));
        }
    }
}
