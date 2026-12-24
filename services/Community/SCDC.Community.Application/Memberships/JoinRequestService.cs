using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;

namespace SCDC.Modules.Community.Features.Memberships.Application;

internal sealed class JoinRequestService(IJoinRequestQueries queries, IJoinRequestTransactions transactions, TimeProvider clock) : IJoinRequestService
{
    public Task<Result<MyJoinRequest>> MineAsync(AccountActor actor, Guid server, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(() => queries.MineAsync(actor, server, ct));
    public Task<Result<CommunityPage<JoinRequestView>>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, string? status, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Page(limit);
            if (status is not (null or "pending" or "approved" or "rejected" or "cancelled"))
                throw AdmissionRules.Invalid("status", "Invalid join request status.");
            return await queries.ListAsync(actor, server, limit, cursor, status, ct);
        });
    public Task<Result<JoinRequestView>> ResolveAsync(AccountActor actor, Guid server, Guid request, string? expectedVersion, string decision, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Version(expectedVersion);
            if (decision is not ("approve" or "reject" or "cancel")) throw AdmissionRules.Invalid("decision", "Invalid decision.");
            Guid? target = decision == "approve" ? await queries.ReviewTargetAsync(actor, server, request, ct) : null;
            await using var work = await transactions.OpenAsync(actor, server, decision != "cancel", target, ct);
            var current = await work.FindAsync(request, ct) ?? throw AdmissionRules.Missing();
            if (decision == "cancel" && current.UserId != actor.UserId) throw AdmissionRules.Missing();
            AdmissionRules.MatchVersion(current.Version, expectedVersion);
            if (current.Status != "pending") throw AdmissionRules.Conflict("REQUEST_NOT_PENDING", "The request is no longer pending.");
            AdmissionRules.Capacity(AdmissionRules.Version(current.Version));
            Guid? membership = null;
            var reason = decision == "reject" ? "reviewer_rejected" : "sender_cancelled";
            var status = decision == "reject" ? "rejected" : "cancelled";
            var now = clock.GetUtcNow();
            if (decision == "approve")
            {
                if (work.Server.Visibility != 1) throw AdmissionRules.Conflict("REQUEST_NOT_PENDING", "The community no longer accepts public join requests.");
                if (target != current.UserId) throw AdmissionRules.Conflict("VERSION_CONFLICT", "The request changed. Reload before approving.");
                var existing = await work.MembershipAsync(current.UserId, ct);
                var admitted = existing?.Status == "active" ? existing
                    : await work.AdmitAsync(current.UserId, Guid.CreateVersion7(), now, ct);
                membership = admitted.MembershipId;
                status = "approved";
                reason = existing?.Status == "active" ? "joined_elsewhere" : "reviewer_approved";
            }
            var result = await work.ResolveAsync(request, status, reason, membership, now, ct);
            await work.CommitAsync(ct);
            return result;
        });
}
