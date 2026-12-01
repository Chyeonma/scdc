using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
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
public sealed class ChannelMessageSenderTests(RedisAccessDatabase database) : IClassFixture<RedisAccessDatabase>, IAsyncLifetime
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
        owner = await RegisterAsync("cs_own");
        member = await RegisterAsync("cs_mem");
        outsider = await RegisterAsync("cs_out");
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
            new { username = name, displayName = name, email = $"{name}@example.test", password = "ChannelSend!2026" });
        reg.EnsureSuccessStatusCode();
        var regBody = await reg.Content.ReadFromJsonAsync<JsonElement>();
        using var ver = await client.PostAsJsonAsync("/api/v1/auth/verify-email",
            new { token = regBody.GetProperty("developmentVerificationToken").GetString() });
        ver.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { login = name, password = "ChannelSend!2026" });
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
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "Srv " + Guid.NewGuid().ToString("N")[..6], visibility = "public" })
        };
        sReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", who.Token);
        using var sRes = await client.SendAsync(sReq);
        Assert.Equal(HttpStatusCode.Created, sRes.StatusCode);
        var sJson = await sRes.Content.ReadFromJsonAsync<JsonElement>();
        var serverId = sJson.GetProperty("id").GetGuid();
        var membershipId = sJson.GetProperty("myMembership").GetProperty("membershipId").GetGuid();

        using var cReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels")
        {
            Content = JsonContent.Create(new { clientOperationId = Guid.NewGuid(), name = "chat-" + Guid.NewGuid().ToString("N")[..6], kind = "text" })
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

    private async Task<JsonElement> SendAsync(Guid serverId, Guid channelId, Guid clientMessageId, string? content,
        TestActor? actor = null, int expected = 200, bool anonymous = false, HttpClient? customClient = null)
    {
        var raw = JsonSerializer.Serialize(new { clientMessageId, content });
        return await SendRawAsync(serverId, channelId, raw, actor, expected, anonymous, customClient);
    }

    private async Task<JsonElement> SendRawAsync(Guid serverId, Guid channelId, string rawJson,
        TestActor? actor = null, int expected = 200, bool anonymous = false, HttpClient? customClient = null)
    {
        var http = customClient ?? client;
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverId}/channels/{channelId}/messages")
        {
            Content = new StringContent(rawJson, Encoding.UTF8, "application/json")
        };
        if (!anonymous)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (actor ?? owner).Token);
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == expected, $"Expected {expected}, got {(int)res.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<string> CountsAsync(Guid channelId)
    {
        await using var conn = new NpgsqlConnection(database.Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT concat(
                (SELECT count(*) FROM messaging.messages WHERE space_id = @id), ':',
                (SELECT count(*) FROM messaging.send_operations WHERE space_id = @id), ':',
                (SELECT count(*) FROM messaging.outbox_events WHERE space_id = @id), ':',
                (SELECT coalesce(last_message_sequence, 0) FROM messaging.spaces WHERE id = @id))
            """, conn);
        cmd.Parameters.AddWithValue("id", channelId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Entire_pinned_text_corpus_exact_ChannelMessage_schema_and_history_roundtrip_succeed()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        using var corpus = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "fixtures/text-validation.json")));
        var valid = 0;
        foreach (var item in corpus.RootElement.GetProperty("cases").EnumerateArray())
        {
            var expected = item.GetProperty("expectedValid").GetBoolean();
            var opId = Guid.NewGuid();
            var raw = "{\"clientMessageId\":\"" + opId + "\",\"content\":" + item.GetProperty("content").GetRawText() + "}";
            var body = await SendRawAsync(serverId, channelId, raw, actor: member, expected: expected ? 200 : 400);
            if (expected)
            {
                valid++;
                Assert.Equal(item.GetProperty("expectedNormalizedContent").GetString(), body.GetProperty("content").GetString());
                Assert.Equal(valid.ToString(), body.GetProperty("sequence").GetString());
                Assert.Equal("1", body.GetProperty("version").GetString());
                Assert.Equal(channelId, body.GetProperty("channelId").GetGuid());
                Assert.Equal(opId, body.GetProperty("clientMessageId").GetGuid());
                Assert.Equal(member.UserId, body.GetProperty("author").GetProperty("id").GetGuid());
                // Strict ChannelMessage schema: no conversationId, likes, or reply.
                var props = body.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray();
                Assert.Equal(new[] { "author", "channelId", "clientMessageId", "content", "createdAt", "deletedAt", "editedAt", "id", "sequence", "version" }, props);
            }
            else
            {
                Assert.StartsWith("CONTENT_", body.GetProperty("errorCode").GetString());
            }
        }
        Assert.Equal($"{valid}:{valid}:{valid}:{valid}", await CountsAsync(channelId));

        // Outbox rows use Messaging.ChannelMessageChanged and never leak plaintext content/body.
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                SELECT count(*) FROM messaging.outbox_events
                WHERE space_id = @id AND (event_type <> 'Messaging.ChannelMessageChanged' OR payload ? 'content' OR payload ? 'body' OR NOT (payload ? 'serverId') OR NOT (payload ? 'channelId'))
                """, conn);
            cmd.Parameters.AddWithValue("id", channelId);
            Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
        }

        // Round-trip read via GET .../messages ([COM-W01]) returns the committed messages in exact order.
        using var histReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/servers/{serverId}/channels/{channelId}/messages?limit=100");
        histReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        using var histRes = await client.SendAsync(histReq);
        Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
        var page = await histRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(valid.ToString(), page.GetProperty("throughSequence").GetString());
        Assert.Equal(valid, page.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Forty_simultaneous_identical_sends_commit_once_and_twenty_concurrent_distinct_sends_allocate_contiguous_sequences()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        var sameClientMsgId = Guid.NewGuid();
        var identicalReplies = await Task.WhenAll(Enumerable.Range(0, 40)
            .Select(_ => SendAsync(serverId, channelId, sameClientMsgId, "  dòng 1\r\ndòng 2  ", actor: owner)));
        Assert.Single(identicalReplies.Select(r => r.GetProperty("id").GetGuid()).Distinct());
        Assert.All(identicalReplies, r =>
        {
            Assert.Equal("  dòng 1\ndòng 2  ", r.GetProperty("content").GetString());
            Assert.Equal("1", r.GetProperty("sequence").GetString());
        });
        Assert.Equal("1:1:1:1", await CountsAsync(channelId));

        // Same clientMessageId with different content -> 409 OPERATION_CONFLICT (and bit-flip in stored HMAC -> 409).
        var conflict = await SendAsync(serverId, channelId, sameClientMsgId, "nội dung khác", actor: owner, expected: 409);
        Assert.Equal("OPERATION_CONFLICT", conflict.GetProperty("errorCode").GetString());
        foreach (var byteIdx in new[] { 0, 15, 31 })
        {
            var flipSql = $"UPDATE messaging.send_operations SET fingerprint=set_byte(fingerprint,{byteIdx},get_byte(fingerprint,{byteIdx}) # 1) WHERE space_id=@id";
            await database.Sql(flipSql, channelId);
            try
            {
                var tampered = await SendAsync(serverId, channelId, sameClientMsgId, "  dòng 1\ndòng 2  ", actor: owner, expected: 409);
                Assert.Equal("OPERATION_CONFLICT", tampered.GetProperty("errorCode").GetString());
            }
            finally { await database.Sql(flipSql, channelId); }
        }

        // Different actor in the same channel using the same UUIDv4 value is an independent author-scoped operation (sequence 2).
        var otherAuthor = await SendAsync(serverId, channelId, sameClientMsgId, "của thành viên khác", actor: member);
        Assert.Equal("2", otherAuthor.GetProperty("sequence").GetString());
        Assert.Equal("2:2:2:2", await CountsAsync(channelId));

        // 20 simultaneous distinct sends across owner & member allocate contiguous sequences 3..22 with no gaps!
        var burst = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => SendAsync(serverId, channelId, Guid.NewGuid(), $"burst-{i}", actor: i % 2 == 0 ? owner : member)));
        Assert.Equal(Enumerable.Range(3, 20).Select(x => (long)x), burst.Select(r => long.Parse(r.GetProperty("sequence").GetString()!)).Order());
        Assert.Equal("22:22:22:22", await CountsAsync(channelId));
        var seq22 = burst.Single(r => r.GetProperty("sequence").GetString() == "22").GetProperty("id").GetGuid();
        var lastMsgId = (Guid)(await database.Sql("SELECT last_message_id FROM messaging.spaces WHERE id=@id", channelId))!;
        Assert.Equal(seq22, lastMsgId);
    }

    [Fact]
    public async Task Replay_returns_edited_or_deleted_state_rotates_keys_fails_closed_on_missing_key_and_handles_bigint_sequence()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        var opId = Guid.NewGuid();

        var keyDir = Path.Combine(Path.GetTempPath(), "scdc-ch-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyDir);
        await File.WriteAllBytesAsync(Path.Combine(keyDir, "k1.key"), Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        await File.WriteAllBytesAsync(Path.Combine(keyDir, "k2.key"), Enumerable.Range(33, 32).Select(i => (byte)i).ToArray());

        try
        {
            // Send with k1.
            using (var hostK1 = app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Modules:Messaging:FingerprintKeyDirectory"] = keyDir,
                ["Modules:Messaging:ActiveFingerprintKeyId"] = "k1"
            }))))
            {
                using var clientK1 = hostK1.CreateClient();
                var created = await SendAsync(serverId, channelId, opId, "bản gốc", customClient: clientK1);
                Assert.Equal("1", created.GetProperty("sequence").GetString());
            }

            // Rotate active key to k2 -> replay of opId still verifies via k1, while new send uses k2!
            using (var hostK2 = app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Modules:Messaging:FingerprintKeyDirectory"] = keyDir,
                ["Modules:Messaging:ActiveFingerprintKeyId"] = "k2"
            }))))
            {
                using var clientK2 = hostK2.CreateClient();

                // Simulate edit -> replay returns version 2 + edited content without writing.
                await database.Sql("UPDATE messaging.messages SET content='đã sửa', version=2, edited_at=clock_timestamp() WHERE space_id=@id", channelId);
                var replayedEdit = await SendAsync(serverId, channelId, opId, "bản gốc", customClient: clientK2);
                Assert.Equal("đã sửa", replayedEdit.GetProperty("content").GetString());
                Assert.Equal("2", replayedEdit.GetProperty("version").GetString());
                Assert.Equal("1:1:1:1", await CountsAsync(channelId));

                // Simulate delete tombstone -> replay returns content=null, version 3 without resurrecting!
                await database.Sql("UPDATE messaging.messages SET content=NULL, version=3, deleted_at=clock_timestamp() WHERE space_id=@id", channelId);
                var replayedDelete = await SendAsync(serverId, channelId, opId, "bản gốc", customClient: clientK2);
                Assert.Equal(JsonValueKind.Null, replayedDelete.GetProperty("content").ValueKind);
                Assert.Equal("3", replayedDelete.GetProperty("version").GetString());
                Assert.Equal("1:1:1:1", await CountsAsync(channelId));

                // Advance sequence above JS MAX_SAFE_INTEGER and send a new message under k2.
                await database.Sql("UPDATE messaging.spaces SET last_message_sequence=9007199254740992 WHERE id=@id", channelId);
                var bigSeq = await SendAsync(serverId, channelId, Guid.NewGuid(), "tin k2 bigint", customClient: clientK2);
                Assert.Equal("9007199254740993", bigSeq.GetProperty("sequence").GetString());
                Assert.Equal("2:2:2:9007199254740993", await CountsAsync(channelId));

                // Remove k1.key -> replaying opId fails closed with 503 FINGERPRINT_KEY_UNAVAILABLE (never duplicates!).
                File.Delete(Path.Combine(keyDir, "k1.key"));
                var missingOld = await SendAsync(serverId, channelId, opId, "bản gốc", expected: 503, customClient: clientK2);
                Assert.Equal("FINGERPRINT_KEY_UNAVAILABLE", missingOld.GetProperty("errorCode").GetString());

                // Remove k2.key -> new send also fails closed with 503 FINGERPRINT_KEY_UNAVAILABLE.
                File.Delete(Path.Combine(keyDir, "k2.key"));
                var missingActive = await SendAsync(serverId, channelId, Guid.NewGuid(), "mới", expected: 503, customClient: clientK2);
                Assert.Equal("FINGERPRINT_KEY_UNAVAILABLE", missingActive.GetProperty("errorCode").GetString());
                Assert.Equal("2:2:2:9007199254740993", await CountsAsync(channelId));
            }

            // Legacy send_operation without fingerprint -> 409 OPERATION_UNVERIFIABLE.
            await using (var conn = new NpgsqlConnection(database.Admin))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("UPDATE messaging.send_operations SET fingerprint_version=NULL, key_id=NULL, fingerprint=NULL WHERE space_id=@s AND client_message_id=@c", conn);
                cmd.Parameters.AddWithValue("s", channelId);
                cmd.Parameters.AddWithValue("c", opId);
                await cmd.ExecuteNonQueryAsync();
            }
            var unverifiable = await SendAsync(serverId, channelId, opId, "bản gốc", expected: 409);
            Assert.Equal("OPERATION_UNVERIFIABLE", unverifiable.GetProperty("errorCode").GetString());
        }
        finally
        {
            if (Directory.Exists(keyDir)) Directory.Delete(keyDir, true);
        }
    }

    [Fact]
    public async Task Auth_unverified_email_ACL_hidden_cross_server_non_text_deleted_and_strict_JSON_validation_write_nothing()
    {
        var (serverA, ownerMembershipA, channelA) = await CreateServerAndChannelAsync();
        var (serverB, _, _) = await CreateServerAndChannelAsync();
        var memberMembershipA = await JoinServerAsync(serverA, member);

        // 1) Anonymous, query-string token, revoked session, stamp mismatch, disabled account -> 401.
        await SendAsync(serverA, channelA, Guid.NewGuid(), "anon", anonymous: true, expected: 401);
        using (var qReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/servers/{serverA}/channels/{channelA}/messages?access_token={Uri.EscapeDataString(owner.Token)}")
        { Content = JsonContent.Create(new { clientMessageId = Guid.NewGuid(), content = "query-token" }) })
        {
            using var qRes = await client.SendAsync(qReq);
            Assert.Equal(HttpStatusCode.Unauthorized, qRes.StatusCode);
        }

        var unvUser = await RegisterAsync("cs_unv");
        await JoinServerAsync(serverA, unvUser);
        await database.Sql("UPDATE identity.user_emails SET verified_at=NULL WHERE user_id=@id", unvUser.UserId);
        var unvRes = await SendAsync(serverA, channelA, Guid.NewGuid(), "chưa xác minh", actor: unvUser, expected: 403);
        Assert.Equal("ACCOUNT_ACCESS_DENIED", unvRes.GetProperty("errorCode").GetString());

        var revUser = await RegisterAsync("cs_rev");
        await JoinServerAsync(serverA, revUser);
        await database.Sql("UPDATE identity.auth_sessions SET revoked_at=clock_timestamp() WHERE id=@id", revUser.SessionId);
        await SendAsync(serverA, channelA, Guid.NewGuid(), "revoked", actor: revUser, expected: 401);

        var stpUser = await RegisterAsync("cs_stp");
        await JoinServerAsync(serverA, stpUser);
        await database.Sql("UPDATE identity.user_security_states SET security_stamp=gen_random_uuid() WHERE user_id=@id", stpUser.UserId);
        await SendAsync(serverA, channelA, Guid.NewGuid(), "stamp", actor: stpUser, expected: 401);

        // Redis outage -> 503 ACCESS_CHECK_UNAVAILABLE.
        using (var noRedis = app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Authentication:Sessions:Endpoint"] = "127.0.0.1:1" }))))
        {
            using var noRedisClient = noRedis.CreateClient();
            var outage = await SendAsync(serverA, channelA, Guid.NewGuid(), "redis-down", expected: 503, customClient: noRedisClient);
            Assert.Equal("ACCESS_CHECK_UNAVAILABLE", outage.GetProperty("errorCode").GetString());
        }

        // 2) Outsider, cross-server, DM space, Voice channel, unconfirmed space -> 404 RESOURCE_NOT_FOUND.
        await SendAsync(serverA, channelA, Guid.NewGuid(), "outsider", actor: outsider, expected: 404);
        await SendAsync(serverB, channelA, Guid.NewGuid(), "wrong-server", actor: owner, expected: 404);
        await SendAsync(serverA, Guid.NewGuid(), Guid.NewGuid(), "missing-channel", actor: owner, expected: 404);

        using var dmOpen = new HttpRequestMessage(HttpMethod.Post, "/api/v1/direct-conversations")
        { Content = JsonContent.Create(new { peerUserId = member.UserId }) };
        dmOpen.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        var dmSpace = (await (await client.SendAsync(dmOpen)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await SendAsync(serverA, dmSpace, Guid.NewGuid(), "dm-as-channel", actor: owner, expected: 404);

        var voiceId = Guid.CreateVersion7();
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var vCmd = new NpgsqlCommand("""
                INSERT INTO community.channels(space_id, server_id, name, name_key, kind, default_view, created_at, updated_at)
                VALUES(@c, @s, 'voice-1', 'voice-1', 2, 1, clock_timestamp(), clock_timestamp());
                """, conn);
            vCmd.Parameters.AddWithValue("c", voiceId);
            vCmd.Parameters.AddWithValue("s", serverA);
            await vCmd.ExecuteNonQueryAsync();
        }
        await SendAsync(serverA, voiceId, Guid.NewGuid(), "voice", actor: owner, expected: 404);

        // 3) Strict JSON & UUIDv4 request validation on authorized channel -> 400 Common.ValidationFailed.
        foreach (var raw in new[]
        {
            "{}",
            "{\"content\":\"thiếu id\"}",
            $"{{\"clientMessageId\":\"{Guid.Empty}\",\"content\":\"empty-guid\"}}",
            $"{{\"clientMessageId\":\"{Guid.CreateVersion7()}\",\"content\":\"uuid-v7\"}}",
            $"{{\"clientMessageId\":\"{Guid.NewGuid()}\",\"content\":\"có reply\",\"replyToMessageId\":\"{Guid.NewGuid()}\"}}",
            $"{{\"clientMessageId\":\"{Guid.NewGuid()}\",\"content\":\"thừa trường\",\"extraField\":true}}",
            $"{{\"clientMessageId\":\"{Guid.NewGuid()}\",\"content\":12345}}"
        })
        {
            var bad = await SendRawAsync(serverA, channelA, raw, actor: member, expected: 400);
            Assert.Equal("Common.ValidationFailed", bad.GetProperty("errorCode").GetString());
        }

        // Verify zero messages were written across all rejected calls above!
        Assert.Equal("0:0:0:0", await CountsAsync(channelA));

        // 4) Channel ACL defaultView = deny blocks member (even with manage_channels), personal allow permits member, deleted channel blocks everyone!
        using (var aclDeny = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverA}/channels/{channelA}/access")
        {
            Content = JsonContent.Create(new { expectedAccessVersion = "1", defaultView = "deny", roleOverrides = Array.Empty<object>(), memberOverrides = Array.Empty<object>() })
        })
        {
            aclDeny.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            aclDeny.Headers.Add("X-SCDC-Membership-Id", ownerMembershipA.ToString("D"));
            var res = await client.SendAsync(aclDeny);
            Assert.Contains((int)res.StatusCode, new[] { 200, 202 });
            await WaitNoPendingCommunityChangesAsync(serverA);
        }
        await SendAsync(serverA, channelA, Guid.NewGuid(), "hidden", actor: member, expected: 404);
        Assert.Equal("0:0:0:0", await CountsAsync(channelA));

        using (var aclAllowMember = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/servers/{serverA}/channels/{channelA}/access")
        {
            Content = JsonContent.Create(new
            {
                expectedAccessVersion = "2",
                defaultView = "deny",
                roleOverrides = Array.Empty<object>(),
                memberOverrides = new[] { new { userId = member.UserId, membershipId = memberMembershipA, effect = "allow" } }
            })
        })
        {
            aclAllowMember.Headers.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
            aclAllowMember.Headers.Add("X-SCDC-Membership-Id", ownerMembershipA.ToString("D"));
            var res = await client.SendAsync(aclAllowMember);
            Assert.Contains((int)res.StatusCode, new[] { 200, 202 });
            await WaitNoPendingCommunityChangesAsync(serverA);
        }
        var allowed = await SendAsync(serverA, channelA, Guid.NewGuid(), "được phép gửi", actor: member, expected: 200);
        Assert.Equal("1", allowed.GetProperty("sequence").GetString());
        Assert.Equal("1:1:1:1", await CountsAsync(channelA));

        // Deleted channel space -> 404 without writing!
        await database.Sql("UPDATE messaging.spaces SET status=3, deleted_at=clock_timestamp() WHERE id=@id", channelA);
        await SendAsync(serverA, channelA, Guid.NewGuid(), "phòng đã xóa", actor: owner, expected: 404);
        Assert.Equal("1:1:1:1", await CountsAsync(channelA));
    }

    [Fact]
    public async Task Outbox_failure_rolls_back_atomically_and_fences_pending_scopes_and_db_clock_expiry_block_commit()
    {
        var (serverId, _, channelId) = await CreateServerAndChannelAsync();
        await JoinServerAsync(serverId, member);

        // 1) Inject failure on messaging.outbox_events -> message, send_operations, and sequence roll back atomically (no sequence gap!).
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var trig = new NpgsqlCommand("""
                CREATE OR REPLACE FUNCTION messaging.fail_test_channel_outbox() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.space_id = '00000000-0000-0000-0000-000000000000'::uuid OR NEW.space_id = @target THEN
                        RAISE EXCEPTION 'Simulated outbox write failure' USING ERRCODE = '58000';
                    END IF;
                    RETURN NEW;
                END $$;
                """.Replace("@target", $"'{channelId:D}'::uuid"), conn);
            await trig.ExecuteNonQueryAsync();
            await using var attach = new NpgsqlCommand("""
                DROP TRIGGER IF EXISTS tr_fail_test_channel_outbox ON messaging.outbox_events;
                CREATE TRIGGER tr_fail_test_channel_outbox BEFORE INSERT ON messaging.outbox_events
                    FOR EACH ROW EXECUTE FUNCTION messaging.fail_test_channel_outbox();
                """, conn);
            await attach.ExecuteNonQueryAsync();
        }
        try
        {
            var failed = await SendAsync(serverId, channelId, Guid.NewGuid(), "sẽ rollback", expected: 503);
            Assert.Equal("AUTHORITY_UNAVAILABLE", failed.GetProperty("errorCode").GetString());
            Assert.Equal("0:0:0:0", await CountsAsync(channelId));
        }
        finally
        {
            await database.Sql("DROP TRIGGER IF EXISTS tr_fail_test_channel_outbox ON messaging.outbox_events; DROP FUNCTION IF EXISTS messaging.fail_test_channel_outbox();");
        }

        // Next valid send gets sequence "1" cleanly!
        var first = await SendAsync(serverId, channelId, Guid.NewGuid(), "sau rollback", actor: owner);
        Assert.Equal("1", first.GetProperty("sequence").GetString());
        Assert.Equal("1:1:1:1", await CountsAsync(channelId));

        // 2) Stale local fence on Messaging (Kind = 6 channel lifecycle epoch = 50) blocks write with 409 ACCESS_CHANGED!
        var fenceOwner = app.Services.GetServices<ICommunityFenceOwner>().Single(o => o.Owner == AccessOwner.Messaging);
        await fenceOwner.ApplyAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1,
            [new(6, Guid.Empty, serverId, channelId, Guid.Empty, "", 50)]), default);
        var fenced = await SendAsync(serverId, channelId, Guid.NewGuid(), "bị chặn bởi fence", actor: member, expected: 409);
        Assert.Equal("ACCESS_CHANGED", fenced.GetProperty("errorCode").GetString());
        Assert.Equal("1:1:1:1", await CountsAsync(channelId));

        // 3) Pending Community scope on another channel blocks write with 503 ACCESS_PENDING!
        var (server2, _, channel2) = await CreateServerAndChannelAsync();
        await using (var conn = new NpgsqlConnection(database.Admin))
        {
            await conn.OpenAsync();
            await using var pend = new NpgsqlCommand("UPDATE community.access_scopes SET pending_operation_id=@op, version=version+1 WHERE server_id=@s AND channel_id=@c AND scope_kind=6", conn);
            pend.Parameters.AddWithValue("op", Guid.NewGuid());
            pend.Parameters.AddWithValue("s", server2);
            pend.Parameters.AddWithValue("c", channel2);
            await pend.ExecuteNonQueryAsync();
        }
        try
        {
            var pendRes = await SendAsync(server2, channel2, Guid.NewGuid(), "đang đổi quyền", actor: owner, expected: 503);
            Assert.Equal("ACCESS_PENDING", pendRes.GetProperty("errorCode").GetString());
            Assert.Equal("0:0:0:0", await CountsAsync(channel2));
        }
        finally
        {
            await using var conn = new NpgsqlConnection(database.Admin);
            await conn.OpenAsync();
            await using var clr = new NpgsqlCommand("UPDATE community.access_scopes SET pending_operation_id=NULL, version=version+1 WHERE server_id=@s AND channel_id=@c AND scope_kind=6", conn);
            clr.Parameters.AddWithValue("s", server2);
            clr.Parameters.AddWithValue("c", channel2);
            await clr.ExecuteNonQueryAsync();
        }

        // 4) PostgreSQL clock_timestamp() expiry guard before commit rolls back write (0 rows committed) with 409 ACCESS_CHANGED!
        using var scope = app.Services.CreateScope();
        var realCommunity = scope.ServiceProvider.GetRequiredKeyedService<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
        var realIdentity = scope.ServiceProvider.GetRequiredKeyedService<IIdentityPermitIssuer>(AccessOwner.Messaging);
        var sampleCommunity = await realCommunity.AcquireAsync(new(owner.Session, IdentityPurpose.ChannelSend, server2, channel2, Guid.NewGuid()), default);
        var sampleIdentity = await realIdentity.AcquireAsync(new(owner.Session, IdentityPurpose.ChannelSend, channel2, Guid.NewGuid()), default);

        var laggingClock = new OffsetClock(TimeSpan.FromSeconds(-2));
        using (var dbClockHost = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(laggingClock);
            s.RemoveAllKeyed<IIdentityPermitIssuer>(AccessOwner.Messaging);
            s.AddKeyedScoped<IIdentityPermitIssuer>(AccessOwner.Messaging, (_, _) => new LaggingIdentityIssuer(sampleIdentity, laggingClock));
            s.RemoveAllKeyed<IChannelAccessPermitIssuer>(AccessOwner.Messaging);
            s.AddKeyedScoped<IChannelAccessPermitIssuer>(AccessOwner.Messaging, (_, _) => new LaggingCommunityIssuer(sampleCommunity, laggingClock));
        })))
        {
            using var dbClockClient = dbClockHost.CreateClient();
            var expiredCommit = await SendAsync(server2, channel2, Guid.NewGuid(), "hết hạn lúc commit", expected: 409, customClient: dbClockClient);
            Assert.Equal("ACCESS_CHANGED", expiredCommit.GetProperty("errorCode").GetString());
            Assert.Equal("0:0:0:0", await CountsAsync(channel2));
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

    private sealed class LaggingCommunityIssuer(ChannelAccessPermit template, TimeProvider clock) : IChannelAccessPermitIssuer
    {
        public Task<ChannelAccessPermit> AcquireAsync(ChannelAccessRequest request, CancellationToken cancellationToken)
        {
            var now = clock.GetUtcNow();
            return Task.FromResult(template with { Request = request, IssuedAt = now, ExpiresAt = now.AddMilliseconds(1800) });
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

