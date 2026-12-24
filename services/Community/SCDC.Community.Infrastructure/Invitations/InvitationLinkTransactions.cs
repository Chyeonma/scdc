using System.Text.Json;
using NpgsqlTypes;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed partial class InvitationTransactions
{
    internal const string LinkProjection = """
        jsonb_build_object('id',i.id,'serverId',i.server_id,'createdByUserId',i.created_by_user_id,'createdAt',i.created_at,
            'expiresAt',i.expires_at,'revokedAt',i.revoked_at,'maxUses',i.max_uses,'useCount',i.use_count::text,'version',i.version::text)
        """;
    internal static InviteView ReadLink(string json) => JsonSerializer.Deserialize<InviteView>(json, JsonSerializerOptions.Web)!;
    private sealed partial class Work
    {
        public Task<LinkInviteState?> LinkAsync(Guid invite, CancellationToken ct) => ReadLinkAsync(invite, null, ct);
        public Task<LinkInviteState?> LinkByHashAsync(string hash, CancellationToken ct) => ReadLinkAsync(null, hash, ct);
        private Task<LinkInviteState?> ReadLinkAsync(Guid? invite, string? hash, CancellationToken ct) => Run(async () =>
        {
            await using var query = session.Scope.CreateCommand($"""
                SELECT {LinkProjection},i.protected_token FROM community.invites i
                WHERE i.server_id=@server AND (@id IS NULL OR i.id=@id) AND (@hash IS NULL OR i.code_hash=@hash)
                """);
            query.Parameters.AddWithValue("server", Server.Id); query.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, (object?)invite ?? DBNull.Value);
            query.Parameters.AddWithValue("hash", NpgsqlDbType.Text, (object?)hash ?? DBNull.Value);
            await using var rows = await query.ExecuteReaderAsync(ct);
            return await rows.ReadAsync(ct) ? new LinkInviteState(ReadLink(rows.GetString(0)), rows.IsDBNull(1) ? null : rows.GetString(1)) : null;
        });
        public Task<InviteView> CreateLinkAsync(Guid invite, InviteSecret secret, int? maxUses, DateTimeOffset now, DateTimeOffset? expires, CancellationToken ct)
            => Run(async () =>
            {
                await using var insert = session.Scope.CreateCommand("""
                    INSERT INTO community.invites(id,server_id,code_hash,protected_token,created_by_user_id,max_uses,created_at,expires_at)
                        VALUES(@id,@server,@hash,@secret,@actor,@max,@now,@expires)
                    """);
                insert.Parameters.AddWithValue("id", invite); insert.Parameters.AddWithValue("server", Server.Id);
                insert.Parameters.AddWithValue("hash", secret.Hash); insert.Parameters.AddWithValue("secret", secret.ProtectedToken);
                insert.Parameters.AddWithValue("actor", session.Actor.UserId); insert.Parameters.AddWithValue("now", now);
                insert.Parameters.AddWithValue("max", NpgsqlDbType.Integer, (object?)maxUses ?? DBNull.Value);
                insert.Parameters.AddWithValue("expires", NpgsqlDbType.TimestampTz, (object?)expires ?? DBNull.Value);
                await insert.ExecuteNonQueryAsync(ct);
                await outbox.AppendAsync(session.Scope, "Community.InviteChanged.v1", "community.invite", invite, 1,
                    new { serverId = Server.Id, inviteId = invite, reason = "created", version = "1" }, ct);
                return (await LinkAsync(invite, ct))!.View;
            });
        public Task RevokeLinkAsync(Guid invite, DateTimeOffset now, CancellationToken ct) => Run(async () =>
        {
            await using var update = session.Scope.CreateCommand("""
                UPDATE community.invites SET revoked_at=@now,protected_token=NULL,version=version+1
                    WHERE id=@id AND server_id=@server AND revoked_at IS NULL RETURNING version
                """);
            update.Parameters.AddWithValue("id", invite); update.Parameters.AddWithValue("server", Server.Id); update.Parameters.AddWithValue("now", now);
            if (await update.ExecuteScalarAsync(ct) is not int version) throw AdmissionRules.Missing();
            await outbox.AppendAsync(session.Scope, "Community.InviteChanged.v1", "community.invite", invite, version,
                new { serverId = Server.Id, inviteId = invite, reason = "revoked", version = version.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct);
            return true;
        });
        public Task ConsumeLinkAsync(Guid invite, CancellationToken ct) => Run(async () =>
        {
            // Version tracks configuration/revocation. Server locking serializes statistics.
            await using var update = session.Scope.CreateCommand("""
                UPDATE community.invites SET use_count=use_count+1,
                    protected_token=CASE WHEN max_uses IS NOT NULL AND use_count+1>=max_uses THEN NULL ELSE protected_token END
                WHERE server_id=@server AND id=@id AND revoked_at IS NULL
                    AND (expires_at IS NULL OR expires_at>clock_timestamp()) AND (max_uses IS NULL OR use_count<max_uses)
                RETURNING expires_at
                """);
            update.Parameters.AddWithValue("server", Server.Id); update.Parameters.AddWithValue("id", invite);
            await using var rows = await update.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) throw LinkInvitationService.InvalidLink();
            if (!rows.IsDBNull(0)) session.RequireUntil(rows.GetFieldValue<DateTimeOffset>(0), "INVITE_INVALID");
            return true;
        });
    }
}
