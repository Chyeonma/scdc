using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using SCDC.Media.Application;
using SCDC.Media.Domain;

namespace SCDC.Media.Infrastructure;

public sealed class LiveKitProvider(HttpClient client, LiveKitCloudOptions options, TimeProvider clock) : IMediaProvider
{
    private SymmetricSecurityKey Secret => new(Encoding.UTF8.GetBytes(options.ApiSecret));

    private string Sign(Dictionary<string, object> claims, DateTimeOffset expires)
    {
        var now = clock.GetUtcNow();
        if (expires <= now) throw new MediaProblem(401, "Media.SessionInvalid", "The call session has expired.");
        claims["video"] = JsonSerializer.SerializeToElement(claims["video"]);
        return new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
        {
            Issuer = options.ApiKey, Claims = claims,
            NotBefore = now.UtcDateTime.AddSeconds(-5), IssuedAt = now.UtcDateTime,
            Expires = expires.UtcDateTime, SigningCredentials = new(Secret, SecurityAlgorithms.HmacSha256)
        });
    }

    public string Token(CallRecord call, MediaActor actor) => Sign(new()
    {
        ["sub"] = Identity(call.Id, actor.UserId, actor.InstanceId), ["jti"] = Guid.NewGuid().ToString(),
        ["name"] = actor.User.DisplayName,
        ["callId"] = call.Id.ToString(), ["actorId"] = actor.UserId.ToString(),
        ["sessionId"] = actor.SessionId.ToString(), ["instanceId"] = actor.InstanceId.ToString(),
        ["video"] = new { room = call.RoomName, roomJoin = true, canSubscribe = true,
            canPublish = true, canPublishData = false, canUpdateOwnMetadata = false,
            canPublishSources = new[] { "microphone", "camera" } }
    }, new[] { clock.GetUtcNow().AddSeconds(60), actor.ExpiresAt }.Min());

    public static string Identity(Guid call, Guid user, Guid instance) => $"{call:N}-{user:N}-{instance:N}";

    // Used by grant tests; Cloud, not a local admission proxy, verifies joins in this implementation.
    public bool Validate(string token, out Guid callId, out Guid userId, out Guid sessionId, out Guid instanceId)
    {
        callId = userId = sessionId = instanceId = Guid.Empty;
        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var principal = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true, ValidIssuer = options.ApiKey, ValidateAudience = false,
                ValidateIssuerSigningKey = true, IssuerSigningKey = Secret,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ValidateLifetime = true,
                RequireExpirationTime = true, ClockSkew = TimeSpan.Zero
            }, out _);
            return Guid.TryParse(principal.FindFirst("callId")?.Value, out callId)
                && Guid.TryParse(principal.FindFirst("actorId")?.Value, out userId)
                && Guid.TryParse(principal.FindFirst("sessionId")?.Value, out sessionId)
                && Guid.TryParse(principal.FindFirst("instanceId")?.Value, out instanceId)
                && principal.FindFirst("sub")?.Value == Identity(callId, userId, instanceId);
        }
        catch (Exception error) when (error is SecurityTokenException or ArgumentException) { return false; }
    }

    public async Task CreateAsync(CallRecord call, CancellationToken ct)
    {
        using var result = await Send("CreateRoom", new { name = call.RoomName, max_participants = call.GroupId.HasValue ? 10 : 2,
            empty_timeout = 45, departure_timeout = 40 }, new { roomCreate = true }, ct);
    }

    public async Task RemoveAsync(CallRecord call, Guid user, Guid instance, CancellationToken ct)
    {
        using var removed = await Send("RemoveParticipant", new { room = call.RoomName,
            identity = Identity(call.Id, user, instance),
            revoke_token_ts = clock.GetUtcNow().AddSeconds(5).ToUnixTimeSeconds() },
            new { roomAdmin = true, room = call.RoomName }, ct, allowMissing: true);
    }

    public async Task DeleteAsync(CallRecord call, CancellationToken ct)
    {
        if (call.Members is { } members)
        {
            await Task.WhenAll(members.Where(m => m.InstanceId.HasValue && m.State != "left")
                .Select(m => RemoveAsync(call, m.UserId, m.InstanceId!.Value, ct)));
        }
        else
        {
            await RemoveAsync(call, call.CallerId, call.CallerInstanceId, ct);
            if (call.PeerInstanceId is Guid peer) await RemoveAsync(call, call.PeerId, peer, ct);
        }
        using var deleted = await Send("DeleteRoom", new { room = call.RoomName }, new { roomCreate = true }, ct, allowMissing: true);
    }

    public async Task<IReadOnlySet<string>> ParticipantsAsync(CallRecord call, CancellationToken ct)
    {
        using var result = await Send("ListParticipants", new { room = call.RoomName },
            new { roomAdmin = true, room = call.RoomName }, ct, allowMissing: true);
        return result.RootElement.TryGetProperty("participants", out var participants)
            ? participants.EnumerateArray().Select(p => p.GetProperty("identity").GetString()!)
                .ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
    }

    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try
        {
            using var result = await Send("ListRooms", new { names = new[] { "scdc-readiness-probe" } }, new { roomList = true }, ct);
            return true;
        }
        catch (MediaProblem) { return false; }
    }

    private async Task<JsonDocument> Send(string method, object body, object videoGrant, CancellationToken ct, bool allowMissing = false)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(options.ApiUrl, "twirp/livekit.RoomService/" + method))
            { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                Sign(new() { ["video"] = videoGrant }, clock.GetUtcNow().AddSeconds(30)));
            using var response = await client.SendAsync(request, ct);
            if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return JsonDocument.Parse("{}");
            if (!response.IsSuccessStatusCode) throw new MediaProblem(503, "Media.ProviderUnavailable", "LiveKit Cloud did not confirm the operation.");
            var payload = await response.Content.ReadAsStringAsync(ct);
            return JsonDocument.Parse(payload.Length == 0 ? "{}" : payload);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException)
        { throw new MediaProblem(503, "Media.ProviderUnavailable", "LiveKit Cloud is unavailable."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new MediaProblem(503, "Media.ProviderUnavailable", "LiveKit Cloud timed out."); }
    }
}
