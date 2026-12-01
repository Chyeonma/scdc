using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Access;

internal sealed class ChannelAccessPermitIssuer(
    RelationalWorkScopeFactory scopes,
    CommunityManagementGuard management,
    CommunityChannelGuard guard,
    TimeProvider clock) : IChannelAccessPermitIssuer
{
    public async Task<ChannelAccessPermit> AcquireAsync(ChannelAccessRequest request, CancellationToken cancellationToken)
    {
        if (request.Purpose is < IdentityPurpose.ChannelRead or > IdentityPurpose.ChannelDeleteOwn
            || request.Context != IdentityAccessContext.HttpCaller
            || request.RoutingGeneration != 1
            || request.Actor.UserId == Guid.Empty
            || request.Actor.SessionId == Guid.Empty
            || request.Actor.SecurityStamp == Guid.Empty
            || request.ServerId == Guid.Empty
            || request.ChannelId == Guid.Empty
            || request.OperationId == Guid.Empty
            || request.ExpectedMembershipId == Guid.Empty)
            throw new AccessCheckException("INVALID_PERMIT_REQUEST");

        var actor = new AccountActor(
            request.Actor.UserId,
            request.Actor.SessionId,
            request.Actor.SecurityStamp,
            request.Actor.AccessExpiresAt,
            request.ExpectedMembershipId);

        var identityPermit = await management.PrepareAsync(actor, request.ServerId, false, cancellationToken);
        await using var local = await scopes.OpenAsync(cancellationToken);
        ChannelLease lease;
        try
        {
            lease = await guard.AcquireCoreAsync(local, actor, request.ServerId, request.ChannelId, false, null, cancellationToken, identityPermit);
            if (lease.Channel.View.Kind != "text")
                throw PermissionFailure.Missing();
        }
        catch (PermissionFailure failure)
        {
            throw new AccessCheckException(failure.Error.Code);
        }

        if (request.ExpectedMembershipId is Guid expectedMembership && lease.Server.MembershipId != expectedMembership)
            throw new AccessCheckException("ACCESS_CHANGED");

        var stamps = new List<CommunityScope>(3);
        foreach (var scope in new[]
        {
            CommunityScopeStore.Membership(actor.UserId, request.ServerId, lease.Server.MembershipId),
            CommunityScopeStore.Channel(actor.UserId, request.ServerId, request.ChannelId, lease.Server.MembershipId),
            CommunityScopeStore.Lifecycle(request.ServerId, request.ChannelId)
        })
        {
            await using var query = local.CreateCommand("SELECT current_epoch FROM community.access_scopes WHERE " + CommunityScopeStore.Match + " FOR SHARE");
            CommunityScopeStore.Bind(query, scope);
            stamps.Add(scope with { Epoch = (long)(await query.ExecuteScalarAsync(cancellationToken))! });
        }

        var now = clock.GetUtcNow();
        var expires = new[] { lease.Server.Account.SessionExpiresAt, request.Actor.AccessExpiresAt, now.AddSeconds(5) }.Min();
        if (expires - now < TimeSpan.FromMilliseconds(1500))
            throw new AccessCheckException("ACCESS_CHANGED");

        await management.EnsureAsync(local, lease.Server.Account, cancellationToken);
        await local.CommitAsync(cancellationToken);
        return new(Guid.NewGuid(), AccessOwner.Messaging, request, stamps.AsReadOnly(), now, expires);
    }
}

