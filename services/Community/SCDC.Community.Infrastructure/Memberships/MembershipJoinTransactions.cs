using Microsoft.Extensions.Logging;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Memberships;

internal sealed class MembershipJoinTransactions(RelationalWorkScopeFactory scopes, CommunityIdentityAccess access,
    ServerReader reader, MembershipPersistence memberships, JoinRequestPersistence requests, ILogger<MembershipJoinTransactions> logger) : IMembershipJoinTransactions
{
    public Task<IMembershipJoinTransaction> OpenAsync(AccountActor actor, Guid serverId, CancellationToken ct) => RunAsync(async () =>
    {
        var permit = await access.AcquireAsync(actor, IdentityPurpose.CommunityWrite, serverId, Guid.NewGuid(), ct);
        var scope = await scopes.OpenAsync(ct);
        try
        {
            var lease = await access.AdmitAsync(scope, permit, ct);
            short joinMode; int serverVersion, accessVersion;
            await using (var query = scope.CreateCommand("""
                SELECT status,visibility,join_mode,version,access_version,deleted_at IS NOT NULL
                FROM community.servers WHERE id=@id FOR UPDATE
                """))
            {
                query.Parameters.AddWithValue("id", serverId);
                await using var rows = await query.ExecuteReaderAsync(ct);
                if (!await rows.ReadAsync(ct) || rows.GetInt16(0) != 1 || rows.GetInt16(1) != 1 || rows.GetBoolean(5))
                    throw new MembershipRequestFailure(Error.NotFound("RESOURCE_NOT_FOUND", "Resource was not found."));
                joinMode = rows.GetInt16(2); serverVersion = rows.GetInt32(3); accessVersion = rows.GetInt32(4);
            }
            await using (var pending = scope.CreateCommand("SELECT EXISTS(SELECT 1 FROM community.access_changes WHERE server_id=@server AND phase=0)"))
            {
                pending.Parameters.AddWithValue("server", serverId);
                if (await pending.ExecuteScalarAsync(ct) is true) throw new AccessCheckException("ACCESS_PENDING");
            }
            var existing = await reader.MembershipAsync(scope, actor.UserId, serverId, ct);
            return (IMembershipJoinTransaction)new Work(scope, actor, serverId, lease, access, memberships, requests, logger,
                new(joinMode, serverVersion, accessVersion, existing));
        }
        catch { await scope.DisposeAsync(); throw; }
    }, logger);

    private sealed class Work(RelationalWorkScope scope, AccountActor actor, Guid serverId, CommunityAccountLease lease,
        CommunityIdentityAccess access, MembershipPersistence memberships, JoinRequestPersistence requests, ILogger logger,
        MembershipJoinSnapshot snapshot) : IMembershipJoinTransaction
    {
        public MembershipJoinSnapshot Snapshot => snapshot;
        public Task<JoinedMembership> PersistAsync(Guid membershipId, DateTimeOffset now, CancellationToken ct)
            => RunAsync(() => memberships.PersistAsync(scope, serverId, actor.UserId, Snapshot.Existing, membershipId, now, ct), logger);
        public Task AppendJoinedAsync(JoinedMembership joined, CancellationToken ct) => RunAsync(async () =>
        { await memberships.AppendJoinedAsync(scope, serverId, joined, ct); return true; }, logger);
        public Task<JoinRequestView?> FindPendingAsync(CancellationToken ct)
            => RunAsync(() => requests.LatestAsync(scope, serverId, actor.UserId, true, ct), logger);
        public Task<JoinRequestView> CreateRequestAsync(Guid request, DateTimeOffset now, CancellationToken ct)
            => RunAsync(() => requests.CreateAsync(scope, serverId, actor.UserId, request, now, ct), logger);
        public Task CompletePendingAsync(Guid membership, DateTimeOffset now, CancellationToken ct) => RunAsync(async () =>
        { await requests.CompletePendingAsync(scope, serverId, actor.UserId, membership, now, ct); return true; }, logger);
        public Task CommitAsync(CancellationToken ct) => RunAsync(async () =>
        { await access.EnsureAsync(scope, lease, ct); await scope.CommitAsync(ct); return true; }, logger);
        public async ValueTask DisposeAsync() => await RunAsync(async () => { await scope.DisposeAsync(); return true; }, logger);
    }
    private static async Task<T> RunAsync<T>(Func<Task<T>> action, ILogger logger)
    {
        try { return await action(); }
        catch (AdmissionFailure failure) { throw new MembershipRequestFailure(failure.Error); }
        catch (NpgsqlException error) when (error.IsTransient || error is PostgresException { SqlState: "55P03" or "40P01" or "40001" or "57014" or "25P04" })
        {
            logger.LogWarning("Community join was interrupted ({FailureType}).", error.GetType().Name);
            throw new MembershipRequestFailure(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE",
                "Community is temporarily unavailable. Check your current membership before trying again."));
        }
    }
}
