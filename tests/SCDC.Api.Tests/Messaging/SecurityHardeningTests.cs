extern alias IdentityApi;

using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Api;
using SCDC.Messaging.Api.Realtime;
using SCDC.Messaging.Infrastructure.Security;
using SCDC.Modules.Identity.Application;
using IdentityAuthController = IdentityApi::SCDC.Identity.Api.Controllers.Identity.AuthController;
using IdentityLoginRequest = IdentityApi::SCDC.Identity.Api.Controllers.Identity.LoginRequest;
using IdentityLogoutRequest = IdentityApi::SCDC.Identity.Api.Controllers.Identity.LogoutRequest;
using IdentityRefreshRequest = IdentityApi::SCDC.Identity.Api.Controllers.Identity.RefreshRequest;

namespace SCDC.Api.Tests.Messaging;

public sealed class SecurityHardeningTests
{
    [Fact]
    public void MessageContentEncryption_roundtrips_unicode_max_utf16_and_fails_closed_on_tamper_or_wrong_key()
    {
        var tempDir = Directory.CreateTempSubdirectory("scdc-enc-test-");
        try
        {
            var key1Path = Path.Combine(tempDir.FullName, "k1.key");
            var key2Path = Path.Combine(tempDir.FullName, "k2.key");
            File.WriteAllBytes(key1Path, RandomNumberGenerator.GetBytes(32));
            File.WriteAllBytes(key2Path, RandomNumberGenerator.GetBytes(32));

            var cfg1 = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MessageContentEncryption:KeyFile"] = key1Path
            }).Build();
            var cfg2 = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MessageContentEncryption:KeyFile"] = key2Path
            }).Build();
            var cfgNone = new ConfigurationBuilder().Build();

            var enc1 = new MessageContentEncryption(cfg1);
            var enc2 = new MessageContentEncryption(cfg2);
            var disabled = new MessageContentEncryption(cfgNone);

            // Roundtrip Vietnamese + ZWJ emoji
            const string sample = "Xin chào Việt Nam 👨‍👩‍👧‍👦 — nội dung bảo mật";
            var protected1 = enc1.Protect(sample);
            var protected2 = enc1.Protect(sample);
            Assert.StartsWith(MessageContentEncryption.Prefix, protected1);
            Assert.NotEqual(protected1, protected2); // Fresh random nonce each call
            Assert.DoesNotContain("Xin chào", protected1);
            Assert.Equal(sample, enc1.Unprotect(protected1));

            // Max 2,000 3-byte UTF-8 chars fits comfortably inside ck_messages_content_length (<= 10,000)
            var maxUtf16 = new string('ệ', 2000);
            var maxProtected = enc1.Protect(maxUtf16);
            Assert.True(maxProtected.Length <= 10_000, $"Expected <= 10000, got {maxProtected.Length}");
            Assert.Equal(maxUtf16, enc1.Unprotect(maxProtected));

            // Legacy plaintext read remains compatible
            Assert.Equal("legacy plain text", enc1.Unprotect("legacy plain text"));

            // Wrong key and missing key fail closed
            Assert.Throws<AuthenticationTagMismatchException>(() => enc2.Unprotect(protected1));
            Assert.Throws<CryptographicException>(() => disabled.Unprotect(protected1));

            // Tampered ciphertext fails closed
            var raw = Convert.FromBase64String(protected1[MessageContentEncryption.Prefix.Length..]);
            raw[^1] ^= 0xFF;
            var tampered = MessageContentEncryption.Prefix + Convert.ToBase64String(raw);
            Assert.Throws<AuthenticationTagMismatchException>(() => enc1.Unprotect(tampered));
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    [Fact]
    public async Task ConversationRegistry_TryAdd_enforces_per_user_cap_and_allows_reconnect_after_remove()
    {
        var registry = new ConversationRegistry();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        var exp = DateTimeOffset.UtcNow.AddMinutes(10);
        var actorA = new AuthenticatedSession(userA, Guid.NewGuid(), Guid.NewGuid(), exp);
        var actorB = new AuthenticatedSession(userB, Guid.NewGuid(), Guid.NewGuid(), exp);

        Assert.True(registry.TryAdd(new("c1", actorA, CancellationToken.None, () => { }), maxPerUser: 2));
        Assert.True(registry.TryAdd(new("c2", actorA, CancellationToken.None, () => { }), maxPerUser: 2));
        Assert.False(registry.TryAdd(new("c3", actorA, CancellationToken.None, () => { }), maxPerUser: 2));
        Assert.Equal(2, registry.CountForUser(userA));

        // Other user is isolated from userA's cap
        Assert.True(registry.TryAdd(new("b1", actorB, CancellationToken.None, () => { }), maxPerUser: 2));

        // Disconnecting one frees a slot for userA
        await registry.RemoveAsync("c1");
        Assert.Equal(1, registry.CountForUser(userA));
        Assert.True(registry.TryAdd(new("c4", actorA, CancellationToken.None, () => { }), maxPerUser: 2));
    }

    [Fact]
    public async Task AuthController_cookie_transport_hides_refresh_token_in_body_and_handles_refresh_and_logout()
    {
        const string issuedRefresh = "refresh-token-value-at-least-20-chars-1";
        const string rotatedRefresh = "refresh-token-value-at-least-20-chars-2";
        var fakeAuth = new FakeAuthenticationService(issuedRefresh, rotatedRefresh);
        var controller = new IdentityAuthController(null!, fakeAuth, null!, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // 1. Cookie-mode login sets HttpOnly SameSite=Strict cookie and blanks refreshToken in JSON body
        controller.Request.Headers["X-SCDC-Token-Transport"] = "cookie";
        controller.Request.Headers["X-Forwarded-Proto"] = "https";
        var loginAction = await controller.Login(new IdentityLoginRequest("sang", "pw", "web"), CancellationToken.None);
        var loginOk = Assert.IsType<OkObjectResult>(loginAction.Result);
        var loginBody = Assert.IsType<AuthResponse>(loginOk.Value);
        Assert.Equal(string.Empty, loginBody.RefreshToken);
        var setCookie = string.Join(";", controller.Response.Headers.SetCookie.ToArray());
        Assert.Contains($"{IdentityAuthController.RefreshCookieName}={issuedRefresh}", setCookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/v1/auth", setCookie, StringComparison.OrdinalIgnoreCase);

        // 2. Refresh using cookie without body refreshToken succeeds and rotates cookie
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.Request.Headers["X-SCDC-Token-Transport"] = "cookie";
        controller.Request.Headers["Cookie"] = $"{IdentityAuthController.RefreshCookieName}={issuedRefresh}";
        var refreshOk = Assert.IsType<OkObjectResult>((await controller.Refresh(new IdentityRefreshRequest(), CancellationToken.None)).Result);
        var refreshBody = Assert.IsType<AuthResponse>(refreshOk.Value);
        Assert.Equal(string.Empty, refreshBody.RefreshToken);
        Assert.Equal(issuedRefresh, fakeAuth.LastRefreshToken);
        Assert.Contains(rotatedRefresh, string.Join(";", controller.Response.Headers.SetCookie.ToArray()));

        // 3. Transient 503 during refresh preserves cookie (must NOT emit expired delete cookie)
        fakeAuth.NextRefreshError = Error.ServiceUnavailable("Identity.Unavailable", "Redis temporarily down");
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.Request.Headers["X-SCDC-Token-Transport"] = "cookie";
        controller.Request.Headers["Cookie"] = $"{IdentityAuthController.RefreshCookieName}={rotatedRefresh}";
        var refresh503 = Assert.IsType<ObjectResult>((await controller.Refresh(new IdentityRefreshRequest(), CancellationToken.None)).Result);
        Assert.Equal(503, refresh503.StatusCode);
        Assert.Equal(0, controller.Response.Headers.SetCookie.Count);

        // 4. Logout using cookie clears cookie
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.Request.Headers["X-SCDC-Token-Transport"] = "cookie";
        controller.Request.Headers["Cookie"] = $"{IdentityAuthController.RefreshCookieName}={rotatedRefresh}";
        Assert.IsType<NoContentResult>(await controller.Logout(new IdentityLogoutRequest(), CancellationToken.None));
        Assert.Equal(rotatedRefresh, fakeAuth.LastLogoutToken);
        Assert.Contains($"{IdentityAuthController.RefreshCookieName}=;", string.Join(";", controller.Response.Headers.SetCookie.ToArray()));

        // 5. Legacy JSON-body login still returns refreshToken in JSON body
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var legacyOk = Assert.IsType<OkObjectResult>((await controller.Login(new IdentityLoginRequest("sang", "pw", "api"), CancellationToken.None)).Result);
        Assert.Equal(issuedRefresh, Assert.IsType<AuthResponse>(legacyOk.Value).RefreshToken);
    }

    [Fact]
    public async Task AddMessagingRateLimits_binds_late_configuration_and_keeps_default_120_limit()
    {
        var initialCfg = new ConfigurationBuilder().Build();

        // Late override to 2 writes/min must take effect even though initialCfg was empty during registration
        var lateOverrideServices = new ServiceCollection();
        lateOverrideServices.AddMessagingRateLimits(initialCfg);
        lateOverrideServices.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Modules:Messaging:RateLimits:MessageWritesPerMinute"] = "2"
        }).Build());
        using var overrideProvider = lateOverrideServices.BuildServiceProvider();
        var overrideLimiter = overrideProvider.GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;

        var ctx = CreateMessagePostContext("user-override");
        using var lease1 = await overrideLimiter.AcquireAsync(ctx);
        using var lease2 = await overrideLimiter.AcquireAsync(ctx);
        using var lease3 = await overrideLimiter.AcquireAsync(ctx);
        Assert.True(lease1.IsAcquired);
        Assert.True(lease2.IsAcquired);
        Assert.False(lease3.IsAcquired);

        // Default configuration enforces 120 writes/min
        var defaultServices = new ServiceCollection();
        defaultServices.AddMessagingRateLimits(initialCfg);
        defaultServices.AddSingleton<IConfiguration>(initialCfg);
        using var defaultProvider = defaultServices.BuildServiceProvider();
        var defaultLimiter = defaultProvider.GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;

        var defaultCtx = CreateMessagePostContext("user-default");
        for (var i = 0; i < 120; i++)
        {
            using var lease = await defaultLimiter.AcquireAsync(defaultCtx);
            Assert.True(lease.IsAcquired, $"Expected permit {i + 1}/120 to be acquired");
        }
        using var blocked = await defaultLimiter.AcquireAsync(defaultCtx);
        Assert.False(blocked.IsAcquired);
    }

    private static HttpContext CreateMessagePostContext(string subject)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/direct-conversations/0199ab12-3456-7000-8000-000000000001/messages";
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], "Test"));
        return context;
    }

    private sealed class FakeAuthenticationService(string initialRefresh, string rotatedRefresh) : IAuthenticationService
    {
        public string? LastRefreshToken { get; private set; }
        public string? LastLogoutToken { get; private set; }
        public Error? NextRefreshError { get; set; }

        private static UserAccountResponse FakeUser() => new(
            Guid.NewGuid(), "sang", "Sáng", "sang@example.test", true, "Active", null, null, "vi-VN", "Asia/Ho_Chi_Minh",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1);

        public Task<Result<AuthResponse>> LoginAsync(LoginCommand command, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success(new AuthResponse("access-1", DateTimeOffset.UtcNow.AddMinutes(15), initialRefresh, DateTimeOffset.UtcNow.AddDays(7), FakeUser())));

        public Task<Result<AuthResponse>> RefreshAsync(RefreshSessionCommand command, CancellationToken cancellationToken)
        {
            LastRefreshToken = command.RefreshToken;
            if (NextRefreshError is not null)
            {
                var err = NextRefreshError;
                NextRefreshError = null;
                return Task.FromResult(Result.Failure<AuthResponse>(err));
            }
            return Task.FromResult(Result.Success(new AuthResponse("access-2", DateTimeOffset.UtcNow.AddMinutes(15), rotatedRefresh, DateTimeOffset.UtcNow.AddDays(7), FakeUser())));
        }

        public Task<Result> LogoutAsync(LogoutCommand command, CancellationToken cancellationToken)
        {
            LastLogoutToken = command.RefreshToken;
            return Task.FromResult(Result.Success());
        }

        public Task<Result> LogoutAllAsync(Guid userId, RequestContext context, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
        public Task<Result<IReadOnlyList<SessionResponse>>> GetSessionsAsync(Guid userId, Guid currentSessionId, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success<IReadOnlyList<SessionResponse>>([]));
        public Task<Result> RevokeSessionAsync(Guid userId, Guid sessionId, RequestContext context, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
    }
}

