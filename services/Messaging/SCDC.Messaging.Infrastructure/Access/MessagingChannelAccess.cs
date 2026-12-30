using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Infrastructure.Persistence;

namespace SCDC.Messaging.Infrastructure.Access;

internal sealed class MessagingChannelAccess(
    [FromKeyedServices(AccessOwner.Messaging)] IIdentityPermitIssuer identityIssuer,
    [FromKeyedServices(AccessOwner.Messaging)] IChannelAccessPermitIssuer communityIssuer,
    MessagingIdentityAccess identityAccess,
    TimeProvider clock) : IMessagingChannelAuthority
{
    public async Task<(IdentityPermit Identity, ChannelAccessPermit Community)> AcquireAsync(
        AuthenticatedSession actor,
        IdentityPurpose purpose,
        Guid serverId,
        Guid channelId,
        CancellationToken ct,
        Guid? expectedMembershipId = null,
        Guid? operation = null)
    {
        var operationId = operation ?? Guid.NewGuid();
        var identityRequest = new PermitRequest(actor, purpose, channelId, operationId);
        var communityRequest = new ChannelAccessRequest(actor, purpose, serverId, channelId, operationId, expectedMembershipId);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));

        IdentityPermit identityPermit;
        ChannelAccessPermit communityPermit;
        try
        {
            identityPermit = await identityIssuer.AcquireAsync(identityRequest, deadline.Token).WaitAsync(deadline.Token);
            communityPermit = await communityIssuer.AcquireAsync(communityRequest, deadline.Token).WaitAsync(deadline.Token);
        }
        catch (AccessCheckException failure) { throw Failure(failure.Code); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failure("AUTHORITY_UNAVAILABLE"); }
        catch (Exception failure) when (DatabaseAvailability.IsUnavailable(failure)) { throw Failure("AUTHORITY_UNAVAILABLE"); }

        var now = clock.GetUtcNow();
        if (identityPermit.Request != identityRequest
            || identityPermit.Owner != AccessOwner.Messaging
            || identityPermit.Request.Context != IdentityAccessContext.HttpCaller
            || identityPermit.IssuedAt > now.AddMilliseconds(200)
            || identityPermit.ExpiresAt > identityPermit.IssuedAt.AddSeconds(5)
            || identityPermit.ExpiresAt > actor.AccessExpiresAt)
            throw Failure("ACCESS_CHANGED");

        ValidateCommunityPermit(communityPermit, communityRequest, now);
        return (identityPermit, communityPermit);
    }

    public async Task AdmitAsync(
        MessagingDbContext db,
        IdentityPermit identityPermit,
        ChannelAccessPermit communityPermit,
        CancellationToken ct)
    {
        await identityAccess.AdmitAsync(db, identityPermit, ct);
        ValidateCommunityPermit(communityPermit, communityPermit.Request, clock.GetUtcNow());

        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var transaction = (NpgsqlTransaction)(db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("A local Messaging transaction is required."));

        foreach (var stamp in communityPermit.Scopes.OrderBy(ScopeKey, StringComparer.Ordinal))
        {
            await using (var create = new NpgsqlCommand("""
                INSERT INTO messaging.access_fences(authority, scope_kind, user_id, server_id, channel_id, membership_id, permission_code, min_epoch)
                VALUES(2, @kind, @user, @server, @channel, @member, @permission, 1)
                ON CONFLICT DO NOTHING
                """, connection, transaction))
            {
                Bind(create, stamp);
                await create.ExecuteNonQueryAsync(ct);
            }

            await using var read = new NpgsqlCommand("""
                SELECT min_epoch FROM messaging.access_fences
                WHERE authority = 2
                  AND scope_kind = @kind
                  AND user_id = @user
                  AND session_id = '00000000-0000-0000-0000-000000000000'
                  AND server_id = @server
                  AND channel_id = @channel
                  AND membership_id = @member
                  AND permission_code = @permission
                FOR SHARE
                """, connection, transaction);
            Bind(read, stamp);
            if (await read.ExecuteScalarAsync(ct) is not long floor || stamp.Epoch < floor)
                throw Failure("ACCESS_CHANGED");
        }
    }

    public async Task EnsureAsync(
        MessagingDbContext db,
        IdentityPermit identityPermit,
        ChannelAccessPermit communityPermit,
        CancellationToken ct)
    {
        await identityAccess.EnsureAsync(db, identityPermit, ct);
        if (communityPermit.ExpiresAt <= clock.GetUtcNow().AddMilliseconds(250))
            throw Failure("ACCESS_CHANGED");
        if (!await db.Database.SqlQuery<bool>($"SELECT clock_timestamp() < {communityPermit.ExpiresAt}-interval '250 milliseconds' AS \"Value\"").SingleAsync(ct))
            throw Failure("ACCESS_CHANGED");
    }

    private static void ValidateCommunityPermit(ChannelAccessPermit permit, ChannelAccessRequest expectedRequest, DateTimeOffset now)
    {
        var actor = expectedRequest.Actor;
        if (permit.Request != expectedRequest
            || permit.Owner != AccessOwner.Messaging
            || permit.Request.RoutingGeneration != 1
            || permit.Request.Context != IdentityAccessContext.HttpCaller
            || permit.Request.Purpose is < IdentityPurpose.ChannelRead or > IdentityPurpose.ChannelDeleteOwn
            || permit.IssuedAt > now.AddMilliseconds(200)
            || permit.ExpiresAt > permit.IssuedAt.AddSeconds(5)
            || permit.ExpiresAt > actor.AccessExpiresAt
            || permit.ExpiresAt - now < TimeSpan.FromMilliseconds(1500)
            || permit.Scopes.Count != 3
            || permit.Scopes.Select(s => s.Kind).Distinct().Count() != 3)
            throw Failure("ACCESS_CHANGED");

        var member = permit.Scopes.SingleOrDefault(s => s.Kind == 3);
        var channelAccess = permit.Scopes.SingleOrDefault(s => s.Kind == 4);
        var lifecycle = permit.Scopes.SingleOrDefault(s => s.Kind == 6);
        if (member is null || channelAccess is null || lifecycle is null
            || member.UserId != actor.UserId || member.MembershipId == Guid.Empty || member.ChannelId != Guid.Empty
            || channelAccess.UserId != actor.UserId || channelAccess.MembershipId != member.MembershipId || channelAccess.ChannelId != expectedRequest.ChannelId
            || lifecycle.UserId != Guid.Empty || lifecycle.MembershipId != Guid.Empty || lifecycle.ChannelId != expectedRequest.ChannelId
            || permit.Scopes.Any(s => s.Epoch <= 0 || s.ServerId != expectedRequest.ServerId || s.Permission != "")
            || (expectedRequest.ExpectedMembershipId is Guid expectedMembership && member.MembershipId != expectedMembership))
            throw Failure("ACCESS_CHANGED");
    }

    private static string ScopeKey(CommunityScope s) =>
        $"{s.Kind}:{s.UserId:D}:{s.ServerId:D}:{s.ChannelId:D}:{s.MembershipId:D}:{s.Permission}";

    private static void Bind(NpgsqlCommand command, CommunityScope scope)
    {
        command.Parameters.AddWithValue("kind", scope.Kind);
        command.Parameters.AddWithValue("user", scope.UserId);
        command.Parameters.AddWithValue("server", scope.ServerId);
        command.Parameters.AddWithValue("channel", scope.ChannelId);
        command.Parameters.AddWithValue("member", scope.MembershipId);
        command.Parameters.AddWithValue("permission", scope.Permission);
    }

    private static MessagingAccessFailure Failure(string code) => new(code switch
    {
        "Common.Unauthorized" or "SESSION_INVALID" => Error.Unauthorized("Common.Unauthorized", "The current session is not available."),
        "ACCOUNT_ACCESS_DENIED" => Error.Forbidden("ACCOUNT_ACCESS_DENIED", "An active account with verified primary email is required."),
        "RESOURCE_NOT_FOUND" => Error.NotFound("RESOURCE_NOT_FOUND", "The requested channel is not available."),
        "ACCESS_CHANGED" => Error.Conflict("ACCESS_CHANGED", "Access changed. Reload before trying again."),
        "ACCESS_PENDING" => Error.ServiceUnavailable("ACCESS_PENDING", "Access is being changed. Reconcile before trying again."),
        _ => Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request.")
    });
}

