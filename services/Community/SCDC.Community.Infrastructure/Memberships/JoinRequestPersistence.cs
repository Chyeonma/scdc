using System.Text.Json;
using NpgsqlTypes;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Modules.Community.Infrastructure.Invitations;

namespace SCDC.Modules.Community.Infrastructure.Memberships;

internal sealed class JoinRequestPersistence(TransactionalOutbox outbox, MemberInvitationPersistence invitations)
{
    internal const string Projection = """
        jsonb_build_object('id',r.id,'serverId',r.server_id,'userId',r.user_id,'status',r.status,
            'reason',r.reason,'membershipId',r.membership_id,'createdAt',r.created_at,'resolvedAt',r.resolved_at,'version',r.version::text)
        """;
    public static JoinRequestView Read(string json) => JsonSerializer.Deserialize<JoinRequestView>(json, JsonSerializerOptions.Web)!;
    public async Task<JoinRequestView?> FindAsync(RelationalWorkScope scope, Guid server, Guid request, CancellationToken ct)
    {
        await using var query = scope.CreateCommand($"SELECT {Projection} FROM community.join_requests r WHERE r.server_id=@server AND r.id=@id");
        query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("id", request);
        return await query.ExecuteScalarAsync(ct) is string json ? Read(json) : null;
    }
    public async Task<JoinRequestView?> LatestAsync(RelationalWorkScope scope, Guid server, Guid user, bool pendingOnly, CancellationToken ct)
    {
        await using var query = scope.CreateCommand($"""
            SELECT {Projection} FROM community.join_requests r
            WHERE r.server_id=@server AND r.user_id=@user AND (NOT @pending OR r.status='pending') ORDER BY r.id DESC LIMIT 1
            """);
        query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("user", user); query.Parameters.AddWithValue("pending", pendingOnly);
        return await query.ExecuteScalarAsync(ct) is string json ? Read(json) : null;
    }
    public async Task<JoinRequestView> CreateAsync(RelationalWorkScope scope, Guid server, Guid user, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        await using var insert = scope.CreateCommand("INSERT INTO community.join_requests(id,server_id,user_id,created_at) VALUES(@id,@server,@user,@now)");
        insert.Parameters.AddWithValue("id", id); insert.Parameters.AddWithValue("server", server);
        insert.Parameters.AddWithValue("user", user); insert.Parameters.AddWithValue("now", now);
        await insert.ExecuteNonQueryAsync(ct);
        await ChangedAsync(scope, id, server, user, "pending", null, "1", ct);
        return await FindAsync(scope, server, id, ct) ?? throw new InvalidOperationException("Created join request was not found.");
    }
    public async Task<JoinRequestView> ResolveAsync(RelationalWorkScope scope, Guid server, Guid id, string status,
        string reason, Guid? membership, DateTimeOffset now, CancellationToken ct)
    {
        await using var update = scope.CreateCommand("""
            UPDATE community.join_requests SET status=@status,reason=@reason,membership_id=@membership,
                resolved_at=@now,version=version+1 WHERE server_id=@server AND id=@id AND status='pending' AND version<2147483647
            RETURNING user_id,version
            """);
        update.Parameters.AddWithValue("server", server); update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("status", status); update.Parameters.AddWithValue("reason", reason);
        update.Parameters.AddWithValue("membership", NpgsqlDbType.Uuid, (object?)membership ?? DBNull.Value);
        update.Parameters.AddWithValue("now", now);
        Guid user; int version;
        await using (var rows = await update.ExecuteReaderAsync(ct))
        {
            if (!await rows.ReadAsync(ct)) throw AdmissionRules.Conflict("REQUEST_NOT_PENDING", "The request is no longer pending.");
            user = rows.GetGuid(0); version = rows.GetInt32(1);
        }
        await ChangedAsync(scope, id, server, user, status, reason, version.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        return await FindAsync(scope, server, id, ct) ?? throw new InvalidOperationException("Resolved join request was not found.");
    }
    public async Task CompletePendingAsync(RelationalWorkScope scope, Guid server, Guid user, Guid membership, DateTimeOffset now, CancellationToken ct)
    {
        if (await LatestAsync(scope, server, user, true, ct) is { } pending)
        {
            AdmissionRules.Capacity(AdmissionRules.Version(pending.Version));
            await ResolveAsync(scope, server, pending.Id, "approved", "joined_elsewhere", membership, now, ct);
        }
        await invitations.CompletePendingAsync(scope, server, user, now, ct);
    }
    public async Task CancelForPrivateAsync(RelationalWorkScope scope, Guid server, DateTimeOffset now, CancellationToken ct)
    {
        // The server mutation lock serializes every request transition. Preflight all
        // versions before changing any request, so a failed switch rolls back as a whole.
        await using (var limit = scope.CreateCommand("SELECT EXISTS(SELECT 1 FROM community.join_requests WHERE server_id=@server AND status='pending' AND version=2147483647)"))
        {
            limit.Parameters.AddWithValue("server", server);
            if (await limit.ExecuteScalarAsync(ct) is true) AdmissionRules.Capacity(int.MaxValue);
        }
        await using var update = scope.CreateCommand("""
            WITH changed AS (
                UPDATE community.join_requests SET status='cancelled',reason='server_private',resolved_at=@now,version=version+1
                WHERE server_id=@server AND status='pending' RETURNING id,user_id,version
            )
            INSERT INTO community.outbox_events(id,event_type,aggregate_type,aggregate_id,aggregate_version,payload)
            SELECT uuidv7(),'Community.JoinRequestChanged.v1','community.join_request',id,version,
                jsonb_build_object('serverId',@server,'requestId',id,'userId',user_id,'status','cancelled',
                    'reason','server_private','version',version::text) FROM changed
            """);
        update.Parameters.AddWithValue("server", server); update.Parameters.AddWithValue("now", now);
        await update.ExecuteNonQueryAsync(ct);
    }
    private Task ChangedAsync(RelationalWorkScope scope, Guid request, Guid server, Guid user, string status, string? reason, string version, CancellationToken ct)
        => outbox.AppendAsync(scope, "Community.JoinRequestChanged.v1", "community.join_request", request, AdmissionRules.Version(version),
            new { serverId = server, requestId = request, userId = user, status, reason, version }, ct);
}
