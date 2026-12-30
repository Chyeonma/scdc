using SCDC.Contracts.Identity;
using SCDC.Media.Api;
using SCDC.Media.Domain;
using SCDC.Media.Infrastructure;

namespace SCDC.Media.Tests;

public sealed class CloudParticipationTests
{
    [Fact]
    public void Provider_observations_keep_a_direct_Cloud_connection_alive_after_initial_grace()
    {
        var clock = new TestClock(); var monitor = new ParticipationMonitor(clock);
        var call = Guid.NewGuid(); var instance = Guid.NewGuid(); var start = clock.GetUtcNow();
        Assert.False(monitor.Expired(call, instance, false, start));
        clock.Advance(29); Assert.False(monitor.Expired(call, instance, false, start));
        Assert.False(monitor.Expired(call, instance, true, start));
        clock.Advance(29); Assert.False(monitor.Expired(call, instance, true, start));
        clock.Advance(29); Assert.False(monitor.Expired(call, instance, false, start));
        clock.Advance(2); Assert.True(monitor.Expired(call, instance, false, start));
    }

    [Fact]
    public void A_client_that_never_joins_Cloud_expires_and_cannot_borrow_another_tabs_presence()
    {
        var clock = new TestClock(); var monitor = new ParticipationMonitor(clock);
        var call = Guid.NewGuid(); var instance = Guid.NewGuid(); var start = clock.GetUtcNow();
        clock.Advance(31);
        Assert.False(monitor.Expired(call, Guid.NewGuid(), true, start));
        Assert.True(monitor.Expired(call, instance, false, start));
        monitor.Forget(call);
        Assert.True(monitor.Expired(call, instance, false, start));
    }

    [Theory]
    [InlineData(false, false, 401)]
    [InlineData(true, true, 503)]
    public async Task Redis_denial_and_unavailability_fail_closed_without_http_fallback(bool allowed, bool unavailable, int status)
    {
        var reader = new Sessions(allowed, unavailable);
        var authority = new IdentityAuthority(reader, null!);
        var actor = new MediaActor(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(Guid.NewGuid(), "user", "User"), DateTimeOffset.UtcNow.AddMinutes(1));
        var error = await Assert.ThrowsAsync<MediaProblem>(() => authority.CheckAsync(actor, default));
        Assert.Equal(status, error.Status);
        Assert.Equal(new(actor.UserId, actor.SessionId, actor.SecurityStamp, actor.ExpiresAt), reader.Actor);
        Assert.True(reader.RequiredVerifiedEmail);
    }

    [Fact]
    public async Task A_pending_Identity_change_is_distinct_from_an_expired_session_or_Redis_outage()
    {
        var reader = new Sessions(true, true, "ACCESS_PENDING");
        var authority = new IdentityAuthority(reader, null!);
        var actor = new MediaActor(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(Guid.NewGuid(), "u", "U"), DateTimeOffset.UtcNow.AddMinutes(1));
        var error = await Assert.ThrowsAsync<MediaProblem>(() => authority.CheckAsync(actor, default));
        Assert.Equal(409, error.Status);
        Assert.Equal("Media.AccessPending", error.Code);
    }

    private sealed class Sessions(bool allowed, bool unavailable, string code = "ACCESS_CHECK_UNAVAILABLE") : IAuthenticatedSessionReader
    {
        public AuthenticatedSession? Actor;
        public bool RequiredVerifiedEmail;
        public Task<SessionAccess> ReadAsync(AuthenticatedSession actor, CancellationToken ct, bool requireVerifiedEmail = true)
        {
            Actor = actor; RequiredVerifiedEmail = requireVerifiedEmail;
            return unavailable ? throw new AccessCheckException(code) : Task.FromResult(new SessionAccess(allowed));
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }
}
