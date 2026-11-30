using Microsoft.Extensions.Logging;
using NpgsqlTypes;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Infrastructure.Admission;
using SCDC.Modules.Community.Infrastructure.Paging;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed class InvitationQueries(AdmissionSessions sessions, RelationalWorkScopeFactory scopes,
    CommunityIdentityAccess access, ConfigurationCursorCodec cursors, ILogger<InvitationQueries> logger) : IInvitationQueries
{
    public Task<CommunityPage<InviteView>> LinksAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
        => AdmissionErrors.RunAsync(async () =>
        {
            Guid? last = cursor is null ? null : cursors.Decode("Invites", cursor, actor.UserId, server, limit);
            await using var session = await sessions.OpenAsync(actor, server, AdmissionAccess.ManageInvites, ct, write: false);
            await using var query = session.Scope.CreateCommand($"""
                SELECT {InvitationTransactions.LinkProjection} FROM community.invites i
                WHERE i.server_id=@server AND (@last IS NULL OR i.id<@last) ORDER BY i.id DESC LIMIT @take
                """);
            query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("take", limit + 1);
            query.Parameters.AddWithValue("last", NpgsqlDbType.Uuid, (object?)last ?? DBNull.Value);
            var items = new List<InviteView>();
            await using (var rows = await query.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) items.Add(InvitationTransactions.ReadLink(rows.GetString(0)));
            var next = Finish(items, x => x.Id, "Invites", actor.UserId, server, limit);
            await session.CommitAsync(ct);
            return new CommunityPage<InviteView>(items, next);
        }, logger);

    public Task<CommunityPage<MemberInvitationView>> DirectAsync(AccountActor actor, Guid? server, int limit, string? cursor, string? status, CancellationToken ct)
        => AdmissionErrors.RunAsync(async () =>
        {
            var purpose = (server is null ? "InvitationInbox." : "MemberInvitations.") + (status ?? "all");
            var scopeId = server ?? Guid.Empty;
            Guid? last = cursor is null ? null : cursors.Decode(purpose, cursor, actor.UserId, scopeId, limit);
            if (server is Guid id)
            {
                await using var session = await sessions.OpenAsync(actor, id, AdmissionAccess.ManageInvites, ct, write: false);
                var page = await ReadDirectPageAsync(session.Scope, actor.UserId, server, limit, last, status, purpose, ct);
                await session.CommitAsync(ct); return page;
            }
            return await ReadAsync(actor, scope => ReadDirectPageAsync(scope, actor.UserId, null, limit, last, status, purpose, ct), ct);
        }, logger);

    public Task<Guid> LinkServerAsync(AccountActor actor, string hash, CancellationToken ct)
        => ReadAsync(actor, async scope =>
        {
            await using var query = scope.CreateCommand("""
                SELECT i.server_id FROM community.invites i JOIN community.servers s ON s.id=i.server_id
                    WHERE i.code_hash=@hash AND s.status=1 AND s.deleted_at IS NULL
                """);
            query.Parameters.AddWithValue("hash", hash);
            return await query.ExecuteScalarAsync(ct) is Guid id ? id : throw LinkInvitationService.InvalidLink();
        }, ct);
    public Task<Guid> RecipientServerAsync(AccountActor actor, Guid invitation, CancellationToken ct)
        => ReadAsync(actor, async scope =>
        {
            await using var query = scope.CreateCommand("""
                SELECT i.server_id FROM community.member_invitations i JOIN community.servers s ON s.id=i.server_id
                    WHERE i.id=@id AND i.recipient_user_id=@actor AND s.status=1 AND s.deleted_at IS NULL
                """);
            query.Parameters.AddWithValue("id", invitation); query.Parameters.AddWithValue("actor", actor.UserId);
            return await query.ExecuteScalarAsync(ct) is Guid id ? id : throw AdmissionRules.Missing();
        }, ct);
    private async Task<CommunityPage<MemberInvitationView>> ReadDirectPageAsync(RelationalWorkScope scope, Guid actor,
        Guid? server, int limit, Guid? last, string? status, string purpose, CancellationToken ct)
    {
        await using var query = scope.CreateCommand($"""
            SELECT {MemberInvitationPersistence.Projection} FROM community.member_invitations i JOIN community.servers s ON s.id=i.server_id
            WHERE s.status=1 AND s.deleted_at IS NULL
                AND ((@server IS NULL AND i.recipient_user_id=@actor) OR i.server_id=@server)
                AND (@last IS NULL OR i.id<@last) AND (@status IS NULL OR ({MemberInvitationPersistence.EffectiveStatus})=@status)
            ORDER BY i.id DESC LIMIT @take
            """);
        query.Parameters.AddWithValue("actor", actor); query.Parameters.AddWithValue("take", limit + 1);
        query.Parameters.AddWithValue("server", NpgsqlDbType.Uuid, (object?)server ?? DBNull.Value);
        query.Parameters.AddWithValue("last", NpgsqlDbType.Uuid, (object?)last ?? DBNull.Value);
        query.Parameters.AddWithValue("status", NpgsqlDbType.Text, (object?)status ?? DBNull.Value);
        var items = new List<MemberInvitationView>();
        await using (var rows = await query.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct)) items.Add(MemberInvitationPersistence.Read(rows.GetString(0)));
        return new(items, Finish(items, x => x.Id, purpose, actor, server ?? Guid.Empty, limit));
    }
    private string? Finish<T>(List<T> items, Func<T, Guid> id, string purpose, Guid actor, Guid server, int limit)
    {
        if (items.Count <= limit) return null;
        items.RemoveAt(items.Count - 1);
        return cursors.Encode(purpose, actor, server, limit, id(items[^1]));
    }
    private Task<T> ReadAsync<T>(AccountActor actor, Func<RelationalWorkScope, Task<T>> read, CancellationToken ct)
        => AdmissionErrors.RunAsync(async () =>
        {
            var permit = await access.AcquireAsync(actor, IdentityPurpose.AccountRead, actor.UserId, Guid.NewGuid(), ct);
            await using var scope = await scopes.OpenAsync(ct);
            var lease = await access.AdmitAsync(scope, permit, ct);
            var result = await read(scope);
            await access.EnsureAsync(scope, lease, ct); await scope.CommitAsync(ct);
            return result;
        }, logger);
}
