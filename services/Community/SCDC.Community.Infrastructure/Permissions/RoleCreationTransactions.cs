using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Idempotency;
using SCDC.Modules.Community.Infrastructure.Persistence;
using static SCDC.Modules.Community.Infrastructure.Permissions.RolePersistence;

namespace SCDC.Modules.Community.Infrastructure.Permissions;

internal sealed class RoleCreationTransactions(RelationalWorkScopeFactory scopes, CommunityManagementGuard guard,
    RoleReader reader, RolePersistence writes, ILogger<RoleCreationTransactions> logger) : IRoleCreationTransactions
{
    public Task<IRoleCreationTransaction> OpenAsync(AccountActor actor, Guid server, CancellationToken ct) => RoleRequestErrors.RunAsync(async () =>
    {
        var permit = await guard.PrepareAsync(actor, server, true, ct);
        var scope = await scopes.OpenAsync(ct);
        try
        {
            var lease = await guard.AcquireAsync(scope, actor, server, true, true, ct, permit);
            return (IRoleCreationTransaction)new Work(scope, actor, server, lease, guard, reader, writes, logger);
        }
        catch { await scope.DisposeAsync(); throw; }
    }, logger);

    private sealed class Work(RelationalWorkScope scope, AccountActor actor, Guid server, ManagementLease lease,
        CommunityManagementGuard guard, RoleReader reader, RolePersistence writes, ILogger logger) : IRoleCreationTransaction
    {
        public int ServerVersion => lease.ServerVersion;
        public int AccessVersion => lease.AccessVersion;
        public Task<RoleOperation?> FindOperationAsync(Guid operation, CancellationToken ct) => RoleRequestErrors.RunAsync(async () =>
        {
            await using var query = scope.CreateCommand("SELECT resource_id,fingerprint,key_id,fingerprint_version FROM community.operations WHERE actor_user_id=@actor AND kind='create_role' AND scope_id=@server AND client_operation_id=@op");
            query.Parameters.AddWithValue("actor", actor.UserId); query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("op", operation);
            await using var rows = await query.ExecuteReaderAsync(ct);
            return await rows.ReadAsync(ct) ? new RoleOperation(rows.GetGuid(0), rows.GetFieldValue<byte[]>(1), rows.GetString(2), rows.GetInt16(3)) : null;
        }, logger);
        public Task<RoleView?> ReadRoleAsync(Guid role, CancellationToken ct)
            => RoleRequestErrors.RunAsync(() => reader.GetAsync(scope, server, role, ct), logger);
        public Task<long> CountCustomRolesAsync(CancellationToken ct) => RoleRequestErrors.RunAsync(async () =>
            (long)(await Scalar(scope, "SELECT count(*) FROM community.roles WHERE server_id=@server AND NOT is_system", ct, ("server", server)))!, logger);
        public Task InsertAsync(Role role, IReadOnlyList<string> permissions, Guid operation, RoleFingerprint fingerprint, CancellationToken ct)
            => RoleRequestErrors.RunAsync(async () =>
        {
            await Write(scope, "INSERT INTO community.roles(id,server_id,name,name_key,created_at,updated_at) VALUES(@id,@server,@name,@key,@now,@now)", ct,
                ("id", role.Id), ("server", server), ("name", role.Name), ("key", role.NameKey), ("now", role.CreatedAt));
            await SetPermissions(scope, role.Id, permissions, ct);
            await Write(scope, "INSERT INTO community.operations(actor_user_id,kind,scope_id,client_operation_id,fingerprint_version,key_id,fingerprint,resource_id) VALUES(@actor,'create_role',@server,@op,1,@key,@hash,@id)", ct,
                ("actor", actor.UserId), ("server", server), ("op", operation), ("key", fingerprint.KeyId), ("hash", fingerprint.Hash), ("id", role.Id));
            return true;
        }, logger);
        public Task AppendCreatedAsync(Guid role, CancellationToken ct) => RoleRequestErrors.RunAsync(async () =>
        { await writes.ChangedAsync(scope, server, lease, "role_created", role, null, null, ct); return true; }, logger);
        public Task CommitAsync(CancellationToken ct) => RoleRequestErrors.RunAsync(async () =>
        { await guard.EnsureAsync(scope, lease.Account, ct); await scope.CommitAsync(ct); return true; }, logger);
        public async ValueTask DisposeAsync() => await RoleRequestErrors.RunAsync(async () => { await scope.DisposeAsync(); return true; }, logger);
    }
}

internal sealed class RoleFingerprints(IOptionsMonitor<CommunityOptions> options) : IRoleFingerprints
{
    public RoleFingerprint Create(Guid actor, Guid server, CreateRoleCommand command) => WithKeys(() =>
    {
        var keys = options.CurrentValue.Operations; var active = keys.ActiveKeyId;
        return new RoleFingerprint(active, OperationFingerprint.ComputeRole(keys.GetKey(active), actor, server,
            command.ClientOperationId, command.Name!, command.Permissions!));
    });
    public bool Matches(Guid actor, Guid server, CreateRoleCommand command, RoleOperation operation) => WithKeys(() =>
        CryptographicOperations.FixedTimeEquals(operation.Fingerprint, OperationFingerprint.ComputeRole(
            options.CurrentValue.Operations.GetKey(operation.KeyId), actor, server, command.ClientOperationId,
            command.Name!, command.Permissions!, operation.FingerprintVersion)));
    private static T WithKeys<T>(Func<T> action)
    {
        try { return action(); }
        catch (FingerprintKeyUnavailableException)
        { throw new PermissionFailure(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation key is unavailable.")); }
    }
}
