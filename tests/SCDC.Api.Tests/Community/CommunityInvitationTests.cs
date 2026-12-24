using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Infrastructure.Invitations;
using SCDC.Api.Tests.Infrastructure;

namespace SCDC.Api.Tests.Community;

public sealed partial class CommunityApiTests
{
    [Fact]
    public async Task Expired_invitations_deny_access_and_cleanup_envelopes_without_deleting_history()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var invite = Guid.CreateVersion7(); var direct = Guid.CreateVersion7();
        var secrets = _factory.Services.GetRequiredService<IInviteSecrets>();
        var secret = secrets.Create(server, invite); var token = new Uri(secrets.Link(server, invite, secret.ProtectedToken)).Fragment[7..];
        await SqlAsync("""
            INSERT INTO community.invites(id,server_id,code_hash,protected_token,created_by_user_id,created_at,expires_at)
                VALUES(@id,@server,@hash,@envelope,@owner,clock_timestamp()-interval '2 hours',clock_timestamp()-interval '1 hour');
            INSERT INTO community.member_invitations(id,server_id,recipient_user_id,created_by_user_id,created_at,expires_at)
                VALUES(@direct,@server,@user,@owner,clock_timestamp()-interval '8 days',clock_timestamp()-interval '1 day');
            """, ("id", invite), ("direct", direct), ("server", server), ("hash", secret.Hash), ("envelope", secret.ProtectedToken), ("owner", _owner.UserId), ("user", _other.UserId));
        await AssertErrorAsync(await InvitePreviewAsync(token), HttpStatusCode.BadRequest, "INVITE_INVALID");
        await AssertErrorAsync(await InviteJoinAsync(token), HttpStatusCode.BadRequest, "INVITE_INVALID");
        Assert.Equal(HttpStatusCode.Conflict, (await AcceptInvitationAsync(direct)).StatusCode);
        var inbox = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/v1/member-invitations?status=expired", _other));
        Assert.Contains(inbox.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == direct && item.GetProperty("status").GetString() == "expired");
        using var worker = ActivatorUtilities.CreateInstance<InvitationCleanupWorker>(_factory.Services);
        await worker.CleanAsync(CancellationToken.None);
        Assert.Equal(true, await SqlAsync("SELECT protected_token IS NULL FROM community.invites WHERE id=@id", ("id", invite)));
        Assert.Equal("expired", await SqlAsync("SELECT status FROM community.member_invitations WHERE id=@id", ("id", direct)));
        Assert.Equal(0L, await OtherMembershipsAsync(server));
        var fresh = await JsonAsync(await DirectInviteAsync(server, _other.UserId));
        Assert.NotEqual(direct, fresh.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Invitation_pagination_binds_cursor_to_actor_server_collection_and_limit()
    {
        var server = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        for (var i = 0; i < 3; i++) (await InviteCreateAsync(server)).EnsureSuccessStatusCode();
        var first = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites?limit=1", _owner));
        var cursor = Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!);
        var second = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites?limit=1&cursor={cursor}", _owner));
        Assert.NotEqual(first.GetProperty("items")[0].GetProperty("id").GetGuid(), second.GetProperty("items")[0].GetProperty("id").GetGuid());
        var otherServer = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        foreach (var url in new[] { $"/api/v1/servers/{server}/invites?limit=2&cursor={cursor}", $"/api/v1/servers/{otherServer}/invites?limit=1&cursor={cursor}", $"/api/v1/servers/{server}/member-invitations?limit=1&cursor={cursor}" })
            await AssertErrorAsync(await SendAsync(HttpMethod.Get, url, _owner), HttpStatusCode.BadRequest, "CURSOR_INVALID");
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites?limit=1&cursor={cursor}", _other), HttpStatusCode.BadRequest, "CURSOR_INVALID");
    }

