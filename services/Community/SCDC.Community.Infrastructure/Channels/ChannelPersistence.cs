using System.Globalization;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Channels;

internal sealed class ChannelPersistence(TransactionalOutbox outbox)
{
    internal async Task ChangedAsync(RelationalWorkScope scope, Guid server, Guid channel, ManagementLease lease, string cause, int channelAccess, CancellationToken ct)
    {
        await Write(scope, "UPDATE community.servers SET access_version=access_version+1 WHERE id=@server", ct, ("server", server));
        await outbox.AppendAsync(scope, "Community.AccessChanged.v1", "community.server", server, lease.ServerVersion + 1,
            new
            {
                serverId = server,
                channelId = channel,
                accessVersion = (lease.AccessVersion + 1).ToString(CultureInfo.InvariantCulture),
                channelAccessVersion = channelAccess.ToString(CultureInfo.InvariantCulture),
                cause
            }, ct);
    }
    internal static void Capacity(ManagementLease lease, int version = 1, int access = 1)
    {
        if (lease.ServerVersion == int.MaxValue || lease.AccessVersion == int.MaxValue || version == int.MaxValue || access == int.MaxValue)
            throw PermissionFailure.Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached.");
    }
    internal static async Task Write(RelationalWorkScope scope, string sql, CancellationToken ct, params (string, object)[] parameters)
    {
        await using var query = scope.CreateCommand(sql);
        foreach (var (key, value) in parameters)
        {
            if (value is DBNull) query.Parameters.AddWithValue(key, NpgsqlTypes.NpgsqlDbType.Text, value);
            else query.Parameters.AddWithValue(key, value);
        }
        await query.ExecuteNonQueryAsync(ct);
    }
}
