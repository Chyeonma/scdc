using Microsoft.Extensions.Logging;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Infrastructure.Admission;
using SCDC.Modules.Community.Infrastructure.Memberships;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed partial class InvitationTransactions(AdmissionSessions sessions, ServerReader reader, MembershipPersistence memberships,
    JoinRequestPersistence requests, MemberInvitationPersistence direct, TransactionalOutbox outbox,
    ILogger<InvitationTransactions> logger) : IInvitationTransactions
{
    public Task<IInvitationTransaction> OpenAsync(AccountActor actor, Guid server, bool management, Guid? peer, CancellationToken ct, bool write = true)
        => AdmissionErrors.RunAsync(async () => (IInvitationTransaction)new Work(await sessions.OpenAsync(actor, server,
            management ? AdmissionAccess.ManageInvites : AdmissionAccess.OwnInvitation, ct, write: write, peer: peer), reader, memberships, requests, direct, outbox, logger), logger);

    private sealed partial class Work(AdmissionSession session, ServerReader reader, MembershipPersistence memberships,
        JoinRequestPersistence requests, MemberInvitationPersistence direct, TransactionalOutbox outbox, ILogger logger) : IInvitationTransaction
    {
        public AdmissionServer Server => session.Server;
        public Task<InvitationOperation?> FindOperationAsync(InvitationCreationInput input, CancellationToken ct) => Run(async () =>
        {
            await using var query = session.Scope.CreateCommand("""
                SELECT resource_id,fingerprint,key_id,fingerprint_version FROM community.operations
                    WHERE actor_user_id=@actor AND scope_id=@server AND kind=@kind AND client_operation_id=@operation
                """);
            query.Parameters.AddWithValue("actor", session.Actor.UserId); query.Parameters.AddWithValue("server", Server.Id);
            query.Parameters.AddWithValue("kind", input.Kind); query.Parameters.AddWithValue("operation", input.Operation);
            await using var rows = await query.ExecuteReaderAsync(ct);
            return await rows.ReadAsync(ct) ? new InvitationOperation(rows.GetGuid(0), rows.GetFieldValue<byte[]>(1), rows.GetString(2), rows.GetInt16(3)) : null;
        });
        public Task RecordOperationAsync(InvitationCreationInput input, InvitationFingerprint fingerprint, Guid resource, CancellationToken ct) => Run(async () =>
        {
            await using var query = session.Scope.CreateCommand("""
                INSERT INTO community.operations(actor_user_id,kind,scope_id,client_operation_id,fingerprint_version,key_id,fingerprint,resource_id)
                    VALUES(@actor,@kind,@server,@operation,1,@key,@hash,@resource)
                """);
            query.Parameters.AddWithValue("actor", session.Actor.UserId); query.Parameters.AddWithValue("server", Server.Id);
            query.Parameters.AddWithValue("kind", input.Kind); query.Parameters.AddWithValue("operation", input.Operation);
            query.Parameters.AddWithValue("key", fingerprint.KeyId); query.Parameters.AddWithValue("hash", fingerprint.Hash);
            query.Parameters.AddWithValue("resource", resource); await query.ExecuteNonQueryAsync(ct); return true;
        });
        public Task<ServerSummary> SummaryAsync(CancellationToken ct) => Run(async () =>
        {
            await using var query = session.Scope.CreateCommand($"SELECT {ServerReader.SummaryJson} FROM community.servers s WHERE s.id=@server");
            query.Parameters.AddWithValue("server", Server.Id);
            return System.Text.Json.JsonSerializer.Deserialize<ServerSummary>((string)(await query.ExecuteScalarAsync(ct))!, System.Text.Json.JsonSerializerOptions.Web)!;
        });
        public Task<MembershipView?> MembershipAsync(Guid user, CancellationToken ct)
            => Run(() => reader.MembershipAsync(session.Scope, user, Server.Id, ct));
        public Task<MembershipView> AdmitAsync(Guid user, Guid membership, DateTimeOffset now, CancellationToken ct) => Run(async () =>
        {
            AdmissionRules.Capacity(Server.Version, Server.AccessVersion);
            var existing = await MembershipAsync(user, ct);
            var joined = await memberships.PersistAsync(session.Scope, Server.Id, user, existing, membership, now, ct);
            await memberships.AppendJoinedAsync(session.Scope, Server.Id, joined, ct);
            return joined.Membership;
        });
        public Task CompletePendingAsync(Guid user, Guid membership, DateTimeOffset now, CancellationToken ct) => Run(async () =>
        { await requests.CompletePendingAsync(session.Scope, Server.Id, user, membership, now, ct); return true; });
        public Task<MemberInvitationView?> DirectAsync(Guid invitation, CancellationToken ct)
            => Run(() => direct.FindAsync(session.Scope, Server.Id, invitation, ct));
        public Task<MemberInvitationView?> PendingDirectAsync(Guid recipient, DateTimeOffset now, CancellationToken ct)
            => Run(() => direct.PendingAsync(session.Scope, Server.Id, recipient, now, ct));
        public Task ExpireDirectAsync(Guid recipient, DateTimeOffset now, CancellationToken ct) => Run(async () =>
        { await direct.ExpireAsync(session.Scope, Server.Id, recipient, now, ct); return true; });
        public Task<MemberInvitationView> CreateDirectAsync(Guid id, Guid recipient, DateTimeOffset now, CancellationToken ct)
            => Run(() => direct.CreateAsync(session.Scope, Server.Id, session.Actor.UserId, id, recipient, now, ct));
        public Task<MemberInvitationView> ResolveDirectAsync(Guid id, string status, string reason, Guid? membership, DateTimeOffset now, CancellationToken ct)
            => Run(async () =>
            {
                var result = await direct.ResolveAsync(session.Scope, Server.Id, id, status, reason, membership, now, ct);
                if (status == "accepted") session.RequireUntil(result.ExpiresAt, "INVITATION_NOT_PENDING");
                return result;
            });
        public Task CommitAsync(CancellationToken ct) => Run(async () => { await session.CommitAsync(ct); return true; });
        public ValueTask DisposeAsync() => session.DisposeAsync();
        private Task<T> Run<T>(Func<Task<T>> action) => AdmissionErrors.RunAsync(action, logger);
    }
}
