using System.Collections.Concurrent;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using SCDC.Api.Tests.Identity;
using SCDC.Api.Tests.Infrastructure;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Api.Realtime;
using SCDC.Messaging.Application;

namespace SCDC.Api.Tests.Messaging;

[Collection("DM database")]
public sealed class ChannelRealtimeHubTests(RedisAccessDatabase database) : IClassFixture<RedisAccessDatabase>, IAsyncLifetime
{
    private readonly SCDCWebApplicationFactory original = new();
    private WebApplicationFactory<ApiProgram> app = null!;
    private HttpClient client = null!;
    private TestActor owner = null!;
    private TestActor member = null!;
    private TestActor outsider = null!;

    private OutboxDispatcher Dispatcher => app.Services.GetRequiredService<OutboxDispatcher>();

    private sealed record TestActor(Guid UserId, Guid SessionId, Guid Stamp, DateTimeOffset ExpiresAt, string Token, string RefreshToken, string Username)
    {
        public AuthenticatedSession Session => new(UserId, SessionId, Stamp, ExpiresAt);
    }

    public async Task InitializeAsync()
    {
        await database.Sql("REVOKE USAGE ON SCHEMA identity, community FROM scdc_messaging;");
        await database.Sql("REVOKE USAGE ON SCHEMA identity, messaging FROM scdc_community;");
        app = original.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>(database.Configuration)
            {
                ["Modules:Messaging:Dispatcher:Enabled"] = "false"
            })));
        client = app.CreateClient();
        await SCDCWebApplicationFactory.WaitForAccessReadyAsync(client);
        owner = await RegisterAsync("cr_own");
        member = await RegisterAsync("cr_mem");
        outsider = await RegisterAsync("cr_out");
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
        await original.DisposeAsync();
    }

    private async Task<TestActor> RegisterAsync(string prefix, bool verifyEmail = true)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..22];
        using var reg = await client.PostAsJsonAsync("/api/v1/auth/register",
            new { username = name, displayName = name, email = $"{name}@example.test", password = "ChannelHub!2026" });
        reg.EnsureSuccessStatusCode();
        var regBody = await reg.Content.ReadFromJsonAsync<JsonElement>();
        if (verifyEmail)
        {
            using var ver = await client.PostAsJsonAsync("/api/v1/auth/verify-email",
                new { token = regBody.GetProperty("developmentVerificationToken").GetString() });
            ver.EnsureSuccessStatusCode();
        }
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { login = name, password = "ChannelHub!2026" });
        login.EnsureSuccessStatusCode();
        var auth = await login.Content.ReadFromJsonAsync<JsonElement>();
        var token = auth.GetProperty("accessToken").GetString()!;
        var refresh = auth.GetProperty("refreshToken").GetString()!;
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        string Claim(string key) => jwt.Claims.Single(c => c.Type == key).Value;
        return new(Guid.Parse(Claim("sub")), Guid.Parse(Claim("sid")), Guid.Parse(Claim("sst")),
            new(jwt.ValidTo, TimeSpan.Zero), token, refresh, name);
    }

    private async Task<(Guid ServerId, Guid OwnerMembershipId, Guid ChannelId)> CreateServerAndChannelAsync(string kind = "text")
    {
        using var sReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/servers")
        {
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "HubSrv " + Guid.NewGuid().ToString("N")[..6], visibility = "public" })
        };
        sReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var sRes = await client.SendAsync(sReq);
        Assert.Equal(HttpStatusCode.Created, sRes.StatusCode);
        var sJson = await sRes.Content.ReadFromJsonAsync<JsonElement>();
        var serverId = sJson.GetProperty("id").GetGuid();
        var membershipId = sJson.GetProperty("myMembership").GetProperty("membershipId").GetGuid();

        var channelId = await CreateChannelAsync(serverId, membershipId, kind);
        return (serverId, membershipId, channelId);
    }

    private async Task<Guid> CreateChannelAsync(Guid serverId, Guid ownerMembershipId, string kind = "text")
    {
        using var cReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels")
        {
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "ch-" + Guid.NewGuid().ToString("N")[..6], kind })
        };
        cReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        cReq.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
        using var cRes = await client.SendAsync(cReq);
        Assert.Equal(HttpStatusCode.Created, cRes.StatusCode);
        var cJson = await cRes.Content.ReadFromJsonAsync<JsonElement>();
        return cJson.GetProperty("id").GetGuid();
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

    private async Task<JsonElement> SendChannelMessageAsync(Guid serverId, Guid channelId, TestActor who, string content, Guid? clientMessageId = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels/{channelId}/messages")
        {
            Content = JsonContent.Create(new { clientMessageId = clientMessageId ?? Guid.NewGuid(), content })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        using var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Controlled_SubscribeChannel_validates_payload_denies_outsiders_voice_and_wrong_server_and_delivers_to_two_accounts_once()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        var voiceChannelId = Guid.CreateVersion7();
        await using (var adminConn = new NpgsqlConnection(database.Admin))
        {
            await adminConn.OpenAsync();
            await using var vCmd = new NpgsqlCommand("""
                INSERT INTO community.channels(space_id, server_id, name, name_key, kind, default_view, created_at, updated_at)
                VALUES(@c, @s, 'voice-hub-1', 'voice-hub-1', 2, 1, clock_timestamp(), clock_timestamp());
                """, adminConn);
            vCmd.Parameters.AddWithValue("c", voiceChannelId);
            vCmd.Parameters.AddWithValue("s", serverId);
            await vCmd.ExecuteNonQueryAsync();
        }
        var (otherServerId, _, _) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        await using var ownerWs = await ChannelSocketClient.Connect(app.Server, owner.Token);
        await using var memberWs = await ChannelSocketClient.Connect(app.Server, member.Token);
        await using var outsiderWs = await ChannelSocketClient.Connect(app.Server, outsider.Token);

        // Payload validation: empty GUID or extra field returns 400 Common.ValidationFailed.
        var badGuid = await ownerWs.InvokeRaw("SubscribeChannel", new { serverId = Guid.Empty, channelId });
        Assert.Equal(400, ChannelSocketClient.ReadProblem(badGuid).GetProperty("status").GetInt32());
        var extraProp = await ownerWs.InvokeRaw("SubscribeChannel", new { serverId, channelId, extra = 1 });
        Assert.Equal(400, ChannelSocketClient.ReadProblem(extraProp).GetProperty("status").GetInt32());

        // Outsider, wrong serverId, and voice channel all receive 404 RESOURCE_NOT_FOUND without leaking details.
        foreach (var denied in new[]
        {
            await outsiderWs.InvokeChannel("SubscribeChannel", serverId, channelId),
            await memberWs.InvokeChannel("SubscribeChannel", otherServerId, channelId),
            await memberWs.InvokeChannel("SubscribeChannel", serverId, voiceChannelId),
        })
        {
            var problem = ChannelSocketClient.ReadProblem(denied);
            Assert.Equal(404, problem.GetProperty("status").GetInt32());
            Assert.Equal("RESOURCE_NOT_FOUND", problem.GetProperty("errorCode").GetString());
        }

        // Account whose email verification is cleared is blocked on SubscribeChannel with 403 ACCOUNT_ACCESS_DENIED.
        var unverified = await RegisterAsync("cr_unv");
        await JoinServerAsync(serverId, unverified);
        await using var unverifiedWs = await ChannelSocketClient.Connect(app.Server, unverified.Token);
        await database.Sql("UPDATE identity.user_emails SET verified_at=NULL WHERE user_id=@id", unverified.UserId);
        var unvDenied = await unverifiedWs.InvokeChannel("SubscribeChannel", serverId, channelId);
        var unvProblem = ChannelSocketClient.ReadProblem(unvDenied);
        Assert.Equal(403, unvProblem.GetProperty("status").GetInt32());
        Assert.Equal("ACCOUNT_ACCESS_DENIED", unvProblem.GetProperty("errorCode").GetString());

        // Repeat SubscribeChannel is idempotent and returns exact acknowledgement.
        await ownerWs.SubscribeChannel(serverId, channelId);
        await ownerWs.SubscribeChannel(serverId, channelId);
        await memberWs.SubscribeChannel(serverId, channelId);

        var opId = Guid.NewGuid();
        var sent = await SendChannelMessageAsync(serverId, channelId, owner, "Tin trực tiếp đầu tiên", opId);
        // Replay with identical clientMessageId + content creates no duplicate outbox row.
        await SendChannelMessageAsync(serverId, channelId, owner, "Tin trực tiếp đầu tiên", opId);

        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));
        Assert.False(await Dispatcher.DispatchOnceAsync(conversationId: channelId));

        var ownerEvt = await ownerWs.ReadChannelMessage();
        var memberEvt = await memberWs.ReadChannelMessage();
        Assert.Equal(ownerEvt.GetProperty("eventId").GetGuid(), memberEvt.GetProperty("eventId").GetGuid());
        Assert.Equal(serverId, memberEvt.GetProperty("serverId").GetGuid());
        Assert.Equal(channelId, memberEvt.GetProperty("channelId").GetGuid());
        Assert.Equal(sent.GetProperty("id").GetGuid(), memberEvt.GetProperty("message").GetProperty("id").GetGuid());
        Assert.Equal("Tin trực tiếp đầu tiên", memberEvt.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("1", memberEvt.GetProperty("message").GetProperty("sequence").GetString());
        Assert.Equal("1", memberEvt.GetProperty("message").GetProperty("version").GetString());

        Assert.Empty(ownerWs.ChannelMessages);
        Assert.Empty(memberWs.ChannelMessages);
        Assert.Empty(outsiderWs.ChannelMessages);

        // Outbox payload is strictly body-free and marked published.
        var outboxStats = await ScalarAsync<string>($"""
            SELECT concat(
                count(*), ':',
                count(*) FILTER (WHERE published_at IS NULL), ':',
                count(*) FILTER (WHERE payload ? 'content' OR payload ? 'body')
            )
            FROM messaging.outbox_events
            WHERE space_id = '{channelId}'
            """);
        Assert.Equal("1:0:0", outboxStats);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(database.Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task UnsubscribeChannel_stops_delivery_and_Outbox_recovers_expired_lease_with_latest_message_version()
    {
        var (serverId, ownerMembershipId, channelA) = await CreateServerAndChannelAsync();
        var channelB = await CreateChannelAsync(serverId, ownerMembershipId);
        await JoinServerAsync(serverId, member);

        await using var ownerWs = await ChannelSocketClient.Connect(app.Server, owner.Token);
        await using var memberWs = await ChannelSocketClient.Connect(app.Server, member.Token);

        await ownerWs.SubscribeChannel(serverId, channelA);
        await memberWs.SubscribeChannel(serverId, channelA);
        await memberWs.SubscribeChannel(serverId, channelB);

        var unsubAck = await memberWs.InvokeChannel("UnsubscribeChannel", serverId, channelA);
        Assert.False(unsubAck.GetProperty("result").GetProperty("subscribed").GetBoolean());
        Assert.Equal(serverId, unsubAck.GetProperty("result").GetProperty("serverId").GetGuid());
        Assert.Equal(channelA, unsubAck.GetProperty("result").GetProperty("channelId").GetGuid());

        await SendChannelMessageAsync(serverId, channelA, owner, "Bản gốc trước khi sửa");
        // Simulate message edited in DB before outbox dispatch & active lease held by crashed worker.
        await database.Sql($"UPDATE messaging.messages SET content = 'Bản hiện hành v2', version = 2, edited_at = clock_timestamp() WHERE space_id = '{channelA}';");
        await database.Sql($"UPDATE messaging.outbox_events SET lease_token = gen_random_uuid(), lease_expires_at = clock_timestamp() + interval '1 minute' WHERE space_id = '{channelA}';");

        // Unexpired lease is never stolen.
        Assert.False(await Dispatcher.DispatchOnceAsync(conversationId: channelA));

        // Expired lease recovers and delivers current v2 state only to subscribed ownerWs (not unsubscribed memberWs).
        await database.Sql($"UPDATE messaging.outbox_events SET lease_expires_at = clock_timestamp() - interval '1 second' WHERE space_id = '{channelA}';");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelA));

        var evtA = await ownerWs.ReadChannelMessage();
        Assert.Equal("Bản hiện hành v2", evtA.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("2", evtA.GetProperty("message").GetProperty("version").GetString());
        Assert.Empty(memberWs.ChannelMessages);

        // Meanwhile memberWs still receives events on channelB!
        await SendChannelMessageAsync(serverId, channelB, owner, "Tin ở phòng B");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelB));
        var evtB = await memberWs.ReadChannelMessage();
        Assert.Equal("Tin ở phòng B", evtB.GetProperty("message").GetProperty("content").GetString());
    }

    [Fact]
    public async Task Reconnect_and_after_cursor_reconcile_missed_messages_without_gaps_or_duplicates()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        await SendChannelMessageAsync(serverId, channelId, owner, "Tin #1");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));

        // Member opens history to obtain resumeCursor and subscribes.
        using var initialGet = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/messages");
        initialGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var initialRes = await client.SendAsync(initialGet);
        var initialPage = await initialRes.Content.ReadFromJsonAsync<JsonElement>();
        var resumeCursor = initialPage.GetProperty("resumeCursor").GetString()!;
        Assert.Single(initialPage.GetProperty("items").EnumerateArray());

        var memberWs1 = await ChannelSocketClient.Connect(app.Server, member.Token);
        await memberWs1.SubscribeChannel(serverId, channelId);

        // Member disconnects; owner sends #2 and #3 while member is offline.
        await memberWs1.DisposeAsync();
        await SendChannelMessageAsync(serverId, channelId, owner, "Tin #2 lúc mất mạng");
        await SendChannelMessageAsync(serverId, channelId, owner, "Tin #3 lúc mất mạng");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));

        // Member reconnects, subscribes first, catches up via REST `after`, then receives live #4.
        await using var memberWs2 = await ChannelSocketClient.Connect(app.Server, member.Token);
        await memberWs2.SubscribeChannel(serverId, channelId);

        using var catchupGet = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?after={Uri.EscapeDataString(resumeCursor)}");
        catchupGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var catchupRes = await client.SendAsync(catchupGet);
        Assert.Equal(HttpStatusCode.OK, catchupRes.StatusCode);
        var catchupPage = await catchupRes.Content.ReadFromJsonAsync<JsonElement>();
        var caughtUp = catchupPage.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("content").GetString()!).ToArray();
        Assert.Equal(new[] { "Tin #2 lúc mất mạng", "Tin #3 lúc mất mạng" }, caughtUp);

        await SendChannelMessageAsync(serverId, channelId, owner, "Tin #4 trực tiếp sau kết nối lại");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));
        var live4 = await memberWs2.ReadChannelMessage();
        Assert.Equal("Tin #4 trực tiếp sau kết nối lại", live4.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("4", live4.GetProperty("message").GetProperty("sequence").GetString());
    }

    [Fact]
    public async Task Channel_ACL_deny_and_session_logout_cut_off_channel_delivery_within_five_seconds_while_preserving_authorized_rooms()
    {
        var (serverId, ownerMembershipId, restrictedChannel) = await CreateServerAndChannelAsync();
        var openChannel = await CreateChannelAsync(serverId, ownerMembershipId);
        var memberMembershipId = await JoinServerAsync(serverId, member);

        await using var ownerWs = await ChannelSocketClient.Connect(app.Server, owner.Token);
        await using var memberWs = await ChannelSocketClient.Connect(app.Server, member.Token);

        await ownerWs.SubscribeChannel(serverId, restrictedChannel);
        await memberWs.SubscribeChannel(serverId, restrictedChannel);
        await memberWs.SubscribeChannel(serverId, openChannel);

        // Revoke member's view permission on restrictedChannel via real Community ACL endpoint.
        var sw = Stopwatch.StartNew();
        using var aclReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{restrictedChannel}/access")
        {
            Content = JsonContent.Create(new
            {
                expectedAccessVersion = "1",
                defaultView = "deny",
                roleOverrides = Array.Empty<object>(),
                memberOverrides = Array.Empty<object>()
            })
        };
        aclReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        aclReq.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
        using var aclRes = await client.SendAsync(aclReq);
        Assert.Equal(HttpStatusCode.OK, aclRes.StatusCode);

        var channelRevoked = await memberWs.ReadChannelRevoked();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Channel ACL cutoff took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(serverId, channelRevoked.GetProperty("serverId").GetGuid());
        Assert.Equal(restrictedChannel, channelRevoked.GetProperty("channelId").GetGuid());
        Assert.Equal(memberMembershipId, channelRevoked.GetProperty("membershipId").GetGuid());
        Assert.Equal("permission_changed", channelRevoked.GetProperty("reason").GetString());

        // Subsequent message in restrictedChannel reaches ownerWs ONLY, never memberWs; memberWs cannot re-subscribe.
        await SendChannelMessageAsync(serverId, restrictedChannel, owner, "Tin mật sau khi đổi ACL");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: restrictedChannel));
        var ownerMsg = await ownerWs.ReadChannelMessage();
        Assert.Equal("Tin mật sau khi đổi ACL", ownerMsg.GetProperty("message").GetProperty("content").GetString());
        Assert.Empty(memberWs.ChannelMessages);

        var reSubDenied = await memberWs.InvokeChannel("SubscribeChannel", serverId, restrictedChannel);
        Assert.Equal(404, ChannelSocketClient.ReadProblem(reSubDenied).GetProperty("status").GetInt32());

        // Meanwhile memberWs remains connected and still receives events on openChannel!
        await SendChannelMessageAsync(serverId, openChannel, owner, "Tin công khai vẫn nhận bình thường");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: openChannel));
        var openMsg = await memberWs.ReadChannelMessage();
        Assert.Equal("Tin công khai vẫn nhận bình thường", openMsg.GetProperty("message").GetProperty("content").GetString());

        // Finally, revoking member's session closes the connection within 5 seconds and blocks reconnect.
        sw.Restart();
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout")
        {
            Content = JsonContent.Create(new { refreshToken = member.RefreshToken })
        };
        logoutReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var logoutRes = await client.SendAsync(logoutReq);
        Assert.Equal(HttpStatusCode.NoContent, logoutRes.StatusCode);

        await memberWs.Closed.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Paused_outbox_and_multi_page_after_cursor_reconcile_105_missed_messages_with_pinned_frontier_and_live_handoff()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        var msg1 = await SendChannelMessageAsync(serverId, channelId, owner, "Tin mốc #1");
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));

        using var initialGet = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/messages");
        initialGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var initialRes = await client.SendAsync(initialGet);
        var initialPage = await initialRes.Content.ReadFromJsonAsync<JsonElement>();
        var resumeCursor = initialPage.GetProperty("resumeCursor").GetString()!;

        var memberWs1 = await ChannelSocketClient.Connect(app.Server, member.Token);
        await memberWs1.SubscribeChannel(serverId, channelId);

        // Member disconnects AND outbox worker stays paused while 105 messages (#2..#106) commit (including concurrent batch).
        await memberWs1.DisposeAsync();
        for (var i = 2; i <= 96; i++)
            await SendChannelMessageAsync(serverId, channelId, owner, $"Tin ngoại tuyến #{i}");
        await Task.WhenAll(Enumerable.Range(97, 10).Select(i =>
            SendChannelMessageAsync(serverId, channelId, i % 2 == 0 ? owner : member, $"Tin đồng thời #{i}")));

        // Member reconnects and subscribes BEFORE starting multi-page REST catch-up.
        await using var memberWs2 = await ChannelSocketClient.Connect(app.Server, member.Token);
        await memberWs2.SubscribeChannel(serverId, channelId);

        var collected = new Dictionary<Guid, int>
        {
            [msg1.GetProperty("id").GetGuid()] = 1
        };

        // Page 1 of `after` catch-up (50 items: sequences 2..51), pinning frontier H = 106.
        using var get1 = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?after={Uri.EscapeDataString(resumeCursor)}");
        get1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var res1 = await client.SendAsync(get1);
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        var page1 = await res1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(50, page1.GetProperty("items").GetArrayLength());
        Assert.True(page1.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.Null, page1.GetProperty("resumeCursor").ValueKind);
        Assert.Equal("106", page1.GetProperty("throughSequence").GetString());
        foreach (var item in page1.GetProperty("items").EnumerateArray())
            collected[item.GetProperty("id").GetGuid()] = int.Parse(item.GetProperty("sequence").GetString()!);

        // Mid-recovery: message #107 commits AND paused outbox worker resumes, flushing #2..#107 onto live socket!
        await SendChannelMessageAsync(serverId, channelId, owner, "Tin trực tiếp #107 lúc đang bù trang");
        while (await Dispatcher.DispatchOnceAsync(conversationId: channelId)) { }

        // Page 2 of `after` catch-up (50 items: sequences 52..101) keeps pinned throughSequence = 106!
        var cursor2 = page1.GetProperty("nextCursor").GetString()!;
        using var get2 = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?after={Uri.EscapeDataString(cursor2)}&through=106");
        get2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var res2 = await client.SendAsync(get2);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        var page2 = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(50, page2.GetProperty("items").GetArrayLength());
        Assert.True(page2.GetProperty("hasMore").GetBoolean());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("resumeCursor").ValueKind);
        Assert.Equal("106", page2.GetProperty("throughSequence").GetString());
        foreach (var item in page2.GetProperty("items").EnumerateArray())
            collected[item.GetProperty("id").GetGuid()] = int.Parse(item.GetProperty("sequence").GetString()!);

        // Page 3 of `after` catch-up (final 5 items: sequences 102..106) completes frontier and issues new resumeCursor.
        var cursor3 = page2.GetProperty("nextCursor").GetString()!;
        using var get3 = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?after={Uri.EscapeDataString(cursor3)}&through=106");
        get3.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var res3 = await client.SendAsync(get3);
        Assert.Equal(HttpStatusCode.OK, res3.StatusCode);
        var page3 = await res3.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, page3.GetProperty("items").GetArrayLength());
        Assert.False(page3.GetProperty("hasMore").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(page3.GetProperty("resumeCursor").GetString()));
        Assert.Equal("106", page3.GetProperty("throughSequence").GetString());
        foreach (var item in page3.GetProperty("items").EnumerateArray())
            collected[item.GetProperty("id").GetGuid()] = int.Parse(item.GetProperty("sequence").GetString()!);

        // Drain buffered WebSocket frames (#2..#107) and deduplicate by message ID -> exact 1..107 contiguous set!
        while (memberWs2.ChannelMessages.TryDequeue(out var evt))
        {
            var msg = evt.GetProperty("message");
            collected[msg.GetProperty("id").GetGuid()] = int.Parse(msg.GetProperty("sequence").GetString()!);
        }
        if (!collected.ContainsValue(107))
        {
            var evt107 = await memberWs2.ReadChannelMessage();
            var msg = evt107.GetProperty("message");
            collected[msg.GetProperty("id").GetGuid()] = int.Parse(msg.GetProperty("sequence").GetString()!);
        }

        Assert.Equal(107, collected.Count);
        Assert.Equal(Enumerable.Range(1, 107), collected.Values.OrderBy(x => x));
    }

    [Fact]
    public async Task Role_assign_revoke_role_delete_membership_epoch_and_account_unavailability_cut_off_within_five_seconds()
    {
        var (serverId, ownerMembershipId, channelId) = await CreateServerAndChannelAsync();
        var memberMembershipId = await JoinServerAsync(serverId, member);

        // Create `R_Allow` and `R_Deny` custom roles and set channel defaultView = deny, R_Allow = allow, R_Deny = deny.
        async Task<(Guid Id, string Version)> CreateRoleAsync(string roleName)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/roles")
            {
                Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = roleName, permissions = Array.Empty<string>() })
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            req.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            return (json.GetProperty("id").GetGuid(), json.GetProperty("version").GetString()!);
        }

        async Task SetMemberRolesAsync(Guid targetUserId, Guid targetMembershipId, Guid[] roleIds)
        {
            using var getReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/members/{targetUserId}/roles");
            getReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            using var getRes = await client.SendAsync(getReq);
            getRes.EnsureSuccessStatusCode();
            var current = await getRes.Content.ReadFromJsonAsync<JsonElement>();

            using var putReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/members/{targetUserId}/roles")
            {
                Content = JsonContent.Create(new
                {
                    membershipId = targetMembershipId,
                    expectedVersion = current.GetProperty("version").GetString(),
                    roleIds
                })
            };
            putReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            putReq.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var putRes = await client.SendAsync(putReq);
            Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        }

        var (allowRoleId, _) = await CreateRoleAsync("R_Allow");
        var (denyRoleId, denyRoleVer) = await CreateRoleAsync("R_Deny");

        using (var aclReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
        {
            Content = JsonContent.Create(new
            {
                expectedAccessVersion = "1",
                defaultView = "deny",
                roleOverrides = new[]
                {
                    new { roleId = allowRoleId, effect = "allow" },
                    new { roleId = denyRoleId, effect = "deny" }
                },
                memberOverrides = Array.Empty<object>()
            })
        })
        {
            aclReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            aclReq.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var aclRes = await client.SendAsync(aclReq);
            Assert.Equal(HttpStatusCode.OK, aclRes.StatusCode);
        }

        // Grant `R_Allow` to member: member sends msgOp1, fetches cursors (`before` + `resumeCursor`), and subscribes!
        await SetMemberRolesAsync(member.UserId, memberMembershipId, [allowRoleId]);
        await SendChannelMessageAsync(serverId, channelId, owner, "Tin #1 trước thu hồi");
        var priorClientMessageId = Guid.NewGuid();
        await SendChannelMessageAsync(serverId, channelId, member, "Tin #2 của thành viên", priorClientMessageId);
        while (await Dispatcher.DispatchOnceAsync(conversationId: channelId)) { }

        using var histReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/messages?limit=1");
        histReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
        using var histRes = await client.SendAsync(histReq);
        Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
        var histPage = await histRes.Content.ReadFromJsonAsync<JsonElement>();
        var savedBeforeCursor = histPage.GetProperty("nextCursor").GetString()!;
        var savedResumeCursor = histPage.GetProperty("resumeCursor").GetString()!;

        await using var ownerWs = await ChannelSocketClient.Connect(app.Server, owner.Token);
        await using var memberWs = await ChannelSocketClient.Connect(app.Server, member.Token);
        await ownerWs.SubscribeChannel(serverId, channelId);
        await memberWs.SubscribeChannel(serverId, channelId);

        // 1) UC-COM-21 (Deny-wins role assignment: [R_Allow, R_Deny]) -> < 5s live cutoff + HTTP/Cursor/Send/Replay all 404!
        var sw = Stopwatch.StartNew();
        await SetMemberRolesAsync(member.UserId, memberMembershipId, [allowRoleId, denyRoleId]);
        var rev1 = await memberWs.ReadChannelRevoked();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"UC-COM-21 cutoff took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal("permission_changed", rev1.GetProperty("reason").GetString());
        Assert.Equal(memberMembershipId, rev1.GetProperty("membershipId").GetGuid());

        foreach (var path in new[]
        {
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages",
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?before={Uri.EscapeDataString(savedBeforeCursor)}",
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?after={Uri.EscapeDataString(savedResumeCursor)}"
        })
        {
            using var g = new HttpRequestMessage(HttpMethod.Get, path);
            g.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var r = await client.SendAsync(g);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }

        // Both a brand-new POST and a replay of priorClientMessageId fail closed with 404 after permission loss!
        foreach (var (opId, body) in new[] { (Guid.NewGuid(), "Tin mới bị chặn"), (priorClientMessageId, "Tin #2 của thành viên") })
        {
            using var p = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels/{channelId}/messages")
            {
                Content = JsonContent.Create(new { clientMessageId = opId, content = body })
            };
            p.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var r = await client.SendAsync(p);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }

        // 2) UC-COM-20: Deleting `R_Deny` re-opens access (`R_Allow` remains); then deleting `R_Allow` cuts off live socket < 5s!
        using (var delDeny = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/roles/{denyRoleId}?expectedVersion={Uri.EscapeDataString(denyRoleVer)}"))
        {
            delDeny.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            delDeny.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var delDenyRes = await client.SendAsync(delDeny);
            Assert.True(delDenyRes.IsSuccessStatusCode);
        }

        await memberWs.SubscribeChannel(serverId, channelId);

        using var rolesGet = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/roles?limit=50");
        rolesGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var rolesRes = await client.SendAsync(rolesGet);
        var rolesJson = await rolesRes.Content.ReadFromJsonAsync<JsonElement>();
        var allowRoleVer = rolesJson.GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("id").GetGuid() == allowRoleId).GetProperty("version").GetString()!;

        sw.Restart();
        using (var delAllow = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/roles/{allowRoleId}?expectedVersion={Uri.EscapeDataString(allowRoleVer)}"))
        {
            delAllow.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            delAllow.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var delAllowRes = await client.SendAsync(delAllow);
            Assert.True(delAllowRes.IsSuccessStatusCode);
        }

        var rev2 = await memberWs.ReadChannelRevoked();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"UC-COM-20 role delete cutoff took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal("permission_changed", rev2.GetProperty("reason").GetString());

        // 3) Re-open channel (`defaultView = allow`), subscribe under `memberMembershipId`, then rotate membership epoch (leave & rejoin):
        // old subscription receives `membership_left` (< 5s), old resumeCursor returns 409 ACCESS_CHANGED, new epoch works!
        using (var getAcl = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/access"))
        {
            getAcl.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            using var getAclRes = await client.SendAsync(getAcl);
            var curAcl = await getAclRes.Content.ReadFromJsonAsync<JsonElement>();
            using var openAcl = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
            {
                Content = JsonContent.Create(new
                {
                    expectedAccessVersion = curAcl.GetProperty("accessVersion").GetString(),
                    defaultView = "allow",
                    roleOverrides = Array.Empty<object>(),
                    memberOverrides = Array.Empty<object>()
                })
            };
            openAcl.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            openAcl.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var openAclRes = await client.SendAsync(openAcl);
            Assert.Equal(HttpStatusCode.OK, openAclRes.StatusCode);
        }

        await memberWs.SubscribeChannel(serverId, channelId);
        var newMembershipId = Guid.CreateVersion7();
        sw.Restart();
        await database.Sql($"""
            UPDATE community.server_members
            SET membership_id = '{newMembershipId}', version = version + 1
            WHERE server_id = '{serverId}' AND user_id = '{member.UserId}';

            INSERT INTO community.access_scopes(authority, scope_kind, user_id, session_id, server_id, channel_id, membership_id, permission_code, current_epoch)
            VALUES
                (2, 3, '{member.UserId}', '00000000-0000-0000-0000-000000000000', '{serverId}', '00000000-0000-0000-0000-000000000000', '{newMembershipId}', '', 1),
                (2, 4, '{member.UserId}', '00000000-0000-0000-0000-000000000000', '{serverId}', '{channelId}', '{newMembershipId}', '', 1)
            ON CONFLICT DO NOTHING;
            """);

        var revEpoch = await memberWs.ReadChannelRevoked();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Membership epoch cutoff took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal("membership_left", revEpoch.GetProperty("reason").GetString());
        Assert.Equal(memberMembershipId, revEpoch.GetProperty("membershipId").GetGuid());

        // Cursor from old membershipId epoch is rejected with 409 ACCESS_CHANGED!
        using (var staleCurReq = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/servers/{serverId}/channels/{channelId}/messages?after={Uri.EscapeDataString(savedResumeCursor)}"))
        {
            staleCurReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var staleCurRes = await client.SendAsync(staleCurReq);
            Assert.Equal(HttpStatusCode.Conflict, staleCurRes.StatusCode);
            var staleProb = await staleCurRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("ACCESS_CHANGED", staleProb.GetProperty("errorCode").GetString());
        }

        // Re-subscribing under newMembershipId succeeds, then clearing verified primary email cuts off with `account_unavailable` & closes WS < 5s!
        await memberWs.SubscribeChannel(serverId, channelId);
        sw.Restart();
        await database.Sql("UPDATE identity.user_emails SET verified_at = NULL WHERE user_id = @id", member.UserId);
        var revAcc = await memberWs.ReadChannelRevoked();
        await memberWs.Closed.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Account unavailable cutoff took {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal("account_unavailable", revAcc.GetProperty("reason").GetString());
        Assert.Equal(newMembershipId, revAcc.GetProperty("membershipId").GetGuid());
    }

    [Fact]
    public async Task Concurrent_fence_contention_blocks_pre_revocation_permits_and_concurrent_writes_after_revocation()
    {
        var (serverId, ownerMembershipId, channelId) = await CreateServerAndChannelAsync();
        var memberMembershipId = await JoinServerAsync(serverId, member);

        // Part A: Deterministic contention — acquire valid pre-revocation permit for `member`, commit ACL fence,
        // then prove local `messaging.access_fences` immediately rejects `BeginChannelAsync` with `ACCESS_CHANGED`!
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var authority = scope.ServiceProvider.GetRequiredService<IMessagingChannelAuthority>();
            var data = scope.ServiceProvider.GetRequiredService<IChannelRealtimeData>();

            var (preIdentityPermit, preCommunityPermit) = await authority.AcquireAsync(
                member.Session,
                IdentityPurpose.ChannelSend,
                serverId,
                channelId,
                CancellationToken.None,
                memberMembershipId);

            // Owner commits ACL deny while member holds preCommunityPermit in flight!
            using var aclReq = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
            {
                Content = JsonContent.Create(new
                {
                    expectedAccessVersion = "1",
                    defaultView = "deny",
                    roleOverrides = Array.Empty<object>(),
                    memberOverrides = Array.Empty<object>()
                })
            };
            aclReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            aclReq.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var aclRes = await client.SendAsync(aclReq);
            Assert.Equal(HttpStatusCode.OK, aclRes.StatusCode);

            var fencedEx = await Assert.ThrowsAsync<MessagingAccessFailure>(async () =>
            {
                await using var tx = await data.BeginChannelAsync(preIdentityPermit, preCommunityPermit, CancellationToken.None);
            });
            Assert.Equal("ACCESS_CHANGED", fencedEx.Error.Code);

            // Re-acquiring after fence fails closed with RESOURCE_NOT_FOUND!
            var deniedEx = await Assert.ThrowsAsync<MessagingAccessFailure>(() =>
                authority.AcquireAsync(member.Session, IdentityPurpose.ChannelSend, serverId, channelId, CancellationToken.None, memberMembershipId));
            Assert.Equal("RESOURCE_NOT_FOUND", deniedEx.Error.Code);
        }

        // Part B: Multi-worker contention race — re-open channel, subscribe memberWs, race concurrent POSTs + Outbox dispatch against ACL revoke!
        using (var reOpen = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
        {
            Content = JsonContent.Create(new
            {
                expectedAccessVersion = "2",
                defaultView = "allow",
                roleOverrides = Array.Empty<object>(),
                memberOverrides = Array.Empty<object>()
            })
        })
        {
            reOpen.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            reOpen.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var reOpenRes = await client.SendAsync(reOpen);
            Assert.Equal(HttpStatusCode.OK, reOpenRes.StatusCode);
        }

        await using var memberWs = await ChannelSocketClient.Connect(app.Server, member.Token);
        await memberWs.SubscribeChannel(serverId, channelId);

        var revokeCommitted = 0;
        var postRevokeAcceptedCount = 0;

        var writerTasks = Enumerable.Range(1, 10).Select(async idx =>
        {
            await Task.Delay(idx * 5);
            var startedAfterRevoke = Volatile.Read(ref revokeCommitted) == 1;
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels/{channelId}/messages")
            {
                Content = JsonContent.Create(new { clientMessageId = Guid.NewGuid(), content = $"Contention #{idx}" })
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var res = await client.SendAsync(req);
            if (startedAfterRevoke && res.IsSuccessStatusCode)
                Interlocked.Increment(ref postRevokeAcceptedCount);
            Assert.Contains(res.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Conflict, HttpStatusCode.ServiceUnavailable });
        });

        var revokeTask = Task.Run(async () =>
        {
            await Task.Delay(20);
            using var req = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
            {
                Content = JsonContent.Create(new
                {
                    expectedAccessVersion = "3",
                    defaultView = "deny",
                    roleOverrides = Array.Empty<object>(),
                    memberOverrides = Array.Empty<object>()
                })
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            req.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Interlocked.Exchange(ref revokeCommitted, 1);
        });

        await Task.WhenAll(writerTasks.Append(revokeTask));
        Assert.Equal(0, postRevokeAcceptedCount);

        // Drain any outbox events created before revocation: memberWs MUST receive ChannelAccessRevoked and ZERO post-revocation messages!
        await SendChannelMessageAsync(serverId, channelId, owner, "Owner secret after race");
        while (await Dispatcher.DispatchOnceAsync(conversationId: channelId)) { }

        var raceRevoked = await memberWs.ReadChannelRevoked();
        Assert.Equal("permission_changed", raceRevoked.GetProperty("reason").GetString());
        while (memberWs.ChannelMessages.TryDequeue(out var delivered))
        {
            Assert.NotEqual("Owner secret after race", delivered.GetProperty("message").GetProperty("content").GetString());
        }
    }

    [Fact]
    public async Task Edit_and_delete_channel_message_enforce_author_CAS_contention_current_permission_and_broadcast_realtime_updates()
    {
        var (serverId, ownerMembershipId, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        await using var ownerWs = await ChannelSocketClient.Connect(app.Server, owner.Token);
        await using var memberWs = await ChannelSocketClient.Connect(app.Server, member.Token);
        await ownerWs.SubscribeChannel(serverId, channelId);
        await memberWs.SubscribeChannel(serverId, channelId);

        var op1 = Guid.NewGuid();
        var msg1 = await SendChannelMessageAsync(serverId, channelId, member, "Tin gốc của thành viên", op1);
        var msg1Id = msg1.GetProperty("id").GetGuid();
        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));
        await ownerWs.ReadChannelMessage();
        await memberWs.ReadChannelMessage();

        // 1) Server owner CANNOT edit or delete another member's message (403 AUTHOR_REQUIRED); outsider gets 404 RESOURCE_NOT_FOUND!
        foreach (var (who, expectedStatus, expectedCode) in new[]
        {
            (owner, HttpStatusCode.Forbidden, "AUTHOR_REQUIRED"),
            (outsider, HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND")
        })
        {
            using var pReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}")
            {
                Content = JsonContent.Create(new { content = "Sửa trái phép", expectedVersion = "1" })
            };
            pReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
            using var pRes = await client.SendAsync(pReq);
            Assert.Equal(expectedStatus, pRes.StatusCode);
            Assert.Equal(expectedCode, (await pRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());

            using var dReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}?expectedVersion=1");
            dReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
            using var dRes = await client.SendAsync(dReq);
            Assert.Equal(expectedStatus, dRes.StatusCode);
            Assert.Equal(expectedCode, (await dRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());
        }

        // 2) Author edits own message -> v2, EditedAt != null, live ChannelMessageChanged v2 delivered, 0 edit-history rows, body-free outbox!
        using (var editReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}")
        {
            Content = JsonContent.Create(new { content = "Nội dung đã sửa v2 👨‍👩‍👧‍👦", expectedVersion = "1" })
        })
        {
            editReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var editRes = await client.SendAsync(editReq);
            Assert.Equal(HttpStatusCode.OK, editRes.StatusCode);
            var editBody = await editRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("2", editBody.GetProperty("version").GetString());
            Assert.Equal("Nội dung đã sửa v2 👨‍👩‍👧‍👦", editBody.GetProperty("content").GetString());
            Assert.NotEqual(JsonValueKind.Null, editBody.GetProperty("editedAt").ValueKind);
        }

        Assert.True(await Dispatcher.DispatchOnceAsync(conversationId: channelId));
        var liveEditOwner = await ownerWs.ReadChannelMessage();
        var liveEditMember = await memberWs.ReadChannelMessage();
        Assert.Equal("2", liveEditOwner.GetProperty("message").GetProperty("version").GetString());
        Assert.Equal("Nội dung đã sửa v2 👨‍👩‍👧‍👦", liveEditOwner.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal("2", liveEditMember.GetProperty("message").GetProperty("version").GetString());

        // 3) Concurrent Edit vs Edit race at expectedVersion = "2": exactly ONE wins (v3), the other gets 409 VERSION_CONFLICT!
        var editRace = await Task.WhenAll(new[] { "Đua sửa nhánh A", "Đua sửa nhánh B" }.Select(async text =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}")
            {
                Content = JsonContent.Create(new { content = text, expectedVersion = "2" })
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var res = await client.SendAsync(req);
            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            return (res.StatusCode, json);
        }));
        Assert.Single(editRace, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(editRace, r => r.StatusCode == HttpStatusCode.Conflict && r.json.GetProperty("errorCode").GetString() == "VERSION_CONFLICT");
        while (await Dispatcher.DispatchOnceAsync(conversationId: channelId)) { }
        while (ownerWs.ChannelMessages.TryDequeue(out _)) { }
        while (memberWs.ChannelMessages.TryDequeue(out _)) { }

        // 4) Concurrent Edit vs Delete race at expectedVersion = "3": serialized cleanly under FOR UPDATE space lock!
        var editVsDeleteTaskEdit = Task.Run(async () =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}")
            {
                Content = JsonContent.Create(new { content = "Sửa tranh xóa", expectedVersion = "3" })
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var res = await client.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonElement>());
        });
        var editVsDeleteTaskDel = Task.Run(async () =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}?expectedVersion=3");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var res = await client.SendAsync(req);
            return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonElement>());
        });
        var (raceEdit, raceDel) = (await editVsDeleteTaskEdit, await editVsDeleteTaskDel);
        Assert.Equal(1, (raceEdit.StatusCode == HttpStatusCode.OK ? 1 : 0) + (raceDel.StatusCode == HttpStatusCode.OK ? 1 : 0));

        // Ensure message ends in deleted tombstone state (if edit won v4, delete v4 now)
        if (raceDel.StatusCode != HttpStatusCode.OK)
        {
            Assert.Equal(HttpStatusCode.Conflict, raceDel.StatusCode);
            Assert.Equal("VERSION_CONFLICT", raceDel.Item2.GetProperty("errorCode").GetString());
            using var finalDel = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg1Id}?expectedVersion=4");
            finalDel.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var finalDelRes = await client.SendAsync(finalDel);
            Assert.Equal(HttpStatusCode.OK, finalDelRes.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Conflict, raceEdit.StatusCode);
            Assert.Equal("MESSAGE_DELETED", raceEdit.Item2.GetProperty("errorCode").GetString());
        }

        while (await Dispatcher.DispatchOnceAsync(conversationId: channelId)) { }
        JsonElement lastOwnerFrame = default;
        while (ownerWs.ChannelMessages.TryDequeue(out var f)) lastOwnerFrame = f;
        Assert.Equal(JsonValueKind.Null, lastOwnerFrame.GetProperty("message").GetProperty("content").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, lastOwnerFrame.GetProperty("message").GetProperty("deletedAt").ValueKind);

        // 5) Replaying original POST with op1 returns tombstone without resurrecting content; 0 message_edits rows exist; outbox is body-free!
        var replayAfterDelete = await SendChannelMessageAsync(serverId, channelId, member, "Tin gốc của thành viên", op1);
        Assert.Equal(msg1Id, replayAfterDelete.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, replayAfterDelete.GetProperty("content").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, replayAfterDelete.GetProperty("deletedAt").ValueKind);

        var privacyStats = await ScalarAsync<string>($"""
            SELECT concat(
                (SELECT count(*) FROM messaging.message_edits WHERE message_id = '{msg1Id}'), ':',
                (SELECT count(*) FROM messaging.outbox_events WHERE space_id = '{channelId}' AND (payload ? 'content' OR payload ? 'body'))
            )
            """);
        Assert.Equal("0:0", privacyStats);

        // 6) Current live permission required for edit & delete: member sends msg2, loses channel ACL view -> both PATCH & DELETE return 404!
        var msg2 = await SendChannelMessageAsync(serverId, channelId, member, "Tin số 2 trước khi mất quyền");
        var msg2Id = msg2.GetProperty("id").GetGuid();

        using (var denyAcl = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverId}/channels/{channelId}/access")
        {
            Content = JsonContent.Create(new
            {
                expectedAccessVersion = "1",
                defaultView = "deny",
                roleOverrides = Array.Empty<object>(),
                memberOverrides = Array.Empty<object>()
            })
        })
        {
            denyAcl.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            denyAcl.Headers.Add("X-SCDC-Membership-Id", ownerMembershipId.ToString("D"));
            using var denyRes = await client.SendAsync(denyAcl);
            Assert.Equal(HttpStatusCode.OK, denyRes.StatusCode);
        }

        using (var deniedPatch = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg2Id}")
        {
            Content = JsonContent.Create(new { content = "Sửa sau khi mất quyền", expectedVersion = "1" })
        })
        {
            deniedPatch.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var deniedPatchRes = await client.SendAsync(deniedPatch);
            Assert.Equal(HttpStatusCode.NotFound, deniedPatchRes.StatusCode);
        }

        using (var deniedDel = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/channels/{channelId}/messages/{msg2Id}?expectedVersion=1"))
        {
            deniedDel.Headers.Authorization = new AuthenticationHeaderValue("Bearer", member.Token);
            using var deniedDelRes = await client.SendAsync(deniedDel);
            Assert.Equal(HttpStatusCode.NotFound, deniedDelRes.StatusCode);
        }
    }

    [Fact]
    public async Task Risk_hardening_enforces_subscription_cap_maps_PATCH_DELETE_pre_controller_503_and_prunes_old_outbox()
    {
        var (serverId, ownerMembershipId, ch1) = await CreateServerAndChannelAsync();
        var ch2 = await CreateChannelAsync(serverId, ownerMembershipId);
        var ch3 = await CreateChannelAsync(serverId, ownerMembershipId);
        var msg = await SendChannelMessageAsync(serverId, ch1, owner, "risk-check-msg");
        var msgId = msg.GetProperty("id").GetGuid();

        // 1) Per-connection subscription cap enforces 429 SUBSCRIPTION_LIMIT_EXCEEDED while allowing idempotent re-subscribe.
        using (var cappedHost = app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, cfg) =>
            cfg.AddInMemoryCollection(new Dictionary<string, string?> { ["Modules:Messaging:Realtime:MaxSubscriptionsPerConnection"] = "2" }))))
        {
            await using var cappedWs = await ChannelSocketClient.Connect(cappedHost.Server, owner.Token);
            await cappedWs.SubscribeChannel(serverId, ch1);
            await cappedWs.SubscribeChannel(serverId, ch2);
            // Idempotent re-subscribe to ch1 must still succeed at capacity.
            await cappedWs.SubscribeChannel(serverId, ch1);

            var cappedErr = await cappedWs.InvokeChannel("SubscribeChannel", serverId, ch3);
            var cappedProb = ChannelSocketClient.ReadProblem(cappedErr);
            Assert.Equal(429, cappedProb.GetProperty("status").GetInt32());
            Assert.Equal("SUBSCRIPTION_LIMIT_EXCEEDED", cappedProb.GetProperty("errorCode").GetString());
        }

        // 2) GlobalExceptionHandler maps pre-controller transient DB unavailability on PATCH and DELETE message routes to 503 AUTHORITY_UNAVAILABLE.
        using (var outageHost = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IAuthenticatedSessionReader>();
            s.AddSingleton<IAuthenticatedSessionReader>(new FailingSessionReader());
        })))
        {
            using var outageClient = outageHost.CreateClient();
            using var patchReq = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/servers/{serverId}/channels/{ch1}/messages/{msgId}")
            {
                Content = JsonContent.Create(new { content = "updated", expectedVersion = "1" })
            };
            patchReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            using var patchRes = await outageClient.SendAsync(patchReq);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, patchRes.StatusCode);
            var patchProb = await patchRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("AUTHORITY_UNAVAILABLE", patchProb.GetProperty("errorCode").GetString());

            using var delReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/servers/{serverId}/channels/{ch1}/messages/{msgId}?expectedVersion=1");
            delReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            using var delRes = await outageClient.SendAsync(delReq);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, delRes.StatusCode);
            var delProb = await delRes.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("AUTHORITY_UNAVAILABLE", delProb.GetProperty("errorCode").GetString());
        }

        // 3) OutboxStore.PrunePublishedAsync deletes old published events while keeping recent published and unpublished events.
        var oldPublishedId = Guid.CreateVersion7();
        var freshPublishedId = Guid.CreateVersion7();
        var unpublishedId = Guid.CreateVersion7();
        await database.Sql($$"""
            INSERT INTO messaging.outbox_events(id, event_type, aggregate_type, aggregate_id, aggregate_version, space_id, payload, occurred_at, available_at, published_at)
            VALUES
                ('{{oldPublishedId}}', 'Messaging.ChannelMessageChanged', 'Message', '{{msgId}}', 1, '{{ch1}}', '{}'::jsonb, clock_timestamp() - interval '10 days', clock_timestamp() - interval '10 days', clock_timestamp() - interval '10 days'),
                ('{{freshPublishedId}}', 'Messaging.ChannelMessageChanged', 'Message', '{{msgId}}', 2, '{{ch1}}', '{}'::jsonb, clock_timestamp() - interval '1 hour', clock_timestamp() - interval '1 hour', clock_timestamp() - interval '1 hour'),
                ('{{unpublishedId}}', 'Messaging.ChannelMessageChanged', 'Message', '{{msgId}}', 3, '{{ch1}}', '{}'::jsonb, clock_timestamp() - interval '10 days', clock_timestamp() - interval '10 days', NULL);
            """);
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
            var pruned = await store.PrunePublishedAsync((int)TimeSpan.FromDays(7).TotalSeconds, 100, CancellationToken.None);
            Assert.True(pruned >= 1);
            Assert.Equal(0L, await database.Sql($"SELECT count(*) FROM messaging.outbox_events WHERE id = '{oldPublishedId}'"));
            Assert.Equal(1L, await database.Sql($"SELECT count(*) FROM messaging.outbox_events WHERE id = '{freshPublishedId}'"));
            Assert.Equal(1L, await database.Sql($"SELECT count(*) FROM messaging.outbox_events WHERE id = '{unpublishedId}'"));
        }
        finally
        {
            await database.Sql($"DELETE FROM messaging.outbox_events WHERE id IN ('{oldPublishedId}', '{freshPublishedId}', '{unpublishedId}')");
        }
    }

    private sealed class FailingSessionReader : IAuthenticatedSessionReader
    {
        public Task<SessionAccess> ReadAsync(AuthenticatedSession actor, CancellationToken cancellationToken, bool requireVerifiedEmail = true) =>
            throw new PostgresException("Simulated authority database outage", "FATAL", "FATAL", "58000");
    }

    private sealed class ChannelSocketClient : IAsyncDisposable
    {
        private readonly WebSocket socket;
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = new();
        private readonly Channel<JsonElement> channelMessages = Channel.CreateUnbounded<JsonElement>();
        private readonly Channel<JsonElement> channelRevocations = Channel.CreateUnbounded<JsonElement>();
        private readonly TaskCompletionSource handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task pump;
        private int serial;

        public Task Closed => closed.Task;
        public ConcurrentQueue<JsonElement> ChannelMessages { get; } = new();

        private ChannelSocketClient(WebSocket socket)
        {
            this.socket = socket;
            pump = PumpAsync();
        }

        public static async Task<ChannelSocketClient> Connect(TestServer server, string token)
        {
            var transport = server.CreateWebSocketClient();
            var ws = await transport.ConnectAsync(new Uri("ws://localhost/hubs/chat?access_token=" + Uri.EscapeDataString(token)), default);
            var client = new ChannelSocketClient(ws);
            await client.SendAsync(new { protocol = "json", version = 1 });
            await client.handshake.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (client.Closed.IsCompleted)
                throw new InvalidOperationException("Hub rejected connection during handshake.");
            return client;
        }

        public static JsonElement ReadProblem(JsonElement frame)
        {
            var err = frame.GetProperty("error").GetString()!;
            return JsonDocument.Parse(err[err.IndexOf('{')..(err.LastIndexOf('}') + 1)]).RootElement.Clone();
        }

        private Task SendAsync(object frame) =>
            socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(frame) + "\u001e"), WebSocketMessageType.Text, true, stop.Token);

        public async Task<JsonElement> InvokeRaw(string method, object arg)
        {
            var id = Interlocked.Increment(ref serial).ToString();
            var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[id] = done;
            await SendAsync(new { type = 1, invocationId = id, target = method, arguments = new[] { arg } });
            return await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        public Task<JsonElement> InvokeChannel(string method, Guid serverId, Guid channelId) =>
            InvokeRaw(method, new { serverId, channelId });

        public async Task SubscribeChannel(Guid serverId, Guid channelId)
        {
            var ack = await InvokeChannel("SubscribeChannel", serverId, channelId);
            Assert.False(ack.TryGetProperty("error", out var err), err.ValueKind == JsonValueKind.Undefined ? "" : err.ToString());
            var result = ack.GetProperty("result");
            Assert.Equal(serverId, result.GetProperty("serverId").GetGuid());
            Assert.Equal(channelId, result.GetProperty("channelId").GetGuid());
            Assert.True(result.GetProperty("subscribed").GetBoolean());
        }

        public async Task<JsonElement> ReadChannelMessage()
        {
            var item = await channelMessages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            ChannelMessages.TryDequeue(out _);
            return item;
        }

        public Task<JsonElement> ReadChannelRevoked() =>
            channelRevocations.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        private async Task PumpAsync()
        {
            var buffer = new byte[16384];
            using var data = new MemoryStream();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var received = await socket.ReceiveAsync(buffer, stop.Token);
                    if (received.MessageType == WebSocketMessageType.Close) return;
                    data.Write(buffer, 0, received.Count);
                    if (!received.EndOfMessage) continue;
                    var text = Encoding.UTF8.GetString(data.ToArray());
                    data.SetLength(0);
                    foreach (var frame in text.Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
                    {
                        using var doc = JsonDocument.Parse(frame);
                        var root = doc.RootElement;
                        if (!root.TryGetProperty("type", out var kind))
                        {
                            handshake.TrySetResult();
                            continue;
                        }
                        if (kind.GetInt32() == 6) continue; // Ping
                        if (kind.GetInt32() == 7) return; // Close frame with error
                        if (kind.GetInt32() == 3 && pending.TryRemove(root.GetProperty("invocationId").GetString()!, out var completion))
                        {
                            completion.TrySetResult(root.Clone());
                            continue;
                        }
                        if (kind.GetInt32() != 1) continue;
                        var target = root.GetProperty("target").GetString();
                        var payload = root.GetProperty("arguments")[0].Clone();
                        if (target == "ChannelMessageChanged")
                        {
                            ChannelMessages.Enqueue(payload);
                            await channelMessages.Writer.WriteAsync(payload);
                        }
                        else if (target == "ChannelAccessRevoked")
                        {
                            await channelRevocations.Writer.WriteAsync(payload);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (WebSocketException) { }
            catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
            finally
            {
                handshake.TrySetResult();
                closed.TrySetResult();
                channelMessages.Writer.TryComplete();
                channelRevocations.Writer.TryComplete();
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            try { socket.Abort(); } catch { }
            socket.Dispose();
            await pump;
            stop.Dispose();
        }
    }
}
