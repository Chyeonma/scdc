using System.Globalization;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Permissions;

internal sealed class RolePersistence(TransactionalOutbox outbox)
{
    internal async Task ChangedAsync(RelationalWorkScope scope, Guid server, ManagementLease lease, string cause, Guid? role, Guid? user, Guid? membership, CancellationToken ct)
    {
        await Write(scope, "UPDATE community.servers SET access_version=access_version+1 WHERE id=@server", ct, ("server", server));
        await outbox.AppendAsync(scope, "Community.AccessChanged.v1", "community.server", server, lease.ServerVersion + 1,
            new { serverId = server, accessVersion = (lease.AccessVersion + 1).ToString(CultureInfo.InvariantCulture), cause, roleId = role, userId = user, membershipId = membership }, ct);
    }
    internal static void Capacity(ManagementLease lease, int version = 1)
    {
        if (lease.ServerVersion == int.MaxValue || lease.AccessVersion == int.MaxValue || version == int.MaxValue)
            throw PermissionFailure.Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached.");
    }
    internal static async Task SetPermissions(RelationalWorkScope scope, Guid role, IReadOnlyList<string> permissions, CancellationToken ct)
        => await Write(scope, "DELETE FROM community.role_permissions WHERE role_id=@role; INSERT INTO community.role_permissions(role_id,permission_code) SELECT @role,code FROM unnest(@permissions::text[]) codes(code)", ct, ("role", role), ("permissions", permissions.ToArray()));
    internal static async Task Write(RelationalWorkScope scope, string sql, CancellationToken ct, params (string, object)[] parameters)
    { await using var query = scope.CreateCommand(sql); foreach (var (key, value) in parameters) query.Parameters.AddWithValue(key, value); await query.ExecuteNonQueryAsync(ct); }
    internal static async Task<object?> Scalar(RelationalWorkScope scope, string sql, CancellationToken ct, params (string, object)[] parameters)
    { await using var query = scope.CreateCommand(sql); foreach (var (key, value) in parameters) query.Parameters.AddWithValue(key, value); return await query.ExecuteScalarAsync(ct); }
}
