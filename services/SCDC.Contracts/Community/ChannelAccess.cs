using SCDC.Contracts.Identity;

namespace SCDC.Contracts.Community;

public sealed record ChannelAccessRequest(
    AuthenticatedSession Actor,
    IdentityPurpose Purpose,
    Guid ServerId,
    Guid ChannelId,
    Guid OperationId,
    Guid? ExpectedMembershipId = null,
    long RoutingGeneration = 1,
    IdentityAccessContext Context = IdentityAccessContext.HttpCaller);

public sealed record ChannelAccessPermit(
    Guid Id,
    AccessOwner Owner,
    ChannelAccessRequest Request,
    IReadOnlyList<CommunityScope> Scopes,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Resolve by trusted owner key; callers impose a two-second deadline before opening their
/// local transaction. Each issued permit binds current membership, channel view and channel lifecycle scopes.</summary>
public interface IChannelAccessPermitIssuer
{
    Task<ChannelAccessPermit> AcquireAsync(ChannelAccessRequest request, CancellationToken cancellationToken);
}

