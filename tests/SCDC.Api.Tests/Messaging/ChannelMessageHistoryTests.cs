using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using SCDC.Api.Tests.Identity;
using SCDC.Api.Tests.Infrastructure;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;

namespace SCDC.Api.Tests.Messaging;

[Collection("DM database")]
public sealed class ChannelMessageHistoryTests(RedisAccessDatabase database) : IClassFixture<RedisAccessDatabase>, IAsyncLifetime
{
    private readonly SCDCWebApplicationFactory original = new();
    private WebApplicationFactory<ApiProgram> app = null!;
    private HttpClient client = null!;
    private TestActor owner = null!;
    private TestActor member = null!;
    private TestActor outsider = null!;

    private sealed record TestActor(Guid UserId, Guid SessionId, Guid Stamp, DateTimeOffset ExpiresAt, string Token, string Username)
    {
        public AuthenticatedSession Session => new(UserId, SessionId, Stamp, ExpiresAt);
    }

    public async Task InitializeAsync()
    {
        await database.Sql("REVOKE USAGE ON SCHEMA identity, community FROM scdc_messaging;");
        await database.Sql("REVOKE USAGE ON SCHEMA identity, messaging FROM scdc_community;");
        app = original.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(database.Configuration)));
        client = app.CreateClient();
        await SCDCWebApplicationFactory.WaitForAccessReadyAsync(client);
        owner = await RegisterAsync("ch_own");
        member = await RegisterAsync("ch_mem");
        outsider = await RegisterAsync("ch_out");
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
        await original.DisposeAsync();
    }

    private async Task<TestActor> RegisterAsync(string prefix)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..22];
        using var reg = await client.PostAsJsonAsync("/api/v1/auth/register",
            new { username = name, displayName = name, email = $"{name}@example.test", password = "ChannelHist!2026" });
        reg.EnsureSuccessStatusCode();
        var regBody = await reg.Content.ReadFromJsonAsync<JsonElement>();
        using var ver = await client.PostAsJsonAsync("/api/v1/auth/verify-email",
            new { token = regBody.GetProperty("developmentVerificationToken").GetString() });
        ver.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { login = name, password = "ChannelHist!2026" });
        login.EnsureSuccessStatusCode();
        var auth = await login.Content.ReadFromJsonAsync<JsonElement>();
        var token = auth.GetProperty("accessToken").GetString()!;
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        string Claim(string key) => jwt.Claims.Single(c => c.Type == key).Value;
        return new(Guid.Parse(Claim("sub")), Guid.Parse(Claim("sid")), Guid.Parse(Claim("sst")),
            new(jwt.ValidTo, TimeSpan.Zero), token, name);
    }

    private async Task<(Guid ServerId, Guid OwnerMembershipId, Guid ChannelId)> CreateServerAndChannelAsync(TestActor? creator = null)
    {
        var who = creator ?? owner;
        using var sReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/servers")
        {
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "Server " + Guid.NewGuid().ToString("N")[..6], visibility = "public" })
        };
        sReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        using var sRes = await client.SendAsync(sReq);
        Assert.Equal(HttpStatusCode.Created, sRes.StatusCode);
        var sJson = await sRes.Content.ReadFromJsonAsync<JsonElement>();
        var serverId = sJson.GetProperty("id").GetGuid();
        var membershipId = sJson.GetProperty("myMembership").GetProperty("membershipId").GetGuid();

        using var cReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels")
        {
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "general-" + Guid.NewGuid().ToString("N")[..6], kind = "text" })
        };
        cReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        cReq.Headers.Add("X-SCDC-Membership-Id", membershipId.ToString("D"));
        using var cRes = await client.SendAsync(cReq);
        Assert.Equal(HttpStatusCode.Created, cRes.StatusCode);
        var cJson = await cRes.Content.ReadFromJsonAsync<JsonElement>();
        return (serverId, membershipId, cJson.GetProperty("id").GetGuid());
    }

    private async Task<Guid> JoinServerAsync(Guid serverId, TestActor who)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/join");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        using var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("membershipId").GetGuid();
    }

    private async Task<Guid> SeedMessageAsync(Guid channelId, Guid authorId, long seq, string? content,
        int version = 1, bool edited = false, bool deleted = false)
    {
        var id = Guid.CreateVersion7();
        var clientId = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(database.Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO messaging.messages(id, space_id, author_user_id, client_message_id, message_type,
                conversation_sequence, version, content, created_at, edited_at, deleted_at)
            VALUES(@id, @space, @author, @client, 1, @seq, @ver, @content, clock_timestamp(),
                CASE WHEN @edited THEN clock_timestamp() ELSE NULL END,
                CASE WHEN @deleted THEN clock_timestamp() ELSE NULL END);
            UPDATE messaging.spaces
            SET last_message_sequence = GREATEST(last_message_sequence, @seq),
                last_message_id = @id,
                last_activity_at = clock_timestamp()
            WHERE id = @space;
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("space", channelId);
        cmd.Parameters.AddWithValue("author", authorId);
        cmd.Parameters.AddWithValue("client", clientId);
        cmd.Parameters.AddWithValue("seq", seq);
        cmd.Parameters.AddWithValue("ver", version);
        cmd.Parameters.AddWithValue("content", deleted ? DBNull.Value : (object)content!);
        cmd.Parameters.AddWithValue("edited", edited);
        cmd.Parameters.AddWithValue("deleted", deleted);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private async Task<JsonElement> GetPageAsync(Guid serverId, Guid channelId, string query = "",
        TestActor? actor = null, int expected = 200, bool anonymous = false, HttpClient? customClient = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/messages{query}");
        if (!anonymous) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (actor ?? owner).Token);
        using var res = await (customClient ?? client).SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == expected, $"Expected {expected}, got {(int)res.StatusCode}: {raw}");
        return string.IsNullOrWhiteSpace(raw) ? default : JsonDocument.Parse(raw).RootElement.Clone();
    }

    private static string Before(string cursor, int limit = 50) => $"?limit={limit}&before={Uri.EscapeDataString(cursor)}";
    private static string After(string cursor, int limit = 50) => $"?limit={limit}&after={Uri.EscapeDataString(cursor)}";
    private static string[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetString()!).ToArray();

    [Fact]
    public async Task H121_channel_history_paginates_50_50_21_ascending_projects_exact_schema_and_mutates_nothing()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);
        var written = new List<string>();
        for (var i = 1; i <= 121; i++)
            written.Add((await SeedMessageAsync(channelId, i % 2 == 0 ? owner.UserId : member.UserId, i, $"CH-{i:000}")).ToString("D"));

        var msgCountBefore = (long)(await database.Sql("SELECT count(*) FROM messaging.messages WHERE space_id=@id", channelId))!;
        var outboxBefore = (long)(await database.Sql("SELECT count(*) FROM messaging.outbox_events WHERE space_id=@id", channelId))!;

        var first = await GetPageAsync(serverId, channelId, actor: member);
        var second = await GetPageAsync(serverId, channelId, Before(first.GetProperty("nextCursor").GetString()!), member);
        var third = await GetPageAsync(serverId, channelId, Before(second.GetProperty("nextCursor").GetString()!), member);

        Assert.Equal(written.Skip(71), Ids(first));
        Assert.Equal(written.Skip(21).Take(50), Ids(second));
        Assert.Equal(written.Take(21), Ids(third));
        foreach (var page in new[] { first, second, third })
            Assert.Equal("121", page.GetProperty("throughSequence").GetString());

        Assert.True(first.GetProperty("hasMore").GetBoolean());
        Assert.True(second.GetProperty("hasMore").GetBoolean());
        Assert.False(third.GetProperty("hasMore").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, first.GetProperty("resumeCursor").ValueKind);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("resumeCursor").ValueKind);
        Assert.Equal(JsonValueKind.Null, third.GetProperty("nextCursor").ValueKind);
        Assert.Equal(JsonValueKind.Null, third.GetProperty("resumeCursor").ValueKind);

        // Verify strict OpenAPI ChannelMessage & ChannelMessagePage property sets (additionalProperties: false).
        Assert.Equal(new[] { "hasMore", "items", "nextCursor", "resumeCursor", "throughSequence" },
            first.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        var sample = first.GetProperty("items")[0];
        Assert.Equal(new[] { "author", "channelId", "clientMessageId", "content", "createdAt", "deletedAt", "editedAt", "id", "sequence", "version" },
            sample.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(channelId, sample.GetProperty("channelId").GetGuid());

        Assert.Equal(msgCountBefore, (long)(await database.Sql("SELECT count(*) FROM messaging.messages WHERE space_id=@id", channelId))!);
        Assert.Equal(outboxBefore, (long)(await database.Sql("SELECT count(*) FROM messaging.outbox_events WHERE space_id=@id", channelId))!);
    }

    [Fact]
    public async Task Catchup_seals_frontier_cursor_survives_host_restart_and_cross_kind_cursors_are_rejected()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        var empty = await GetPageAsync(serverId, channelId);
        Assert.Empty(Ids(empty));
        Assert.Equal("0", empty.GetProperty("throughSequence").GetString());
        var initialResume = empty.GetProperty("resumeCursor").GetString()!;

        for (var i = 1; i <= 5; i++) await SeedMessageAsync(channelId, owner.UserId, i, $"catch-{i}");
        var p1 = await GetPageAsync(serverId, channelId, "?limit=2&after=0");
        Assert.Equal("5", p1.GetProperty("throughSequence").GetString());
        Assert.Equal(JsonValueKind.Null, p1.GetProperty("resumeCursor").ValueKind);

        // Message 6 arrives mid-catchup; must stay outside sealed frontier 5.
        await SeedMessageAsync(channelId, owner.UserId, 6, "outside-frontier");
        var p2 = await GetPageAsync(serverId, channelId, After(p1.GetProperty("nextCursor").GetString()!, 2) + "&through=5");
        var p3 = await GetPageAsync(serverId, channelId, After(p2.GetProperty("nextCursor").GetString()!, 2));
        Assert.Equal("5", p3.GetProperty("throughSequence").GetString());
        Assert.Single(Ids(p3));
        var sealedResume = p3.GetProperty("resumeCursor").GetString()!;

        // Cursor survives a newly started host sharing the cursor key ring.
        using var restarted = original.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(database.Configuration)));
        using var restartedClient = restarted.CreateClient();
        await SCDCWebApplicationFactory.WaitForAccessReadyAsync(restartedClient);
        var p4 = await GetPageAsync(serverId, channelId, After(sealedResume, 2), customClient: restartedClient);
        Assert.Single(Ids(p4));
        Assert.Equal("6", p4.GetProperty("throughSequence").GetString());
        Assert.Equal(6, Ids(await GetPageAsync(serverId, channelId, After(initialResume))).Length);

        // DM cursor cannot be replayed against channel history and vice versa.
        using var dmOpen = new HttpRequestMessage(HttpMethod.Post, "/api/v1/direct-conversations")
        {
            Content = JsonContent.Create(new { peerUserId = member.UserId })
        };
        dmOpen.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var dmOpenRes = await client.SendAsync(dmOpen);
        dmOpenRes.EnsureSuccessStatusCode();
        var dmSpace = (await dmOpenRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var dmHistReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/direct-conversations/{dmSpace}/messages");
        dmHistReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var dmHistRes = await client.SendAsync(dmHistReq);
        var dmCursor = (await dmHistRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("resumeCursor").GetString()!;

        var cross1 = await GetPageAsync(serverId, channelId, After(dmCursor), expected: 400);
        Assert.Equal("CURSOR_INVALID", cross1.GetProperty("errorCode").GetString());

        using var cross2Req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/direct-conversations/{dmSpace}/messages?after={Uri.EscapeDataString(initialResume)}");
        cross2Req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var cross2Res = await client.SendAsync(cross2Req);
        Assert.Equal(HttpStatusCode.BadRequest, cross2Res.StatusCode);
        Assert.Equal("CURSOR_INVALID", (await cross2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task Hidden_channels_ACL_overrides_outsiders_and_management_without_view_all_return_404()
    {
        var (serverId, ownerMembership, channelId) = await CreateServerAndChannelAsync();
        await SeedMessageAsync(channelId, owner.UserId, 1, "secret-room-msg");
        var ownerCursor = (await GetPageAsync(serverId, channelId, "?limit=1")).GetProperty("resumeCursor").GetString()!;

        // Outsider cannot read or probe cursor validity.
        var outErr = await GetPageAsync(serverId, channelId, After(ownerCursor, 1), outsider, expected: 404);
        Assert.Equal("RESOURCE_NOT_FOUND", outErr.GetProperty("errorCode").GetString());
        Assert.False(outErr.TryGetProperty("items", out _));

        // Join member and grant manage_channels + manage_channel_access, then set defaultView = deny.
        var memberMembership = await JoinServerAsync(serverId, member);
        using var roleCreate = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/roles")
        {
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "Managers", permissions = new[] { "manage_channels", "manage_channel_access" } })
        };
        roleCreate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        roleCreate.Headers.Add("X-SCDC-Membership-Id", ownerMembership.ToString("D"));
        var managerRoleId = (await (await client.SendAsync(roleCreate)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using var roleAssign = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/members/{member.UserId}/roles")
        {
            Content = JsonContent.Create(new { membershipId = memberMembership, expectedVersion = "1", roleIds = new[] { managerRoleId } })
        };
        roleAssign.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        roleAssign.Headers.Add("X-SCDC-Membership-Id", ownerMembership.ToString("D"));
        (await client.SendAsync(roleAssign)).EnsureSuccessStatusCode();

        async Task SetAclAsync(string version, string defaultView, object[] roles, object[] members)
        {
            using var acl = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
            {
                Content = JsonContent.Create(new { expectedAccessVersion = version, defaultView, roleOverrides = roles, memberOverrides = members })
            };
            acl.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            acl.Headers.Add("X-SCDC-Membership-Id", ownerMembership.ToString("D"));
            var res = await client.SendAsync(acl);
            Assert.Contains((int)res.StatusCode, new[] { 200, 202 });
            await WaitNoPendingCommunityChangesAsync(serverId);
        }

        // Hidden channel denies even managers without view permission (returns 404, not 403); owner still sees 200.
        await SetAclAsync("1", "deny", [], []);
        Assert.Equal("RESOURCE_NOT_FOUND", (await GetPageAsync(serverId, channelId, actor: member, expected: 404)).GetProperty("errorCode").GetString());
        Assert.Single(Ids(await GetPageAsync(serverId, channelId, actor: owner)));

        // Role allow -> 200.
        await SetAclAsync("2", "deny", [new { roleId = managerRoleId, effect = "allow" }], []);
        Assert.Single(Ids(await GetPageAsync(serverId, channelId, actor: member)));

        // Personal deny overrides role allow -> 404.
        await SetAclAsync("3", "deny", [new { roleId = managerRoleId, effect = "allow" }],
            [new { userId = member.UserId, membershipId = memberMembership, effect = "deny" }]);
        await GetPageAsync(serverId, channelId, actor: member, expected: 404);

        // Personal allow overrides role deny -> 200.
        await SetAclAsync("4", "deny", [new { roleId = managerRoleId, effect = "deny" }],
            [new { userId = member.UserId, membershipId = memberMembership, effect = "allow" }]);
        Assert.Single(Ids(await GetPageAsync(serverId, channelId, actor: member)));
    }

    [Fact]
    public async Task Cross_server_DM_or_group_space_unconfirmed_deleted_voice_and_legacy_system_rows_are_handled_strictly()
    {
        var (serverA, _, channelA) = await CreateServerAndChannelAsync();
        var (serverB, _, _) = await CreateServerAndChannelAsync();
        await SeedMessageAsync(channelA, owner.UserId, 1, "in-A");

        // Channel A requested under Server B (even though owner owns both!) or nonexistent server -> 404.
        await GetPageAsync(serverB, channelA, expected: 404);
        await GetPageAsync(Guid.NewGuid(), channelA, expected: 404);
        await GetPageAsync(serverA, Guid.NewGuid(), expected: 404);

        // DM space (space_type = 1) or Group space (space_type = 2) passed as channelId -> 404.
        using var dmOpen = new HttpRequestMessage(HttpMethod.Post, "/api/v1/direct-conversations")
        { Content = JsonContent.Create(new { peerUserId = member.UserId }) };
        dmOpen.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        var dmSpace = (await (await client.SendAsync(dmOpen)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await GetPageAsync(serverA, dmSpace, expected: 404);

        using var grpCreate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/group-conversations")
        { Content = JsonContent.Create(new { id = Guid.NewGuid(), name = "Grp", memberIds = new[] { member.UserId, outsider.UserId } }) };
        grpCreate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var grpRes = await client.SendAsync(grpCreate);
        grpRes.EnsureSuccessStatusCode();
        var grpSpace = (await grpRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await GetPageAsync(serverA, grpSpace, expected: 404);

        // Voice channel (kind = 2) -> 404.
        var voiceId = Guid.CreateVersion7();
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO community.channels(space_id, server_id, name, name_key, kind, default_view, created_at, updated_at)
                VALUES(@c, @s, 'voice-room', 'voice-room', 2, 1, clock_timestamp(), clock_timestamp());
                """, conn);
            cmd.Parameters.AddWithValue("c", voiceId);
            cmd.Parameters.AddWithValue("s", serverA);
            await cmd.ExecuteNonQueryAsync();
        }
        await GetPageAsync(serverA, voiceId, expected: 404);

        // Seeded/pre-provisioned text channel (no row in channel_provisions, provision_operation_id IS NULL) works when ready,
        // returns 404 if provision_state = 0 or deleted, and fails closed (503) if an incompatible system message row exists.
        var seededChannel = Guid.CreateVersion7();
        var opId = Guid.CreateVersion7();
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO community.channels(space_id, server_id, name, name_key, kind, default_view, created_at, updated_at)
                VALUES(@c, @s, 'seeded', 'seeded', 1, 1, clock_timestamp(), clock_timestamp());
                INSERT INTO messaging.spaces(id, space_type, status, created_by_user_id, created_at, updated_at, provision_operation_id, provision_state)
                VALUES(@c, 3, 1, @u, clock_timestamp(), clock_timestamp(), @op, 0);
                """, conn);
            cmd.Parameters.AddWithValue("c", seededChannel);
            cmd.Parameters.AddWithValue("s", serverA);
            cmd.Parameters.AddWithValue("u", owner.UserId);
            cmd.Parameters.AddWithValue("op", opId);
            await cmd.ExecuteNonQueryAsync();
        }
        // Unconfirmed space (provision_state = 0) -> 404.
        await GetPageAsync(serverA, seededChannel, expected: 404);

        // Promote to pre-provisioned ready space (provision_operation_id = NULL, provision_state = 1).
        await database.Sql("UPDATE messaging.spaces SET provision_operation_id=NULL, provision_state=1 WHERE id=@id", seededChannel);
        await SeedMessageAsync(seededChannel, owner.UserId, 1, "seeded-ok");
        Assert.Single(Ids(await GetPageAsync(serverA, seededChannel)));

        // Insert legacy system row (message_type = 2, author_user_id = NULL, client_message_id = NULL) -> fails closed 503.
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var sys = new NpgsqlCommand("""
                INSERT INTO messaging.messages(id, space_id, author_user_id, client_message_id, message_type, conversation_sequence, version, content)
                VALUES(@id, @space, NULL, NULL, 2, 2, 1, 'system event');
                UPDATE messaging.spaces SET last_message_sequence = 2 WHERE id = @space;
                """, conn);
            sys.Parameters.AddWithValue("id", Guid.CreateVersion7());
            sys.Parameters.AddWithValue("space", seededChannel);
            await sys.ExecuteNonQueryAsync();
        }
        Assert.Equal("AUTHORITY_UNAVAILABLE", (await GetPageAsync(serverA, seededChannel, expected: 503)).GetProperty("errorCode").GetString());

        // Deleted channel -> 404.
        await database.Sql("UPDATE messaging.spaces SET status=3, deleted_at=clock_timestamp() WHERE id=@id", channelA);
        await GetPageAsync(serverA, channelA, expected: 404);
    }

    [Fact]
    public async Task Session_revocation_stamp_inactive_user_unverified_email_query_token_and_Redis_outage_are_enforced()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await SeedMessageAsync(channelId, owner.UserId, 1, "auth-check");

        // Anonymous & query-string token on REST -> 401.
        await GetPageAsync(serverId, channelId, anonymous: true, expected: 401);
        using (var qRes = await client.GetAsync($"/api/v1/servers/{serverId}/channels/{channelId}/messages?access_token={Uri.EscapeDataString(owner.Token)}"))
            Assert.Equal(HttpStatusCode.Unauthorized, qRes.StatusCode);

        // Unverified email -> 403 ACCOUNT_ACCESS_DENIED (AC-COM-22, TC-COM-12).
        var tempUser = await RegisterAsync("ch_unv");
        await JoinServerAsync(serverId, tempUser);
        await database.Sql("UPDATE identity.user_emails SET verified_at=NULL WHERE user_id=@id", tempUser.UserId);
        var unverified = await GetPageAsync(serverId, channelId, actor: tempUser, expected: 403);
        Assert.Equal("ACCOUNT_ACCESS_DENIED", unverified.GetProperty("errorCode").GetString());
        await database.Sql("UPDATE identity.user_emails SET verified_at=clock_timestamp() WHERE user_id=@id", tempUser.UserId);
        Assert.Single(Ids(await GetPageAsync(serverId, channelId, actor: tempUser)));

        // Security stamp mismatch -> 401.
        var stampUser = await RegisterAsync("ch_stp");
        await JoinServerAsync(serverId, stampUser);
        await database.Sql("UPDATE identity.user_security_states SET security_stamp=gen_random_uuid() WHERE user_id=@id", stampUser.UserId);
        await GetPageAsync(serverId, channelId, actor: stampUser, expected: 401);

        // Disabled/locked account -> 401.
        var lockedUser = await RegisterAsync("ch_lck");
        await JoinServerAsync(serverId, lockedUser);
        await database.Sql("UPDATE identity.users SET status=3 WHERE id=@id", lockedUser.UserId);
        await GetPageAsync(serverId, channelId, actor: lockedUser, expected: 401);

        // Revoked session -> 401.
        var revUser = await RegisterAsync("ch_rev");
        await JoinServerAsync(serverId, revUser);
        await database.Sql("UPDATE identity.auth_sessions SET revoked_at=clock_timestamp() WHERE id=@id", revUser.SessionId);
        await GetPageAsync(serverId, channelId, actor: revUser, expected: 401);

        // Redis outage -> 503 ACCESS_CHECK_UNAVAILABLE without body leakage.
        using var noRedis = app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Authentication:Sessions:Endpoint"] = "127.0.0.1:1" })));
        using var noRedisClient = noRedis.CreateClient();
        var outage = await GetPageAsync(serverId, channelId, expected: 503, customClient: noRedisClient);
        Assert.Equal("ACCESS_CHECK_UNAVAILABLE", outage.GetProperty("errorCode").GetString());
        Assert.False(outage.TryGetProperty("items", out _));
    }

    [Fact]
    public async Task Stale_membership_epoch_on_rejoin_stale_Messaging_fences_pending_scopes_and_bigint_tombstones_work()
    {
        var (serverId, ownerMembership, channelId) = await CreateServerAndChannelAsync();
        var rejoiner = await RegisterAsync("ch_epc");
        var m1 = await JoinServerAsync(serverId, rejoiner);
        await SeedMessageAsync(channelId, rejoiner.UserId, 9007199254740992L, "edited-body", version: 4, edited: true);
        await SeedMessageAsync(channelId, owner.UserId, 9007199254740993L, null, version: 2, deleted: true);

        // Grant personal allow to M1 on a deny-by-default channel, read page & capture M1 cursor.
        using (var acl = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
        {
            Content = JsonContent.Create(new
            {
                expectedAccessVersion = "1",
                defaultView = "deny",
                roleOverrides = Array.Empty<object>(),
                memberOverrides = new[] { new { userId = rejoiner.UserId, membershipId = m1, effect = "allow" } }
            })
        })
        {
            acl.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            acl.Headers.Add("X-SCDC-Membership-Id", ownerMembership.ToString("D"));
            var res = await client.SendAsync(acl);
            Assert.Contains((int)res.StatusCode, new[] { 200, 202 });
            await WaitNoPendingCommunityChangesAsync(serverId);
        }

        var m1Page = await GetPageAsync(serverId, channelId, actor: rejoiner);
        var m1Cursor = m1Page.GetProperty("resumeCursor").GetString()!;
        Assert.Equal("9007199254740993", m1Page.GetProperty("throughSequence").GetString());
        Assert.Equal("edited-body", m1Page.GetProperty("items")[0].GetProperty("content").GetString());
        Assert.Equal("4", m1Page.GetProperty("items")[0].GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Null, m1Page.GetProperty("items")[1].GetProperty("content").ValueKind);

        // Rejoiner leaves (status = 2) and rejoins -> gets new membership epoch M2!
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var leave = new NpgsqlCommand("UPDATE community.server_members SET status=2, left_at=clock_timestamp() WHERE server_id=@s AND user_id=@u", conn);
            leave.Parameters.AddWithValue("s", serverId);
            leave.Parameters.AddWithValue("u", rejoiner.UserId);
            await leave.ExecuteNonQueryAsync();
        }
        // While left, reading with M1 cursor returns 404.
        await GetPageAsync(serverId, channelId, After(m1Cursor), rejoiner, expected: 404);

        var m2 = await JoinServerAsync(serverId, rejoiner);
        Assert.NotEqual(m1, m2);
        // Old M1 personal allow does NOT grant view to M2 -> 404!
        await GetPageAsync(serverId, channelId, actor: rejoiner, expected: 404);

        // Open channel defaultView to allow so M2 can view (note: rejoin bumped access_version when cleaning up M1's override),
        // then verify old M1 cursor is STILL rejected with 409 ACCESS_CHANGED!
        string currentAccessVersion;
        using (var getAcl = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/access"))
        {
            getAcl.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            getAcl.Headers.Add("X-SCDC-Membership-Id", ownerMembership.ToString("D"));
            using var getAclRes = await client.SendAsync(getAcl);
            getAclRes.EnsureSuccessStatusCode();
            currentAccessVersion = (await getAclRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessVersion").GetString()!;
        }
        using (var aclOpen = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
        {
            Content = JsonContent.Create(new { expectedAccessVersion = currentAccessVersion, defaultView = "allow", roleOverrides = Array.Empty<object>(), memberOverrides = Array.Empty<object>() })
        })
        {
            aclOpen.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            aclOpen.Headers.Add("X-SCDC-Membership-Id", ownerMembership.ToString("D"));
            var res = await client.SendAsync(aclOpen);
            Assert.Contains((int)res.StatusCode, new[] { 200, 202 });
            await WaitNoPendingCommunityChangesAsync(serverId);
        }
        var staleCursor = await GetPageAsync(serverId, channelId, After(m1Cursor), rejoiner, expected: 409);
        Assert.Equal("ACCESS_CHANGED", staleCursor.GetProperty("errorCode").GetString());
        // Fresh request without old M1 cursor succeeds under M2!
        Assert.Equal(2, Ids(await GetPageAsync(serverId, channelId, actor: rejoiner)).Length);

        // Advance Messaging local Community fence (kind 4 channel access) ahead of Community authority epoch -> 409 ACCESS_CHANGED!
        var fenceOwner = app.Services.GetServices<ICommunityFenceOwner>().Single(o => o.Owner == AccessOwner.Messaging);
        await fenceOwner.ApplyAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1,
            [new(4, rejoiner.UserId, serverId, channelId, m2, "", 99)]), default);
        var fenced = await GetPageAsync(serverId, channelId, actor: rejoiner, expected: 409);
        Assert.Equal("ACCESS_CHANGED", fenced.GetProperty("errorCode").GetString());

        // Pending Community scope blocks new permits with 503 ACCESS_PENDING.
        var pendingOp = Guid.NewGuid();
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var pend = new NpgsqlCommand("UPDATE community.access_scopes SET pending_operation_id=@op, version=version+1 WHERE server_id=@s AND channel_id=@c AND scope_kind=6", conn);
            pend.Parameters.AddWithValue("op", pendingOp);
            pend.Parameters.AddWithValue("s", serverId);
            pend.Parameters.AddWithValue("c", channelId);
            await pend.ExecuteNonQueryAsync();
        }
        try
        {
            var pendRes = await GetPageAsync(serverId, channelId, actor: owner, expected: 503);
            Assert.Equal("ACCESS_PENDING", pendRes.GetProperty("errorCode").GetString());
        }
        finally
        {
            await using var conn = new NpgsqlConnection(database.Admin);
            await conn.OpenAsync();
            await using var clr = new NpgsqlCommand("UPDATE community.access_scopes SET pending_operation_id=NULL, version=version+1 WHERE server_id=@s AND channel_id=@c AND scope_kind=6", conn);
            clr.Parameters.AddWithValue("s", serverId);
            clr.Parameters.AddWithValue("c", channelId);
            await clr.ExecuteNonQueryAsync();
        }

        // Disabled author still renders historical messages with availability = "unavailable".
        await database.Sql("UPDATE identity.users SET status=3 WHERE id=@id", rejoiner.UserId);
        var finalPage = await GetPageAsync(serverId, channelId, actor: owner);
        Assert.Equal("unavailable", finalPage.GetProperty("items")[0].GetProperty("author").GetProperty("availability").GetString());
    }

    [Theory]
    [InlineData("missing_membership")]
    [InlineData("missing_channel")]
    [InlineData("missing_lifecycle")]
    [InlineData("duplicate_scope")]
    [InlineData("wrong_server")]
    [InlineData("wrong_channel")]
    [InlineData("wrong_owner")]
    [InlineData("future_issued")]
    [InlineData("short_expiry")]
    public async Task Tampered_community_channel_permit_is_rejected_before_reading_Messaging_data(string mode)
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await SeedMessageAsync(channelId, owner.UserId, 1, "protected");

        using var scope = app.Services.CreateScope();
        var realIssuer = scope.ServiceProvider.GetRequiredKeyedService<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
        var sample = await realIssuer.AcquireAsync(new(owner.Session, IdentityPurpose.ChannelRead, serverId, channelId, Guid.NewGuid()), default);

        using var tamperedHost = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAllKeyed<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
            s.AddKeyedScoped<IChannelAccessPermitIssuer>(AccessOwner.Messaging, (_, _) => new TamperedCommunityIssuer(sample, mode));
        }));
        using var tamperedClient = tamperedHost.CreateClient();
        var res = await GetPageAsync(serverId, channelId, expected: 409, customClient: tamperedClient);
        Assert.Equal("ACCESS_CHANGED", res.GetProperty("errorCode").GetString());
    }

    private sealed class TamperedCommunityIssuer(ChannelAccessPermit template, string mode) : IChannelAccessPermitIssuer
    {
        public Task<ChannelAccessPermit> AcquireAsync(ChannelAccessRequest request, CancellationToken cancellationToken)
        {
            var valid = template with { Request = request, IssuedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(5) };
            var corrupted = mode switch
            {
                "missing_membership" => valid with { Scopes = valid.Scopes.Where(s => s.Kind != 3).ToArray() },
                "missing_channel" => valid with { Scopes = valid.Scopes.Where(s => s.Kind != 4).ToArray() },
                "missing_lifecycle" => valid with { Scopes = valid.Scopes.Where(s => s.Kind != 6).ToArray() },
                "duplicate_scope" => valid with { Scopes = [valid.Scopes[0], valid.Scopes[0], valid.Scopes[1]] },
                "wrong_server" => valid with { Scopes = valid.Scopes.Select(s => s with { ServerId = Guid.NewGuid() }).ToArray() },
                "wrong_channel" => valid with { Scopes = valid.Scopes.Select(s => s.Kind == 4 ? s with { ChannelId = Guid.NewGuid() } : s).ToArray() },
                "wrong_owner" => valid with { Owner = AccessOwner.Community },
                "future_issued" => valid with { IssuedAt = DateTimeOffset.UtcNow.AddMilliseconds(500) },
                _ => valid with { ExpiresAt = DateTimeOffset.UtcNow.AddMilliseconds(1000) }
            };
            return Task.FromResult(corrupted);
        }
    }

    [Fact]
    public async Task Clock_skew_tolerance_allows_100ms_drift_while_PostgreSQL_clock_expiry_guard_blocks_expired_commit()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await SeedMessageAsync(channelId, owner.UserId, 1, "clock-guarded");

        using var scope = app.Services.CreateScope();
        var realCommunity = scope.ServiceProvider.GetRequiredKeyedService<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
        var realIdentity = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Messaging);
        var sampleCommunity = await realCommunity.AcquireAsync(new(owner.Session, IdentityPurpose.ChannelRead, serverId, channelId, Guid.NewGuid()), default);
        var sampleIdentity = await realIdentity.AcquireAsync(new(owner.Session, IdentityPurpose.ChannelRead, channelId, Guid.NewGuid()), default);

        // 1) +100ms clock skew on Community permit IssuedAt is tolerated (<= +200ms threshold) -> 200 OK.
        using (var skewHost = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAllKeyed<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
            s.AddKeyedScoped<IChannelAccessPermitIssuer>(AccessOwner.Messaging, (_, _) => new SkewedCommunityIssuer(sampleCommunity, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(4)));
        })))
        {
            using var skewClient = skewHost.CreateClient();
            Assert.Single(Ids(await GetPageAsync(serverId, channelId, customClient: skewClient)));
        }

        // 2) Host clock lags 2 seconds behind PostgreSQL clock_timestamp():
        //    Identity permit has 4.5s TTL (still +2.5s ahead of real DB clock -> Identity passes),
        //    Community permit has 1.8s TTL (>= 1.5s on host clock -> host checks pass, but -200ms behind real DB clock),
        //    so PostgreSQL's `clock_timestamp() < @expires - 250ms` rejects commit with 409 ACCESS_CHANGED!
        var laggingClock = new OffsetClock(TimeSpan.FromSeconds(-2));
        using (var dbClockHost = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(laggingClock);
            s.RemoveAllKeyed<IIdentityPermitIssuer>(AccessOwner.Messaging);
            s.AddKeyedScoped<IIdentityPermitIssuer>(AccessOwner.Messaging, (_, _) => new LaggingIdentityIssuer(sampleIdentity, laggingClock));
            s.RemoveAllKeyed<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
            s.AddKeyedScoped<IChannelAccessPermitIssuer>(AccessOwner.Messaging, (_, _) => new SkewedCommunityIssuer(sampleCommunity, TimeSpan.Zero, TimeSpan.FromMilliseconds(1800), laggingClock));
        })))
        {
            using var dbClockClient = dbClockHost.CreateClient();
            var rejected = await GetPageAsync(serverId, channelId, expected: 409, customClient: dbClockClient);
            Assert.Equal("ACCESS_CHANGED", rejected.GetProperty("errorCode").GetString());
        }
    }

    private sealed class OffsetClock(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.Add(offset);
    }

    private sealed class LaggingIdentityIssuer(IdentityPermit template, TimeProvider clock) : IIdentityPermitIssuer
    {
        public Task<IdentityPermit> AcquireAsync(PermitRequest request, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            return Task.FromResult(template with { Request = request, IssuedAt = now, ExpiresAt = now.AddMilliseconds(4500) });
        }
    }

    private sealed class SkewedCommunityIssuer(ChannelAccessPermit template, TimeSpan issuedOffset, TimeSpan ttl, TimeProvider? clock = null) : IChannelAccessPermitIssuer
    {
        public Task<ChannelAccessPermit> AcquireAsync(ChannelAccessRequest request, CancellationToken cancellationToken)
        {
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            return Task.FromResult(template with { Request = request, IssuedAt = now.Add(issuedOffset), ExpiresAt = now.Add(ttl) });
        }
    }

    [Fact]
    public async Task Held_writer_lock_blocks_reader_until_commit_and_exceeding_500ms_lock_timeout_fails_closed_with_503()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await SeedMessageAsync(channelId, owner.UserId, 1, "initial");

        // 1) Hold FOR UPDATE on messaging.spaces for > 500ms -> MessagingSession lock_timeout ('500ms') triggers 503 AUTHORITY_UNAVAILABLE without partial body.
        await using (var blocker = new NpgsqlConnection(database.Admin))
        {
            await blocker.OpenAsync();
            await using var tx = await blocker.BeginTransactionAsync();
            await using (var lockCmd = new NpgsqlCommand("SELECT id FROM messaging.spaces WHERE id = @id FOR UPDATE", blocker, tx))
            {
                lockCmd.Parameters.AddWithValue("id", channelId);
                await lockCmd.ExecuteNonQueryAsync();
            }

            var timedOut = await GetPageAsync(serverId, channelId, expected: 503);
            Assert.Equal("AUTHORITY_UNAVAILABLE", timedOut.GetProperty("errorCode").GetString());
            Assert.False(timedOut.TryGetProperty("items", out _));
            await tx.RollbackAsync();
        }

        // 2) Short writer transaction (< 500ms) inserting sequence 2 commits while reader waits on FOR SHARE, and reader sees sequence 2!
        await using (var writer = new NpgsqlConnection(database.Admin))
        {
            await writer.OpenAsync();
            await using var tx = await writer.BeginTransactionAsync();
            await using (var lockCmd = new NpgsqlCommand("SELECT id FROM messaging.spaces WHERE id = @id FOR UPDATE", writer, tx))
            {
                lockCmd.Parameters.AddWithValue("id", channelId);
                await lockCmd.ExecuteNonQueryAsync();
            }

            var readerTask = GetPageAsync(serverId, channelId);
            await Task.Delay(120);
            Assert.False(readerTask.IsCompleted);

            await using (var insert = new NpgsqlCommand("""
                INSERT INTO messaging.messages(id, space_id, author_user_id, client_message_id, message_type, conversation_sequence, version, content)
                VALUES(@id, @space, @author, @client, 1, 2, 1, 'after-lock-release');
                UPDATE messaging.spaces SET last_message_id = @id, last_message_sequence = 2, last_activity_at = clock_timestamp() WHERE id = @space;
                """, writer, tx))
            {
                insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
                insert.Parameters.AddWithValue("space", channelId);
                insert.Parameters.AddWithValue("author", owner.UserId);
                insert.Parameters.AddWithValue("client", Guid.NewGuid());
                await insert.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();

            var page = await readerTask;
            Assert.Equal("2", page.GetProperty("throughSequence").GetString());
            Assert.Equal(2, Ids(page).Length);
        }
    }

    private async Task WaitNoPendingCommunityChangesAsync(Guid serverId)
    {
        for (var i = 0; i < 60; i++)
        {
            await using var conn = new NpgsqlConnection(database.Admin);
            await conn.OpenAsync();
            var ops = new List<Guid>();
            await using (var cmd = new NpgsqlCommand("SELECT operation_id FROM community.access_changes WHERE server_id=@id AND phase=0", conn))
            {
                cmd.Parameters.AddWithValue("id", serverId);
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync()) ops.Add(reader.GetGuid(0));
            }
            if (ops.Count == 0) return;
            await using var s = app.Services.CreateAsyncScope();
            var coordinator = s.ServiceProvider.GetRequiredService<SCDC.Modules.Community.Infrastructure.Access.CommunityPolicyCoordinator>();
            foreach (var op in ops) await coordinator.ProcessAsync(op, default);
            await Task.Delay(25);
        }
        Assert.Fail("Community policy change did not finish fencing.");
    }
}