    [Fact]
    public async Task Revoke_racing_final_use_keeps_only_a_membership_committed_before_revocation()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var created = await JsonAsync(await InviteCreateAsync(server, maxUses: 1));
        var invite = created.GetProperty("invite").GetProperty("id").GetGuid(); var token = InviteToken(created);
        var results = await Task.WhenAll(InviteJoinAsync(token), SendAsync(HttpMethod.Delete, $"/api/v1/servers/{server}/invites/{invite}?expectedVersion=1", _owner));
        Assert.Equal(HttpStatusCode.NoContent, results[1].StatusCode);
        Assert.Contains(results[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        var expected = results[0].StatusCode == HttpStatusCode.OK ? 1L : 0L;
        Assert.Equal(expected, await OtherMembershipsAsync(server));
        Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), await SqlAsync("SELECT use_count::text FROM community.invites WHERE id=@id", ("id", invite)));
        await AssertErrorAsync(await InviteJoinAsync(token), HttpStatusCode.BadRequest, "INVITE_INVALID");
    }

    private Task<HttpResponseMessage> InviteCreateAsync(Guid server, Guid? operation = null, int? expires = 604800, int? maxUses = null, Actor? actor = null)
        => SendAsync(HttpMethod.Post, $"/api/v1/servers/{server}/invites", actor ?? _owner,
            new { clientOperationId = operation ?? Guid.NewGuid(), expiresInSeconds = expires, maxUses });
    private Task<HttpResponseMessage> InvitePreviewAsync(string token, Actor? actor = null)
        => SendAsync(HttpMethod.Post, "/api/v1/invites/preview", actor ?? _other, new { token });
    private Task<HttpResponseMessage> InviteJoinAsync(string token, Actor? actor = null)
        => SendAsync(HttpMethod.Post, "/api/v1/invites/join", actor ?? _other, new { token });
    private static string InviteToken(JsonElement creation)
        => new Uri(creation.GetProperty("inviteUrl").GetString()!).Fragment["#token=".Length..];
    private Task<HttpResponseMessage> DirectInviteAsync(Guid server, Guid recipient, Guid? operation = null, Actor? actor = null)
        => SendAsync(HttpMethod.Post, $"/api/v1/servers/{server}/member-invitations", actor ?? _owner,
            new { clientOperationId = operation ?? Guid.NewGuid(), recipientUserId = recipient });
    private Task<HttpResponseMessage> AcceptInvitationAsync(Guid invitation, Actor? actor = null)
        => SendAsync(HttpMethod.Post, $"/api/v1/member-invitations/{invitation}/accept", actor ?? _other);

    [Fact]
    public async Task Invitation_link_creation_replay_copy_and_restart_preserve_one_secret_without_leaking_it_in_metadata()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var operation = Guid.NewGuid();
        var response = await InviteCreateAsync(server, operation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode); Assert.True(response.Headers.CacheControl?.NoStore);
        var creation = await JsonAsync(response); var invite = creation.GetProperty("invite"); var id = invite.GetProperty("id").GetGuid();
        var token = InviteToken(creation); Assert.Equal(43, token.Length); Assert.Equal("0", invite.GetProperty("useCount").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token))),
            await SqlAsync("SELECT code_hash FROM community.invites WHERE id=@id", ("id", id)));
        Assert.DoesNotContain(token, (string)(await SqlAsync("SELECT protected_token FROM community.invites WHERE id=@id", ("id", id)))!);
        var replay = await InviteCreateAsync(server, operation); Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(creation.GetProperty("inviteUrl").GetString(), (await JsonAsync(replay)).GetProperty("inviteUrl").GetString());
        await AssertErrorAsync(await InviteCreateAsync(server, operation, maxUses: 2), HttpStatusCode.Conflict, "OPERATION_CONFLICT");
        var listing = await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites", _owner);
        Assert.DoesNotContain(token, await listing.Content.ReadAsStringAsync());
        Assert.DoesNotContain("protectedToken", await listing.Content.ReadAsStringAsync());
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM community.outbox_events WHERE payload::text LIKE @secret", ("secret", "%" + token + "%")));
        await using var restarted = new SCDCWebApplicationFactory(); using var client = restarted.CreateClient();
        var copied = await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites/{id}/link", _owner, client: client);
        Assert.Equal(HttpStatusCode.OK, copied.StatusCode); Assert.True(copied.Headers.CacheControl?.NoStore);
        Assert.Equal(creation.GetProperty("inviteUrl").GetString(), (await JsonAsync(copied)).GetProperty("inviteUrl").GetString());
    }

    [Fact]
    public async Task Invitation_preview_does_not_grant_access_or_reserve_uses_and_last_use_has_one_winner()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var creation = await JsonAsync(await InviteCreateAsync(server, maxUses: 1)); var token = InviteToken(creation);
        var preview = await JsonAsync(await InvitePreviewAsync(token));
        Assert.Equal(server, preview.GetProperty("server").GetProperty("id").GetGuid());
        Assert.False(preview.GetProperty("server").TryGetProperty("myMembership", out _));
        Assert.False(preview.GetProperty("server").TryGetProperty("ownerUserId", out _));
        Assert.Equal(1, preview.GetProperty("remainingUses").GetInt32()); Assert.Equal(0L, await OtherMembershipsAsync(server));
        var third = await RegisterAsync();
        var results = await Task.WhenAll(InviteJoinAsync(token), InviteJoinAsync(token, third));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("1", await SqlAsync("SELECT use_count::text FROM community.invites WHERE server_id=@id", ("id", server)));
        Assert.Equal(1L, await JoinedEventsAsync(server));
        Assert.Equal(true, await SqlAsync("SELECT protected_token IS NULL FROM community.invites WHERE server_id=@id", ("id", server)));
    }

    [Fact]
    public async Task Invitation_join_bypasses_approval_and_replays_do_not_consume_another_use()
    {
        var server = (await ApprovalServerAsync()).GetProperty("id").GetGuid();
        (await JoinAsync(server)).EnsureSuccessStatusCode();
        var token = InviteToken(await JsonAsync(await InviteCreateAsync(server, maxUses: 3)));
        var membership = await JsonAsync(await InviteJoinAsync(token));
        var replay = await JsonAsync(await InviteJoinAsync(token));
        Assert.Equal(membership.GetProperty("membershipId").GetGuid(), replay.GetProperty("membershipId").GetGuid());
        Assert.Equal("1", await SqlAsync("SELECT use_count::text FROM community.invites WHERE server_id=@id", ("id", server)));
        Assert.Equal("joined_elsewhere", (await JsonAsync(await MyRequestAsync(server))).GetProperty("request").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Unlimited_invitation_counter_crosses_int32_without_exhaustion_or_rounding()
    {
        var server = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        var creation = await JsonAsync(await InviteCreateAsync(server, expires: null)); var id = creation.GetProperty("invite").GetProperty("id").GetGuid();
        await SqlAsync("UPDATE community.invites SET use_count=2147483647 WHERE id=@id", ("id", id));
        Assert.Equal(HttpStatusCode.OK, (await InviteJoinAsync(InviteToken(creation))).StatusCode);
        var page = await JsonAsync(await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites", _owner));
        var invite = page.GetProperty("items")[0];
        Assert.Equal("2147483648", invite.GetProperty("useCount").GetString());
        Assert.Equal("1", invite.GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Null, invite.GetProperty("maxUses").ValueKind);
    }

    [Fact]
    public async Task Revoke_blocks_preview_and_join_and_preserves_already_committed_membership()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var creation = await JsonAsync(await InviteCreateAsync(server)); var token = InviteToken(creation);
        var id = creation.GetProperty("invite").GetProperty("id").GetGuid();
        (await InviteJoinAsync(token)).EnsureSuccessStatusCode();
        var revoked = await SendAsync(HttpMethod.Delete, $"/api/v1/servers/{server}/invites/{id}?expectedVersion=1", _owner);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        await AssertErrorAsync(await InvitePreviewAsync(token), HttpStatusCode.BadRequest, "INVITE_INVALID");
        await AssertErrorAsync(await InviteJoinAsync(token), HttpStatusCode.BadRequest, "INVITE_INVALID");
        Assert.Equal(1L, await OtherMembershipsAsync(server));
        Assert.Equal(true, await SqlAsync("SELECT protected_token IS NULL FROM community.invites WHERE id=@id", ("id", id)));
    }

    [Fact]
    public async Task Missing_invitation_key_returns_503_without_replacing_the_token_or_creation_receipt()
    {
        var server = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        var creation = await JsonAsync(await InviteCreateAsync(server)); var id = creation.GetProperty("invite").GetProperty("id").GetGuid();
        var before = await SqlAsync("SELECT code_hash FROM community.invites WHERE id=@id", ("id", id));
        var directory = Directory.CreateTempSubdirectory("scdc-invite-missing-key-").FullName;
        using var noKeys = _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration)
            => configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Modules:Community:KeyRingPath"] = directory })));
        using var client = noKeys.CreateClient();
        var response = await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites/{id}/link", _owner, client: client);
        await AssertErrorAsync(response, HttpStatusCode.ServiceUnavailable, "INVITE_KEY_UNAVAILABLE");
        Assert.Equal(before, await SqlAsync("SELECT code_hash FROM community.invites WHERE id=@id", ("id", id)));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM community.invites WHERE server_id=@server", ("server", server)));
    }

    [Fact]
    public async Task Direct_invitation_is_private_only_recipient_owned_and_accept_replay_keeps_one_epoch()
    {
        var publicId = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        await AssertErrorAsync(await DirectInviteAsync(publicId, _other.UserId), HttpStatusCode.Conflict, "PRIVATE_SERVER_REQUIRED");
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var operation = Guid.NewGuid(); var response = await DirectInviteAsync(server, _other.UserId, operation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var invitation = await JsonAsync(response); var id = invitation.GetProperty("id").GetGuid();
        Assert.Equal(TimeSpan.FromDays(7), invitation.GetProperty("expiresAt").GetDateTimeOffset() - invitation.GetProperty("createdAt").GetDateTimeOffset());
        var duplicate = await JsonAsync(await DirectInviteAsync(server, _other.UserId));
        Assert.Equal(id, duplicate.GetProperty("id").GetGuid()); Assert.Equal(invitation.GetProperty("expiresAt").GetString(), duplicate.GetProperty("expiresAt").GetString());
        Assert.Equal(id, (await JsonAsync(await DirectInviteAsync(server, _other.UserId, operation))).GetProperty("id").GetGuid());
        var inbox = await JsonAsync(await SendAsync(HttpMethod.Get, "/api/v1/member-invitations", _other));
        Assert.Contains(inbox.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal(0L, await OtherMembershipsAsync(server));
        await AssertErrorAsync(await AcceptInvitationAsync(id, _owner), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        var accepts = await Task.WhenAll(AcceptInvitationAsync(id), AcceptInvitationAsync(id));
        foreach (var accepted in accepts) Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal((await JsonAsync(accepts[0])).GetProperty("membershipId").GetGuid(), (await JsonAsync(accepts[1])).GetProperty("membershipId").GetGuid());
        Assert.Equal(1L, await OtherMembershipsAsync(server)); Assert.Equal(1L, await JoinedEventsAsync(server));
        await SqlAsync("UPDATE community.server_members SET status=2,left_at=clock_timestamp(),version=version+1 WHERE server_id=@server AND user_id=@user", ("server", server), ("user", _other.UserId));
        await AssertErrorAsync(await AcceptInvitationAsync(id), HttpStatusCode.Conflict, "INVITATION_NOT_PENDING");
        Assert.Equal("left", await SqlAsync("SELECT CASE status WHEN 1 THEN 'active' ELSE 'left' END FROM community.server_members WHERE server_id=@server AND user_id=@user", ("server", server), ("user", _other.UserId)));
    }

    [Fact]
    public async Task Direct_accept_reject_cancel_race_has_one_terminal_decision()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var id = (await JsonAsync(await DirectInviteAsync(server, _other.UserId))).GetProperty("id").GetGuid();
        var results = await Task.WhenAll(AcceptInvitationAsync(id),
            SendAsync(HttpMethod.Post, $"/api/v1/member-invitations/{id}/reject", _other, new { expectedVersion = "1" }),
            SendAsync(HttpMethod.Delete, $"/api/v1/servers/{server}/member-invitations/{id}?expectedVersion=1", _owner));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Equal(2, results.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        var status = await SqlAsync("SELECT status FROM community.member_invitations WHERE id=@id", ("id", id));
        Assert.Equal(status as string == "accepted" ? 1L : 0L, await OtherMembershipsAsync(server));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invitation_issued_by_member_survives_creator_losing_invite_permission_or_leaving_fixture(bool left)
    {
        var server = (await JsonAsync(await CreateAsync())).GetProperty("id").GetGuid();
        var membership = await JsonAsync(await JoinAsync(server));
        var role = await JsonAsync(await RoleCreateAsync(server, permissions: ["manage_invites"]));
        var assigned = await JsonAsync(await RoleSetAsync(server, membership, [role.GetProperty("id").GetGuid()]));
        var creation = await JsonAsync(await InviteCreateAsync(server, actor: _other)); var token = InviteToken(creation);
        (await RoleSetAsync(server, assigned, [])).EnsureSuccessStatusCode();
        if (left) await SqlAsync("UPDATE community.server_members SET status=2,left_at=clock_timestamp(),version=version+1 WHERE server_id=@server AND user_id=@user", ("server", server), ("user", _other.UserId));
        var id = creation.GetProperty("invite").GetProperty("id").GetGuid();
        var forbidden = await SendAsync(HttpMethod.Get, $"/api/v1/servers/{server}/invites/{id}/link", _other);
        Assert.Equal(left ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden, forbidden.StatusCode);
        var third = await RegisterAsync();
        Assert.Equal(HttpStatusCode.OK, (await InviteJoinAsync(token, third)).StatusCode);
    }

    [Fact]
    public async Task Joining_via_link_cancels_direct_invitation_and_does_not_reactivate_it()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var direct = (await JsonAsync(await DirectInviteAsync(server, _other.UserId))).GetProperty("id").GetGuid();
        var token = InviteToken(await JsonAsync(await InviteCreateAsync(server)));
        (await InviteJoinAsync(token)).EnsureSuccessStatusCode();
        Assert.Equal("joined_elsewhere", await SqlAsync("SELECT reason FROM community.member_invitations WHERE id=@id", ("id", direct)));
        await AssertErrorAsync(await AcceptInvitationAsync(direct), HttpStatusCode.Conflict, "INVITATION_NOT_PENDING");
    }

    [Fact]
    public async Task Invitation_join_outbox_fault_rolls_back_membership_consumption_and_pending_transitions()
    {
        var server = (await JsonAsync(await CreateAsync(visibility: "private"))).GetProperty("id").GetGuid();
        var creation = await JsonAsync(await InviteCreateAsync(server, maxUses: 1)); var token = InviteToken(creation);
        var trigger = "invite_fault_" + Guid.NewGuid().ToString("N");
        await SqlAsync($"""
            CREATE FUNCTION community.{trigger}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                IF NEW.aggregate_id='{server}' AND NEW.event_type='Community.MembershipJoined.v1' THEN RAISE EXCEPTION 'synthetic outbox fault'; END IF;
                RETURN NEW; END $$;
            CREATE TRIGGER {trigger} BEFORE INSERT ON community.outbox_events FOR EACH ROW EXECUTE FUNCTION community.{trigger}();
            """);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await InviteJoinAsync(token)).StatusCode);
            Assert.Equal(0L, await OtherMembershipsAsync(server));
            Assert.Equal("0", await SqlAsync("SELECT use_count::text FROM community.invites WHERE server_id=@server", ("server", server)));
            Assert.Equal(true, await SqlAsync("SELECT protected_token IS NOT NULL FROM community.invites WHERE server_id=@server", ("server", server)));
        }
        finally { await SqlAsync($"DROP TRIGGER {trigger} ON community.outbox_events; DROP FUNCTION community.{trigger}();"); }
        Assert.Equal(HttpStatusCode.OK, (await InviteJoinAsync(token)).StatusCode);
    }
}
