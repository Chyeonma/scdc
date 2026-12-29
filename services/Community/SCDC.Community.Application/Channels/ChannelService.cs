using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Access;
using SCDC.Modules.Community.Features.Permissions.Application;
using static SCDC.Modules.Community.Features.Channels.Application.ChannelRules;

namespace SCDC.Modules.Community.Features.Channels.Application;

internal sealed class ChannelService(IChannelQueries queries, IChannelUpdateTransactions transactions,
    IChannelProvisioningOperations provisions, ICommunityPolicyChanges changes) : IChannelService
{
    public Task<Result<ChannelPage>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
        => queries.ListAsync(actor, server, limit, cursor, ct);
    public Task<Result<ChannelView>> GetAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct)
        => queries.GetAsync(actor, server, channel, ct);
    public Task<Result<ChannelAccess>> AccessAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct)
        => queries.AccessAsync(actor, server, channel, ct);
    public Task<Result<CreateChannelResult>> CreateAsync(AccountActor actor, Guid server, CreateChannelCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (command.ClientOperationId.Version != 4 || (command.ClientOperationId.ToByteArray(true)[8] & 0xc0) != 0x80)
            throw Invalid("clientOperationId", "A UUIDv4 with RFC variant is required.");
        var name = Name(command.Name); var topic = Topic(command.Topic);
        if (command.Kind is not (null or "text")) throw Invalid("kind", "This package supports text channels only.");
        return await provisions.CreateAsync(actor, server, command with { Name = name, Topic = topic, Kind = "text" }, ct);
    });
    public Task<Result<ChannelCreationStatus>> CreationStatusAsync(AccountActor actor, Guid server, Guid operation, CancellationToken ct) => ExecuteAsync(async () =>
        await provisions.ReadStatusAsync(actor, server, operation, ct) ?? throw PermissionFailure.Missing());
    public Task<Result<ChannelView>> UpdateAsync(AccountActor actor, Guid server, Guid channel, UpdateChannelCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        var expected = Version(command.ExpectedVersion, "expectedVersion");
        if (!command.HasName && !command.HasTopic) throw Invalid("name", "Specify a name or topic to update.");
        var name = command.HasName ? Name(command.Name) : null;
        var topic = command.HasTopic ? Topic(command.Topic) : null;
        await using var transaction = await transactions.OpenAsync(actor, server, channel, ct);
        if (transaction.Version != expected)
            throw PermissionFailure.Conflict("VERSION_CONFLICT", "The channel has changed. Reload before saving.");
        name ??= transaction.Current.Name;
        if (!command.HasTopic) topic = transaction.Current.Topic;
        if (name == transaction.Current.Name && topic == transaction.Current.Topic)
        { await transaction.CommitAsync(ct); return transaction.Current; }
        EnsureCapacity(transaction.ServerVersion, transaction.ServerAccessVersion, transaction.Version);
        await transaction.CheckNameAsync(UnicodeTextPolicy.NormalizeNameKey(name), ct);
        await transaction.UpdateAsync(name, topic, ct);
        await transaction.AppendUpdatedAsync(ct);
        var result = await transaction.ReadAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    });
    public Task<Result<bool>> DeleteAsync(AccountActor actor, Guid server, Guid channel, string? expectedVersion, CancellationToken ct) => ExecuteAsync(async () =>
    {
        Version(expectedVersion, "expectedVersion");
        return await changes.ExecuteAsync<bool>(actor, server, CommunityPolicyCommand.Create("channel_delete", channel, expectedVersion!), ct);
    });
    public Task<Result<ChannelAccess>> ReplaceAccessAsync(AccountActor actor, Guid server, Guid channel, ReplaceChannelAccessCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        Version(command.ExpectedAccessVersion, "expectedAccessVersion");
        var normalized = command with
        {
            RoleOverrides = command.RoleOverrides?.OrderBy(r => r?.RoleId).ToArray(),
            MemberOverrides = command.MemberOverrides?.OrderBy(m => m?.UserId).ToArray()
        };
        return await changes.ExecuteAsync<ChannelAccess>(actor, server, CommunityPolicyCommand.Create("channel_access", channel, normalized), ct);
    });
    private static async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Result.Success(await action()); }
        catch (PermissionFailure failure) { return Result.Failure<T>(failure.Error); }
    }
}
