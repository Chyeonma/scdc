using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Access;
using SCDC.Modules.Community.Features.Channels.Application;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Api.Tests.Community;

public sealed class CommunityApplicationTests
{
    private static readonly AccountActor Actor = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1));
    private static readonly Guid Server = Guid.NewGuid();

    [Fact]
    public async Task Creating_role_checks_limit_before_staging_a_new_role()
    {
        var h = new Roles { Count = 20 }; var result = await h.Service.CreateAsync(Actor, Server, new(Guid.NewGuid(), "Moderators", []), default);
        Assert.Equal("ROLE_LIMIT_REACHED", result.Error.Code); Assert.Null(h.Inserted); Assert.Equal(0, h.Commits);
    }
    [Fact]
    public async Task Existing_role_operation_replays_even_when_the_limit_is_now_reached()
    {
        var h = new Roles { Count = 20, Existing = new(Guid.NewGuid(), [1], "test", 1) };
        var result = await h.Service.CreateAsync(Actor, Server, new(Guid.NewGuid(), "Moderators", []), default);
        Assert.True(result.IsSuccess); Assert.False(result.Value.Created); Assert.Null(h.Inserted); Assert.Equal(1, h.Commits);
    }
    [Fact]
    public async Task Creating_custom_role_normalizes_permissions_and_stages_its_event_before_commit()
    {
        var h = new Roles(); var result = await h.Service.CreateAsync(Actor, Server,
            new(Guid.NewGuid(), "  Moderators  ", ["manage_invites", "manage_channels"]), default);
        Assert.True(result.IsSuccess); Assert.Equal("Moderators", h.Inserted!.Name);
        Assert.False(h.Inserted.IsSystem); Assert.False(h.Inserted.IsDefault);
        Assert.Equal(new[] { "manage_channels", "manage_invites" }, h.Permissions);
        Assert.Equal(1, h.Events); Assert.Equal(1, h.Commits);
    }
    [Fact]
    public async Task Channel_update_with_stale_version_does_not_write_metadata_or_an_event()
    {
        var h = new Channels { Version = 2 }; var result = await h.Service.UpdateAsync(Actor, Server, h.Current.Id,
            new("1", true, "new", false, null), default);
        Assert.Equal("VERSION_CONFLICT", result.Error.Code); Assert.Equal(0, h.Writes); Assert.Equal(0, h.Commits);
    }
    [Fact]
    public async Task Noop_channel_update_still_commits_authorization_without_writing_an_event()
    {
        var h = new Channels(); var result = await h.Service.UpdateAsync(Actor, Server, h.Current.Id,
            new("1", true, "  old  ", false, null), default);
        Assert.True(result.IsSuccess); Assert.Equal(0, h.Writes); Assert.Equal(0, h.Events); Assert.Equal(1, h.Commits);
    }
    [Fact]
    public async Task Active_membership_replay_does_not_require_join_approval_or_a_new_epoch()
    {
        var h = new Memberships { Snapshot = new(2, 1, 1, Membership("active")) };
        var result = await h.Service.JoinAsync(Actor, Server, default);
        Assert.True(result.IsSuccess); Assert.Equal(h.Snapshot.Existing, result.Value.Membership);
        Assert.Equal(0, h.Writes); Assert.Equal(1, h.Commits);
    }
    [Fact]
    public async Task Joining_approval_server_creates_a_pending_request_without_membership_or_joined_event()
    {
        var h = new Memberships { Snapshot = new(2, 1, 1, null) };
        var result = await h.Service.JoinAsync(Actor, Server, default);
        Assert.True(result.IsSuccess); Assert.Equal("pending", result.Value.Request!.Status);
        Assert.Null(result.Value.Membership); Assert.Equal(0, h.Writes); Assert.Equal(0, h.Events); Assert.Equal(1, h.Requests); Assert.Equal(1, h.Commits);
    }
    [Fact]
    public async Task Rejoin_uses_a_fresh_epoch_and_appends_joined_event_before_commit()
    {
        var previous = Membership("left"); var h = new Memberships { Snapshot = new(1, 1, 1, previous) };
        var result = await h.Service.JoinAsync(Actor, Server, default);
        Assert.True(result.IsSuccess); Assert.NotEqual(previous.MembershipId, result.Value.Membership!.MembershipId);
        Assert.Equal(1, h.Writes); Assert.Equal(1, h.Events); Assert.Equal(1, h.Commits);
    }
    private static MembershipView Membership(string status) => new(Server, Actor.UserId, Guid.NewGuid(), status, DateTimeOffset.UtcNow, null, "1");

    private sealed class Roles : IRoleCreationTransactions, IRoleCreationTransaction, IRoleFingerprints
    {
        public int Count, Commits, Events;
        public RoleOperation? Existing;
        public Role? Inserted;
        public IReadOnlyList<string>? Permissions;
        public int ServerVersion => 1;
        public int AccessVersion => 1;
        public RoleService Service => new(new Unused(), this, this, new Unused(), TimeProvider.System);
        public Task<IRoleCreationTransaction> OpenAsync(AccountActor actor, Guid server, CancellationToken ct) => Task.FromResult<IRoleCreationTransaction>(this);
        public Task<RoleOperation?> FindOperationAsync(Guid operation, CancellationToken ct) => Task.FromResult(Existing);
        public Task<RoleView?> ReadRoleAsync(Guid role, CancellationToken ct) => Task.FromResult<RoleView?>(new(role, Server, "Moderators", false, [], "1"));
        public Task<long> CountCustomRolesAsync(CancellationToken ct) => Task.FromResult((long)Count);
        public Task InsertAsync(Role role, IReadOnlyList<string> permissions, Guid operation, RoleFingerprint fingerprint, CancellationToken ct)
        { Inserted = role; Permissions = permissions; return Task.CompletedTask; }
        public Task AppendCreatedAsync(Guid role, CancellationToken ct) { Events++; return Task.CompletedTask; }
        public Task CommitAsync(CancellationToken ct) { Commits++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public RoleFingerprint Create(Guid actor, Guid server, CreateRoleCommand command) => new("test", [1]);
        public bool Matches(Guid actor, Guid server, CreateRoleCommand command, RoleOperation operation) => true;
    }
    private sealed class Channels : IChannelUpdateTransactions, IChannelUpdateTransaction
    {
        public int Version { get; init; } = 1;
        public int AccessVersion => 1;
        public int ServerVersion => 1;
        public int ServerAccessVersion => 1;
        public ChannelView Current { get; } = new(Guid.NewGuid(), Server, "old", "topic", "text", DateTimeOffset.UtcNow, "1", "1");
        public int Writes, Events, Commits;
        public ChannelService Service => new(new Unused(), this, new Unused(), new Unused());
        public Task<IChannelUpdateTransaction> OpenAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => Task.FromResult<IChannelUpdateTransaction>(this);
        public Task CheckNameAsync(string name, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateAsync(string name, string? topic, CancellationToken ct) { Writes++; return Task.CompletedTask; }
        public Task AppendUpdatedAsync(CancellationToken ct) { Events++; return Task.CompletedTask; }
        public Task<ChannelView> ReadAsync(CancellationToken ct) => Task.FromResult(Current);
        public Task CommitAsync(CancellationToken ct) { Commits++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Memberships : IMembershipJoinTransactions, IMembershipJoinTransaction
    {
        public MembershipJoinSnapshot Snapshot { get; init; } = new(1, 1, 1, null);
        public int Writes, Events, Commits, Requests;
        public MembershipService Service => new(this, TimeProvider.System);
        public Task<IMembershipJoinTransaction> OpenAsync(AccountActor actor, Guid server, CancellationToken ct) => Task.FromResult<IMembershipJoinTransaction>(this);
        public Task<JoinedMembership> PersistAsync(Guid membership, DateTimeOffset now, CancellationToken ct)
        { Writes++; return Task.FromResult(new JoinedMembership(new(Server, Actor.UserId, membership, "active", now, null, "2"), 2, 2)); }
        public Task AppendJoinedAsync(JoinedMembership joined, CancellationToken ct) { Events++; return Task.CompletedTask; }
        public Task<JoinRequestView?> FindPendingAsync(CancellationToken ct) => Task.FromResult<JoinRequestView?>(null);
        public Task<JoinRequestView> CreateRequestAsync(Guid request, DateTimeOffset now, CancellationToken ct)
        { Requests++; return Task.FromResult(new JoinRequestView(request, Server, Actor.UserId, "pending", null, null, now, null, "1")); }
        public Task CompletePendingAsync(Guid membership, DateTimeOffset now, CancellationToken ct) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken ct) { Commits++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Unused : IRoleQueries, IChannelQueries, IChannelProvisioningOperations, ICommunityPolicyChanges
    {
        Task<Result<RolePage>> IRoleQueries.ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<MemberPage>> MembersAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<MemberRoles>> MemberRolesAsync(AccountActor actor, Guid server, Guid user, CancellationToken ct) => throw new NotSupportedException();
        Task<Result<ChannelPage>> IChannelQueries.ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<ChannelView>> GetAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => throw new NotSupportedException();
        public Task<Result<ChannelAccess>> AccessAsync(AccountActor actor, Guid server, Guid channel, CancellationToken ct) => throw new NotSupportedException();
        public Task<CreateChannelResult> CreateAsync(AccountActor actor, Guid server, CreateChannelCommand command, CancellationToken ct) => throw new NotSupportedException();
        public Task<ChannelCreationStatus?> ReadStatusAsync(AccountActor actor, Guid server, Guid operation, CancellationToken ct) => throw new NotSupportedException();
        public Task<T> ExecuteAsync<T>(AccountActor actor, Guid server, CommunityPolicyCommand command, CancellationToken ct) => throw new NotSupportedException();
    }
}
