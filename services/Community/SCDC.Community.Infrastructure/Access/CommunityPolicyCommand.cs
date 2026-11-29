using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Access;

namespace SCDC.Modules.Community.Infrastructure.Access;

internal sealed record CommunityPolicyWork(Guid OperationId, Guid ServerId, Guid ActorId, Guid SessionId,
    Guid MembershipId, CommunityPolicyCommand Command, SCDC.Contracts.Community.CommunityScope[] Scopes);
