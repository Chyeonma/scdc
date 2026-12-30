using static SCDC.Modules.Community.Infrastructure.Channels.ChannelPersistence;
using static SCDC.Modules.Community.Features.Channels.Application.ChannelRules;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Channels.Application;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Channels;

internal sealed class ChannelPolicyWriter(CommunityChannelGuard guard, ChannelReader reader, ChannelPersistence writes)
{
    internal async Task<object?> DeleteAsync(RelationalWorkScope scope, AccountActor actor, Guid server, Guid channel,
        string expectedVersion, IdentityPermit permit, Guid? acceptedOperation, CancellationToken ct)
    {
        var expected = Version(expectedVersion, "expectedVersion");
        var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, true, "manage_channels", ct, permit, acceptedOperation);
        if (lease.Channel.Version != expected)
            throw PermissionFailure.Conflict("VERSION_CONFLICT", "The channel has changed. Reload before deleting.");
        if (lease.Channel.View.Kind != "text") throw Invalid("kind", "Only text channels can be deleted.");
        Capacity(lease.Server, lease.Channel.Version, lease.Channel.AccessVersion);
        await Write(scope, """
            UPDATE community.channels SET status=3, deleted_at=clock_timestamp(), access_version=access_version+1
            WHERE space_id=@channel AND server_id=@server
            """, ct, ("channel", channel), ("server", server));
        await writes.ChangedAsync(scope, server, channel, lease.Server, "channel_deleted", lease.Channel.AccessVersion + 1, ct);
        return true;
    }

    internal async Task<object?> ReplacePolicyAsync(RelationalWorkScope scope, AccountActor actor, Guid server, Guid channel, ReplaceChannelAccessCommand command, IdentityPermit permit, Guid? acceptedOperation, CancellationToken ct)
    {
        var expected = Version(command.ExpectedAccessVersion, "expectedAccessVersion");
        if (command.DefaultView is not ("allow" or "deny")) throw Invalid("defaultView", "Choose allow or deny.");
        var roles = command.RoleOverrides; var members = command.MemberOverrides;
        if (roles is null || roles.Count > 21 || roles.Any(r => r is null || r.RoleId == Guid.Empty || r.Effect is not ("allow" or "deny")) || roles.Select(r => r.RoleId).Distinct().Count() != roles.Count)
            throw Invalid("roleOverrides", "Specify distinct roles with allow or deny effects.");
        if (members is null || members.Any(m => m is null || m.UserId == Guid.Empty || m.MembershipId == Guid.Empty || m.Effect is not ("allow" or "deny")) || members.Select(m => m.UserId).Distinct().Count() != members.Count)
            throw Invalid("memberOverrides", "Specify distinct members with an epoch and allow or deny effect.");
        var lease = await guard.AcquireCoreAsync(scope, actor, server, channel, true, "manage_channel_access", ct, permit, acceptedOperation);
        if (lease.Channel.AccessVersion != expected) throw PermissionFailure.Conflict("VERSION_CONFLICT", "The access configuration has changed. Reload before saving.");
        await ValidateTargets(scope, server, roles, members, ct);
        var old = await reader.AccessAsync(scope, server, lease.Channel, ct);
        if (old.DefaultView == command.DefaultView && old.RoleOverrides.SequenceEqual(roles.OrderBy(r => r.RoleId)) && old.MemberOverrides.SequenceEqual(members.OrderBy(m => m.UserId)))
        { return old; }
        Capacity(lease.Server, lease.Channel.Version, lease.Channel.AccessVersion);
        await Write(scope, """
            DELETE FROM community.channel_role_overrides WHERE space_id=@channel;
            DELETE FROM community.channel_user_overrides WHERE space_id=@channel;
            INSERT INTO community.channel_role_overrides(space_id,server_id,role_id,permission_code,effect)
                SELECT @channel,@server,role,'channel_view',effect FROM unnest(@roles::uuid[],@roleEffects::smallint[]) AS item(role,effect);
            INSERT INTO community.channel_user_overrides(space_id,server_id,user_id,membership_id,permission_code,effect)
                SELECT @channel,@server,user_id,epoch,'channel_view',effect FROM unnest(@users::uuid[],@epochs::uuid[],@memberEffects::smallint[]) AS item(user_id,epoch,effect);
            UPDATE community.channels SET default_view=@view,access_version=access_version+1 WHERE space_id=@channel;
            """, ct, ("channel", channel), ("server", server), ("roles", roles.Select(r => r.RoleId).ToArray()), ("roleEffects", roles.Select(r => Effect(r.Effect)).ToArray()),
            ("users", members.Select(m => m.UserId).ToArray()), ("epochs", members.Select(m => m.MembershipId).ToArray()), ("memberEffects", members.Select(m => Effect(m.Effect)).ToArray()), ("view", Effect(command.DefaultView)));
        await writes.ChangedAsync(scope, server, channel, lease.Server, "channel_access_changed", expected + 1, ct);
        var state = await reader.StateAsync(scope, server, channel, false, ct) ?? throw new InvalidOperationException("Updated channel missing.");
        var result = await reader.AccessAsync(scope, server, state, ct);
        return result;
    }
    private static async Task ValidateTargets(RelationalWorkScope scope, Guid server, IReadOnlyList<RoleOverride> roles, IReadOnlyList<MemberOverride> members, CancellationToken ct)
    {
        await using (var query = scope.CreateCommand("SELECT count(*) FROM community.roles WHERE server_id=@server AND id=ANY(@roles)"))
        {
            query.Parameters.AddWithValue("server", server); query.Parameters.AddWithValue("roles", roles.Select(r => r.RoleId).ToArray());
            if ((long)(await query.ExecuteScalarAsync(ct))! != roles.Count) throw Invalid("roleOverrides", "Every role must belong to this community.");
        }
        await using var memberQuery = scope.CreateCommand("SELECT user_id,membership_id,status FROM community.server_members WHERE server_id=@server AND user_id=ANY(@users)");
        memberQuery.Parameters.AddWithValue("server", server); memberQuery.Parameters.AddWithValue("users", members.Select(m => m.UserId).ToArray());
        var targets = members.ToDictionary(m => m.UserId); var count = 0;
        await using var rows = await memberQuery.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            count++;
            if (targets[rows.GetGuid(0)].MembershipId != rows.GetGuid(1)) throw PermissionFailure.Conflict("MEMBERSHIP_CHANGED", "A member has a different membership epoch.");
            if (rows.GetInt16(2) != 1) throw Invalid("memberOverrides", "Every member must be active.");
        }
        if (count != members.Count) throw Invalid("memberOverrides", "Every member must belong to this community.");
    }

}
