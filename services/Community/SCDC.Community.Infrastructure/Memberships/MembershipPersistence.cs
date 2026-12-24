using System.Globalization;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Memberships;

// Every caller holds the server mutation lock. All admission paths use this writer;
// no grants from a previous membership epoch are restored.
internal sealed class MembershipPersistence(ServerReader reader, TransactionalOutbox outbox)
{
    public async Task<JoinedMembership> PersistAsync(RelationalWorkScope scope, Guid server, Guid user,
        MembershipView? existing, Guid membershipId, DateTimeOffset now, CancellationToken ct)
    {
        if (existing is not null)
        {
            if (existing.Status != "left") throw AdmissionRules.Conflict("MEMBERSHIP_CHANGED", "The membership changed.");
            AdmissionRules.Capacity(AdmissionRules.Version(existing.Version));
            if (!await ChannelAccessMaintenance.BumpAsync(scope, server, user, false, ct)) AdmissionRules.Capacity(int.MaxValue);
            await using (var retire = scope.CreateCommand("""
                UPDATE community.access_scopes SET retired=true,version=version+1
                WHERE server_id=@server AND user_id=@user AND membership_id=@previous AND NOT retired
                """))
            {
                retire.Parameters.AddWithValue("server", server); retire.Parameters.AddWithValue("user", user);
                retire.Parameters.AddWithValue("previous", existing.MembershipId); await retire.ExecuteNonQueryAsync(ct);
            }
            await using var clear = scope.CreateCommand("""
                DELETE FROM community.member_roles WHERE server_id=@server AND user_id=@user;
                DELETE FROM community.channel_user_overrides WHERE server_id=@server AND user_id=@user;
                """);
            clear.Parameters.AddWithValue("server", server); clear.Parameters.AddWithValue("user", user); await clear.ExecuteNonQueryAsync(ct);
        }
        await using (var write = scope.CreateCommand(existing is null ? """
            INSERT INTO community.server_members(server_id,user_id,membership_id,joined_at) VALUES(@server,@user,@membership,@now)
            """ : """
            UPDATE community.server_members SET status=1,membership_id=@membership,version=version+1,joined_at=@now,
                left_at=NULL,nickname=NULL,timeout_until=NULL,invited_by_user_id=NULL
            WHERE server_id=@server AND user_id=@user AND status=2 AND membership_id=@previous
            """))
        {
            write.Parameters.AddWithValue("server", server); write.Parameters.AddWithValue("user", user);
            write.Parameters.AddWithValue("membership", membershipId); write.Parameters.AddWithValue("now", now);
            if (existing is not null) write.Parameters.AddWithValue("previous", existing.MembershipId);
            if (await write.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Membership changed outside the server lock.");
        }
        await CommunityScopeStore.EnsureAsync(scope, CommunityScopeStore.Membership(user, server, membershipId), ct);
        int version, access;
        await using (var bump = scope.CreateCommand("""
            UPDATE community.servers SET access_version=access_version+1 WHERE id=@server
                AND version<2147483647 AND access_version<2147483647 RETURNING version,access_version
            """))
        {
            bump.Parameters.AddWithValue("server", server);
            await using var rows = await bump.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) throw AdmissionRules.Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached.");
            version = rows.GetInt32(0); access = rows.GetInt32(1);
        }
        var membership = await reader.MembershipAsync(scope, user, server, ct) ?? throw new InvalidOperationException("Admitted membership was not found.");
        return new(membership, version, access);
    }
    public Task AppendJoinedAsync(RelationalWorkScope scope, Guid server, JoinedMembership joined, CancellationToken ct)
        => outbox.AppendAsync(scope, "Community.MembershipJoined.v1", "community.server", server, joined.ServerVersion,
            new { serverId = server, userId = joined.Membership.UserId, membershipId = joined.Membership.MembershipId,
                membershipVersion = joined.Membership.Version, accessVersion = joined.AccessVersion.ToString(CultureInfo.InvariantCulture) }, ct);
}
