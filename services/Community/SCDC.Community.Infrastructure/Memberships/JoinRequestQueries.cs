using Microsoft.Extensions.Logging;
using NpgsqlTypes;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Infrastructure.Admission;
using SCDC.Modules.Community.Infrastructure.Paging;

namespace SCDC.Modules.Community.Infrastructure.Memberships;

internal sealed class JoinRequestQueries(AdmissionSessions sessions, JoinRequestPersistence requests,
    ConfigurationCursorCodec cursors, ILogger<JoinRequestQueries> logger) : IJoinRequestQueries
{
    public Task<MyJoinRequest> MineAsync(AccountActor actor, Guid server, CancellationToken ct) => AdmissionErrors.RunAsync(async () =>
    {
        await using var session = await sessions.OpenAsync(actor, server, AdmissionAccess.OwnRequest, ct, write: false);
        var request = await requests.LatestAsync(session.Scope, server, actor.UserId, false, ct);
        await session.CommitAsync(ct);
        return new MyJoinRequest(request);
    }, logger);
    public Task<Guid> ReviewTargetAsync(AccountActor actor, Guid server, Guid request, CancellationToken ct) => AdmissionErrors.RunAsync(async () =>
    {
        await using var session = await sessions.OpenAsync(actor, server, AdmissionAccess.ReviewRequests, ct, write: false);
        var current = await requests.FindAsync(session.Scope, server, request, ct) ?? throw AdmissionRules.Missing();
        await session.CommitAsync(ct);
        return current.UserId;
    }, logger);
    public Task<CommunityPage<JoinRequestView>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, string? status, CancellationToken ct)
        => AdmissionErrors.RunAsync(async () =>
        {
            var purpose = "JoinRequests." + (status ?? "all");
            Guid? last = cursor is null ? null : cursors.Decode(purpose, cursor, actor.UserId, server, limit);
            await using var session = await sessions.OpenAsync(actor, server, AdmissionAccess.ReviewRequests, ct, write: false);
            await using var query = session.Scope.CreateCommand($"""
                SELECT {JoinRequestPersistence.Projection} FROM community.join_requests r
                WHERE r.server_id=@server AND (@status IS NULL OR r.status=@status) AND (@last IS NULL OR r.id<@last)
                ORDER BY r.id DESC LIMIT @take
                """);
            query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("take", limit + 1);
            query.Parameters.AddWithValue("status", NpgsqlDbType.Text, (object?)status ?? DBNull.Value);
            query.Parameters.AddWithValue("last", NpgsqlDbType.Uuid, (object?)last ?? DBNull.Value);
            var items = new List<JoinRequestView>();
            await using (var rows = await query.ExecuteReaderAsync(ct))
                while (await rows.ReadAsync(ct)) items.Add(JoinRequestPersistence.Read(rows.GetString(0)));
            string? next = null;
            if (items.Count > limit)
            {
                items.RemoveAt(items.Count - 1);
                next = cursors.Encode(purpose, actor.UserId, server, limit, items[^1].Id);
            }
            await session.CommitAsync(ct);
            return new CommunityPage<JoinRequestView>(items, next);
        }, logger);
}
