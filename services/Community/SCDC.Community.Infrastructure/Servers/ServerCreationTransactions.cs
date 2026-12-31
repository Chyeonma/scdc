using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Memberships.Domain;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Features.Servers.Domain;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Infrastructure.Idempotency;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Servers;

internal sealed class ServerCreationAccess(CommunityIdentityAccess access) : IServerCreationAccess
{
    public Task<IdentityPermit> AcquireAsync(AccountActor actor, Guid operation, CancellationToken ct)
        => access.AcquireAsync(actor, IdentityPurpose.CommunityWrite, operation, operation, ct);
}

internal sealed class ServerCreationTransactions(RelationalWorkScopeFactory scopes, CommunityIdentityAccess access,
    ServerReader reader, TransactionalOutbox outbox, ILogger<ServerCreationTransactions> logger) : IServerCreationTransactions
{
    public Task<IServerCreationTransaction> OpenAsync(IdentityPermit permit, CancellationToken ct) => RunAsync(async () =>
    {
        var scope = await scopes.OpenAsync(ct);
        try
        {
            var lease = await access.AdmitAsync(scope, permit, ct);
            return (IServerCreationTransaction)new Work(scope, lease, access, reader, outbox, logger);
        }
        catch { await scope.DisposeAsync(); throw; }
    }, logger);

    private sealed class Work(RelationalWorkScope scope, CommunityAccountLease lease, CommunityIdentityAccess access,
        ServerReader reader, TransactionalOutbox outbox, ILogger logger) : IServerCreationTransaction
    {
        public Task<ServerCreationOperation?> FindOperationAsync(Guid operation, CancellationToken ct) => RunAsync(async () =>
        {
            await using var query = scope.CreateCommand("""
                SELECT fingerprint_version,key_id,fingerprint,resource_id,created_at FROM community.operations
                WHERE actor_user_id=@actor AND kind='create_server' AND scope_id='00000000-0000-0000-0000-000000000000' AND client_operation_id=@operation
                """);
            query.Parameters.AddWithValue("actor", lease.Permit.Request.Actor.UserId);
            query.Parameters.AddWithValue("operation", operation);
            await using var rows = await query.ExecuteReaderAsync(ct);
            return await rows.ReadAsync(ct) ? new ServerCreationOperation(lease.Permit.Request.Actor.UserId, operation,
                rows.GetGuid(3), rows.GetInt16(0), rows.GetString(1), rows.GetFieldValue<byte[]>(2), rows.GetFieldValue<DateTimeOffset>(4)) : null;
        }, logger);

        public Task InsertAsync(Server server, Membership owner, Role everyone, ServerCreationOperation operation, CancellationToken ct)
            => RunAsync(async () =>
            {
                var options = new DbContextOptionsBuilder<CommunityDbContext>().UseNpgsql(scope.Connection, b => b.CommandTimeout(5)).Options;
                await using var db = new CommunityDbContext(options);
                await db.Database.UseTransactionAsync(scope.Transaction, ct);
                db.Add(server); db.Add(owner); db.Add(everyone);
                db.Add(new CommunityOperation
                {
                    ActorUserId = operation.ActorUserId,
                    ClientOperationId = operation.ClientOperationId,
                    FingerprintVersion = operation.FingerprintVersion,
                    KeyId = operation.KeyId,
                    Fingerprint = operation.Fingerprint,
                    ResourceId = operation.ResourceId,
                    CreatedAt = operation.CreatedAt
                });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505", ConstraintName: "pk_community_operations" })
                { throw new ServerCreationRaceException(error); }
                return true;
            }, logger);

        public Task AppendCreatedAsync(Guid server, Guid owner, CancellationToken ct) => RunAsync(async () =>
        {
            await outbox.AppendAsync(scope, "Community.ServerCreated.v1", "community.server", server, 1,
                new { serverId = server, ownerUserId = owner, accessVersion = "1" }, ct);
            return true;
        }, logger);

        public Task<ServerSummary?> ReadAsync(Guid server, bool requireExisting, CancellationToken ct)
            => RunAsync(() => reader.GetAsync(scope, lease.Permit.Request.Actor.UserId, server, ct, requireExisting), logger);

        public Task CommitAsync(CancellationToken ct) => RunAsync(async () =>
        {
            await access.EnsureAsync(scope, lease, ct);
            await scope.CommitAsync(ct);
            return true;
        }, logger);

        public async ValueTask DisposeAsync() => await RunAsync(async () => { await scope.DisposeAsync(); return true; }, logger);
    }

    private static async Task<T> RunAsync<T>(Func<Task<T>> action, ILogger logger)
    {
        try { return await action(); }
        catch (Exception error) when (IsTemporaryDatabaseFailure(error))
        {
            logger.LogWarning("Community database operation was interrupted ({FailureType}).", error.GetType().Name);
            throw new ServerCreationFailure(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE",
                "Community is temporarily unavailable. Reconcile using the same operation key."),
                transactionAborted: error.GetBaseException() is PostgresException { SqlState: "25P04" });
        }
    }
    private static bool IsTemporaryDatabaseFailure(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is NpgsqlException { IsTransient: true } || cause is PostgresException { SqlState: "55P03" or "40P01" or "40001" or "57014" or "25P04" }) return true;
        return false;
    }
}
