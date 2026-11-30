using Microsoft.Extensions.Logging;
using NpgsqlTypes;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Infrastructure.Admission;
using SCDC.Modules.Community.Infrastructure.Memberships;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Servers;

internal sealed class ServerUpdateTransactions(AdmissionSessions sessions, ServerReader reader, JoinRequestPersistence requests,
    TransactionalOutbox outbox, ILogger<ServerUpdateTransactions> logger) : IServerUpdateTransactions
{
    public Task<IServerUpdateTransaction> OpenAsync(AccountActor actor, Guid server, bool metadata, CancellationToken ct)
        => AdmissionErrors.RunAsync(async () => (IServerUpdateTransaction)new Work(
            await sessions.OpenAsync(actor, server, metadata ? AdmissionAccess.Owner : AdmissionAccess.JoinMode, ct), reader, requests, outbox, logger), logger);

    private sealed class Work(AdmissionSession session, ServerReader reader, JoinRequestPersistence requests,
        TransactionalOutbox outbox, ILogger logger) : IServerUpdateTransaction
    {
        public AdmissionServer Server => session.Server;
        public Task<ServerDetail> ReadAsync(CancellationToken ct) => AdmissionErrors.RunAsync(async () =>
            await reader.GetAsync(session.Scope, session.Actor.UserId, Server.Id, ct) as ServerDetail
                ?? throw AdmissionRules.Missing(), logger);
        public Task UpdateMetadataAsync(string name, string? description, short visibility, CancellationToken ct)
            => AdmissionErrors.RunAsync(async () =>
            {
                await using var update = session.Scope.CreateCommand("""
                    UPDATE community.servers SET name=@name,search_name=@search,description=@description,visibility=@visibility,
                        access_version=access_version+CASE WHEN visibility<>@visibility THEN 1 ELSE 0 END WHERE id=@server
                    """);
                update.Parameters.AddWithValue("server", Server.Id); update.Parameters.AddWithValue("name", name);
                update.Parameters.AddWithValue("search", UnicodeTextPolicy.NormalizeNameKey(name));
                update.Parameters.AddWithValue("description", NpgsqlDbType.Text, (object?)description ?? DBNull.Value);
                update.Parameters.AddWithValue("visibility", visibility);
                await update.ExecuteNonQueryAsync(ct); return true;
            }, logger);
        public Task UpdateJoinModeAsync(short mode, CancellationToken ct) => AdmissionErrors.RunAsync(async () =>
        {
            await using var update = session.Scope.CreateCommand("UPDATE community.servers SET join_mode=@mode,access_version=access_version+1 WHERE id=@server");
            update.Parameters.AddWithValue("server", Server.Id); update.Parameters.AddWithValue("mode", mode);
            await update.ExecuteNonQueryAsync(ct); return true;
        }, logger);
        public Task CancelPendingRequestsAsync(DateTimeOffset now, CancellationToken ct) => AdmissionErrors.RunAsync(async () =>
        { await requests.CancelForPrivateAsync(session.Scope, Server.Id, now, ct); return true; }, logger);
        public Task AppendChangedAsync(string reason, CancellationToken ct) => AdmissionErrors.RunAsync(async () =>
        {
            var current = await ReadAsync(ct);
            await outbox.AppendAsync(session.Scope, "Community.ServerChanged.v1", "community.server", Server.Id,
                AdmissionRules.Version(current.Version), new { serverId = Server.Id, reason, version = current.Version, accessVersion = current.AccessVersion }, ct);
            return true;
        }, logger);
        public Task CommitAsync(CancellationToken ct) => AdmissionErrors.RunAsync(async () => { await session.CommitAsync(ct); return true; }, logger);
        public ValueTask DisposeAsync() => session.DisposeAsync();
    }
}
