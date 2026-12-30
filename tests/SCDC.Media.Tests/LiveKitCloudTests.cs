using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using SCDC.Media.Domain;
using SCDC.Media.Infrastructure;

namespace SCDC.Media.Tests;

public sealed class LiveKitCloudTests
{
    private static LiveKitCloudOptions Options(string url = "wss://scdc-test.livekit.cloud") => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["LIVEKIT_URL"] = url, ["LiveKit:ApiKey"] = "test-key",
            ["LiveKit:ApiSecret"] = "test-secret-at-least-thirty-two-characters" }).Build());

    private static (CallRecord Call, MediaActor Actor) Active()
    {
        var now = DateTimeOffset.UtcNow;
        var actor = new MediaActor(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(Guid.NewGuid(), "a", "A"), now.AddMinutes(5));
        return (new(Guid.CreateVersion7(), actor.UserId, Guid.NewGuid(), actor.SessionId, actor.InstanceId,
            Guid.NewGuid(), Guid.NewGuid(), "A", "B", "active", null, 2, "scdc-unit-test", now, now.AddSeconds(30), false, now), actor);
    }

    [Theory]
    [InlineData("ws://scdc-test.livekit.cloud")]
    [InlineData("wss://localhost")]
    [InlineData("wss://scdc-test.livekit.cloud.evil.test")]
    [InlineData("wss://scdc-test.livekit.cloud/rtc")]
    [InlineData("wss://scdc-test.livekit.cloud?token=secret")]
    [InlineData("wss://user:secret@scdc-test.livekit.cloud")]
    public void Rejects_non_project_or_credential_bearing_endpoints(string url) => Assert.Throws<InvalidOperationException>(() => Options(url));

    [Fact]
    public void Cloud_has_https_admin_endpoint_and_wss_browser_endpoint()
    {
        var options = Options();
        Assert.Equal("https://scdc-test.livekit.cloud/", options.ApiUrl.AbsoluteUri);
        Assert.Equal("wss://scdc-test.livekit.cloud", options.ServerUrl);
    }

    [Fact]
    public async Task Cleanup_revokes_both_identities_before_deleting_room_even_when_participant_left()
    {
        var handler = new FakeCloud(method => method == "RemoveParticipant" ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        var now = DateTimeOffset.UtcNow;
        var provider = new LiveKitProvider(new HttpClient(handler), Options(), new FixedClock(now));
        var (call, _) = Active();
        await provider.DeleteAsync(call, default);
        Assert.Equal(new[] { "RemoveParticipant", "RemoveParticipant", "DeleteRoom" }, handler.Calls.Select(c => c.Method));
        Assert.Equal(new[] { LiveKitProvider.Identity(call.Id, call.CallerId, call.CallerInstanceId),
            LiveKitProvider.Identity(call.Id, call.PeerId, call.PeerInstanceId!.Value) },
            handler.Calls.Take(2).Select(c => c.Body.GetProperty("identity").GetString()));
        foreach (var request in handler.Calls.Take(2))
        {
            Assert.True(request.Video.GetProperty("roomAdmin").GetBoolean());
            Assert.Equal(call.RoomName, request.Video.GetProperty("room").GetString());
            Assert.Equal(now.AddSeconds(5).ToUnixTimeSeconds(), request.Body.GetProperty("revoke_token_ts").GetInt64());
        }
    }

    [Fact]
    public async Task Cloud_refusal_is_not_silently_reported_as_cleanup_success()
    {
        var handler = new FakeCloud(_ => HttpStatusCode.Forbidden);
        var provider = new LiveKitProvider(new HttpClient(handler), Options(), TimeProvider.System);
        var error = await Assert.ThrowsAsync<MediaProblem>(() => provider.DeleteAsync(Active().Call, default));
        Assert.Equal("Media.ProviderUnavailable", error.Code);
        Assert.Single(handler.Calls);
        Assert.DoesNotContain("private-upstream-detail", error.Message);
    }

    [Fact]
    public async Task Observations_use_room_admin_and_do_not_trust_client_reports()
    {
        var handler = new FakeCloud(_ => HttpStatusCode.OK, "{\"participants\":[{\"identity\":\"first\"},{\"identity\":\"second\"}]}");
        var provider = new LiveKitProvider(new HttpClient(handler), Options(), TimeProvider.System);
        Assert.True((await provider.ParticipantsAsync(Active().Call, default)).SetEquals(new[] { "first", "second" }));
        Assert.Equal("ListParticipants", handler.Calls.Single().Method);
        Assert.True(handler.Calls.Single().Video.GetProperty("roomAdmin").GetBoolean());
    }

    [Fact]
    public void Participant_grants_are_limited_to_camera_and_microphone_and_expire_with_identity_session()
    {
        var (call, actor) = Active(); actor = actor with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(20) };
        var provider = new LiveKitProvider(new HttpClient(), Options(), TimeProvider.System);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(provider.Token(call, actor));
        using var document = JsonDocument.Parse(jwt.Payload.SerializeToJson());
        var video = document.RootElement.GetProperty("video");
        Assert.Equal(new[] { "microphone", "camera" }, video.GetProperty("canPublishSources").EnumerateArray().Select(e => e.GetString()));
        Assert.False(video.GetProperty("canPublishData").GetBoolean());
        Assert.False(video.TryGetProperty("roomAdmin", out _));
        Assert.True(jwt.ValidTo <= actor.ExpiresAt.UtcDateTime);
        Assert.DoesNotContain(actor.SecurityStamp.ToString(), jwt.Payload.SerializeToJson());
    }

    [Fact]
    public async Task Group_room_supports_ten_and_a_single_departure_does_not_delete_the_room()
    {
        var handler = new FakeCloud(_ => HttpStatusCode.OK);
        var provider = new LiveKitProvider(new HttpClient(handler), Options(), TimeProvider.System);
        var (direct, actor) = Active();
        var group = direct with { GroupId = Guid.NewGuid() };
        await provider.CreateAsync(direct, default);
        await provider.CreateAsync(group, default);
        await provider.RemoveAsync(group, actor.UserId, actor.InstanceId, default);
        Assert.Equal(new[] { "CreateRoom", "CreateRoom", "RemoveParticipant" }, handler.Calls.Select(c => c.Method));
        Assert.Equal(2, handler.Calls[0].Body.GetProperty("max_participants").GetInt32());
        Assert.Equal(10, handler.Calls[1].Body.GetProperty("max_participants").GetInt32());
        Assert.Equal(LiveKitProvider.Identity(group.Id, actor.UserId, actor.InstanceId),
            handler.Calls[2].Body.GetProperty("identity").GetString());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeCloud(Func<string, HttpStatusCode> status, string payload = "{}") : HttpMessageHandler
    {
        public List<(string Method, JsonElement Body, JsonElement Video)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Equal("scdc-test.livekit.cloud", request.RequestUri.Host);
            var method = request.RequestUri.Segments.Last();
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var jwt = new JwtSecurityTokenHandler().ReadJwtToken(request.Headers.Authorization!.Parameter);
            using var grant = JsonDocument.Parse(jwt.Payload.SerializeToJson());
            Calls.Add((method, body.RootElement.Clone(), grant.RootElement.GetProperty("video").Clone()));
            return new(status(method)) { Content = new StringContent(status(method) == HttpStatusCode.OK ? payload : "private-upstream-detail", Encoding.UTF8, "application/json") };
        }
    }
}
