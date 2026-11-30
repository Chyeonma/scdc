using Microsoft.Extensions.Logging;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Infrastructure.Admission;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Memberships;

internal sealed class JoinRequestTransactions(AdmissionSessions sessions, JoinRequestPersistence requests,
    MembershipPersistence memberships, ServerReader reader, ILogger<JoinRequestTransactions> logger) : IJoinRequestTransactions
{
    public Task<IJoinRequestTransaction> OpenAsync(AccountActor actor, Guid server, bool review, Guid? peer, CancellationToken ct)
        => AdmissionErrors.RunAsync(async () => (IJoinRequestTransaction)new Work(
            await sessions.OpenAsync(actor, server, review ? AdmissionAccess.ReviewRequests : AdmissionAccess.OwnRequest, ct, peer: peer),
            requests, memberships, reader, logger), logger);
    private sealed class Work(AdmissionSession session, JoinRequestPersistence requests, MembershipPersistence memberships,
        ServerReader reader, ILogger logger) : IJoinRequestTransaction
    {
        public AdmissionServer Server => session.Server;
        public Task<JoinRequestView?> FindAsync(Guid request, CancellationToken ct)
            => AdmissionErrors.RunAsync(() => requests.FindAsync(session.Scope, Server.Id, request, ct), logger);
        public Task<MembershipView?> MembershipAsync(Guid user, CancellationToken ct)
            => AdmissionErrors.RunAsync(() => reader.MembershipAsync(session.Scope, user, Server.Id, ct), logger);
        public Task<MembershipView> AdmitAsync(Guid user, Guid membership, DateTimeOffset now, CancellationToken ct)
            => AdmissionErrors.RunAsync(async () =>
            {
                AdmissionRules.Capacity(Server.Version, Server.AccessVersion);
                var existing = await MembershipAsync(user, ct);
                var joined = await memberships.PersistAsync(session.Scope, Server.Id, user, existing, membership, now, ct);
                await memberships.AppendJoinedAsync(session.Scope, Server.Id, joined, ct);
                return joined.Membership;
            }, logger);
        public Task<JoinRequestView> ResolveAsync(Guid request, string status, string reason, Guid? membership, DateTimeOffset now, CancellationToken ct)
            => AdmissionErrors.RunAsync(async () =>
            {
                var result = await requests.ResolveAsync(session.Scope, Server.Id, request, status, reason, membership, now, ct);
                if (status == "approved" && membership is Guid id)
                    await requests.CompletePendingAsync(session.Scope, Server.Id, result.UserId, id, now, ct);
                return result;
            }, logger);
        public Task CommitAsync(CancellationToken ct) => AdmissionErrors.RunAsync(async () => { await session.CommitAsync(ct); return true; }, logger);
        public ValueTask DisposeAsync() => session.DisposeAsync();
    }
}
