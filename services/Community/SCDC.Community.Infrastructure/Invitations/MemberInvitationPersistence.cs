using System.Text.Json;
using NpgsqlTypes;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed class MemberInvitationPersistence(TransactionalOutbox outbox)
{
    internal const string EffectiveStatus = "CASE WHEN i.status='pending' AND i.expires_at<=statement_timestamp() THEN 'expired' ELSE i.status END";
    internal static readonly string Projection = $"""
        jsonb_build_object('id',i.id,'server',{ServerReader.SummaryJson},'recipientUserId',i.recipient_user_id,
            'createdByUserId',i.created_by_user_id,'createdAt',i.created_at,'expiresAt',i.expires_at,
            'status',{EffectiveStatus},'reason',CASE WHEN i.status='pending' AND i.expires_at<=statement_timestamp() THEN 'expired' ELSE i.reason END,
            'membershipId',i.membership_id,'resolvedAt',CASE WHEN i.status='pending' AND i.expires_at<=statement_timestamp() THEN i.expires_at ELSE i.resolved_at END,
            'version',i.version::text)
        """;
    internal static MemberInvitationView Read(string json) => JsonSerializer.Deserialize<MemberInvitationView>(json, JsonSerializerOptions.Web)!;
    public async Task<MemberInvitationView?> FindAsync(RelationalWorkScope scope, Guid server, Guid invitation, CancellationToken ct)
    {
        await using var query = scope.CreateCommand($"""
            SELECT {Projection} FROM community.member_invitations i JOIN community.servers s ON s.id=i.server_id
                WHERE i.server_id=@server AND i.id=@id
            """);
        query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("id", invitation);
        return await query.ExecuteScalarAsync(ct) is string json ? Read(json) : null;
    }
    public async Task<MemberInvitationView?> PendingAsync(RelationalWorkScope scope, Guid server, Guid recipient, DateTimeOffset now, CancellationToken ct)
    {
        await using var query = scope.CreateCommand($"""
            SELECT {Projection} FROM community.member_invitations i JOIN community.servers s ON s.id=i.server_id
            WHERE i.server_id=@server AND i.recipient_user_id=@user AND i.status='pending' AND i.expires_at>@now
            """);
        query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("user", recipient); query.Parameters.AddWithValue("now", now);
        return await query.ExecuteScalarAsync(ct) is string json ? Read(json) : null;
    }
    public async Task<MemberInvitationView> CreateAsync(RelationalWorkScope scope, Guid server, Guid creator, Guid id, Guid recipient, DateTimeOffset now, CancellationToken ct)
    {
        await using var insert = scope.CreateCommand("""
            INSERT INTO community.member_invitations(id,server_id,recipient_user_id,created_by_user_id,created_at,expires_at)
                VALUES(@id,@server,@recipient,@creator,@now,@expires)
            """);
        insert.Parameters.AddWithValue("id", id); insert.Parameters.AddWithValue("server", server);
        insert.Parameters.AddWithValue("recipient", recipient); insert.Parameters.AddWithValue("creator", creator);
        insert.Parameters.AddWithValue("now", now); insert.Parameters.AddWithValue("expires", now.AddDays(7));
        await insert.ExecuteNonQueryAsync(ct);
        var created = await FindAsync(scope, server, id, ct) ?? throw new InvalidOperationException("Created invitation was not found.");
        await ChangedAsync(scope, created, ct);
        return created;
    }
    public async Task<MemberInvitationView> ResolveAsync(RelationalWorkScope scope, Guid server, Guid id,
        string status, string reason, Guid? membership, DateTimeOffset now, CancellationToken ct)
    {
        await using var query = scope.CreateCommand("""
            UPDATE community.member_invitations SET status=@status,reason=@reason,membership_id=@membership,resolved_at=@now,version=version+1
            WHERE server_id=@server AND id=@id AND status='pending' AND version<2147483647
                AND (@status='expired' OR expires_at>clock_timestamp()) RETURNING id
            """);
        query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("id", id);
        query.Parameters.AddWithValue("status", status); query.Parameters.AddWithValue("reason", reason);
        query.Parameters.AddWithValue("membership", NpgsqlDbType.Uuid, (object?)membership ?? DBNull.Value);
        query.Parameters.AddWithValue("now", now);
        if (await query.ExecuteScalarAsync(ct) is not Guid)
            throw AdmissionRules.Conflict("INVITATION_NOT_PENDING", "The invitation is no longer pending.");
        var resolved = await FindAsync(scope, server, id, ct) ?? throw new InvalidOperationException("Resolved invitation was not found.");
        await ChangedAsync(scope, resolved, ct);
        return resolved;
    }
    public async Task ExpireAsync(RelationalWorkScope scope, Guid server, Guid? recipient, DateTimeOffset now, CancellationToken ct)
    {
        var ids = new List<(Guid Id, int Version)>();
        await using (var query = scope.CreateCommand("""
            SELECT id,version FROM community.member_invitations WHERE server_id=@server AND status='pending'
                AND expires_at<=@now AND (@user IS NULL OR recipient_user_id=@user) ORDER BY id LIMIT 50
            """))
        {
            query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("now", now);
            query.Parameters.AddWithValue("user", NpgsqlDbType.Uuid, (object?)recipient ?? DBNull.Value);
            await using var rows = await query.ExecuteReaderAsync(ct);
            while (await rows.ReadAsync(ct)) ids.Add((rows.GetGuid(0), rows.GetInt32(1)));
        }
        foreach (var value in ids)
        {
            AdmissionRules.Capacity(value.Version);
            await ResolveAsync(scope, server, value.Id, "expired", "expired", null, now, ct);
        }
    }
    public async Task CompletePendingAsync(RelationalWorkScope scope, Guid server, Guid user, DateTimeOffset now, CancellationToken ct)
    {
        await ExpireAsync(scope, server, user, now, ct);
        var pending = await PendingAsync(scope, server, user, now, ct);
        if (pending is not null)
        {
            AdmissionRules.Capacity(AdmissionRules.Version(pending.Version));
            await ResolveAsync(scope, server, pending.Id, "cancelled", "joined_elsewhere", null, now, ct);
        }
    }
    private Task ChangedAsync(RelationalWorkScope scope, MemberInvitationView invitation, CancellationToken ct)
        => outbox.AppendAsync(scope, "Community.MemberInvitationChanged.v1", "community.member_invitation", invitation.Id,
            AdmissionRules.Version(invitation.Version), new { serverId = invitation.Server.Id, invitationId = invitation.Id,
                recipientUserId = invitation.RecipientUserId, status = invitation.Status, reason = invitation.Reason, version = invitation.Version }, ct);
}
