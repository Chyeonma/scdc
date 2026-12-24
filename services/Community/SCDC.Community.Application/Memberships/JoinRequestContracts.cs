using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Memberships.Application;

public sealed record JoinRequestView(Guid Id, Guid ServerId, Guid UserId, string Status, string? Reason,
    Guid? MembershipId, DateTimeOffset CreatedAt, DateTimeOffset? ResolvedAt, string Version);
public sealed record MyJoinRequest(JoinRequestView? Request);
public sealed record JoinOutcome(MembershipView? Membership, JoinRequestView? Request);
public interface IJoinRequestService
{
    Task<Result<MyJoinRequest>> MineAsync(AccountActor actor, Guid server, CancellationToken ct);
    Task<Result<CommunityPage<JoinRequestView>>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, string? status, CancellationToken ct);
    Task<Result<JoinRequestView>> ResolveAsync(AccountActor actor, Guid server, Guid request, string? expectedVersion, string decision, CancellationToken ct);
}
internal interface IJoinRequestQueries
{
    Task<MyJoinRequest> MineAsync(AccountActor actor, Guid server, CancellationToken ct);
    Task<CommunityPage<JoinRequestView>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, string? status, CancellationToken ct);
    Task<Guid> ReviewTargetAsync(AccountActor actor, Guid server, Guid request, CancellationToken ct);
}
internal interface IJoinRequestTransactions
{
    Task<IJoinRequestTransaction> OpenAsync(AccountActor actor, Guid server, bool review, Guid? peer, CancellationToken ct);
}
internal interface IJoinRequestTransaction : IAdmissionTransaction
{
    Task<JoinRequestView?> FindAsync(Guid request, CancellationToken ct);
    Task<MembershipView?> MembershipAsync(Guid user, CancellationToken ct);
    Task<MembershipView> AdmitAsync(Guid user, Guid membership, DateTimeOffset now, CancellationToken ct);
    Task<JoinRequestView> ResolveAsync(Guid request, string status, string reason, Guid? membership, DateTimeOffset now, CancellationToken ct);
}
