using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Api.Tests.Messaging;

public sealed class ChannelRealtimeAccessUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AuthorizeAsync_retries_once_on_concurrent_non_revoking_ACCESS_CHANGED_fence_and_returns_updated_epoch()
    {
        var userId = Guid.NewGuid();
        var serverId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        var actor = new AuthenticatedSession(userId, Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(10));

        var attempts = 0;
        var authority = new FakeChannelAuthority((_, _, _, _, _, _) =>
        {
            attempts++;
            return MakePermits(actor, serverId, channelId, membershipId, epoch: attempts);
        });
        var data = new FakeChannelRealtimeData
        {
            OnBegin = (_, comm) =>
            {
                if (comm.Scopes.Single(s => s.Kind == 4).Epoch < 2)
                    throw new MessagingAccessFailure(SCDC.BuildingBlocks.Application.Results.Error.Conflict("ACCESS_CHANGED", "Fence advanced"));
            },
            Space = new ChatSpace { Id = channelId, SpaceType = 3, Status = 1 }
        };

        var sut = new ChannelRealtimeAccess(data, authority, new FakeProfiles(), new FixedClock(Now));
        var result = await sut.AuthorizeAsync(actor, serverId, channelId, CancellationToken.None, membershipId);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, attempts);
        Assert.Equal(membershipId, result.Value.MembershipId);
        Assert.Equal(2L, result.Value.ChannelAccessEpoch);
    }

    [Fact]
    public async Task DeliverAsync_reads_profile_outside_transaction_and_fails_closed_when_profile_or_token_missing()
    {
        var userId = Guid.NewGuid();
        var authorId = Guid.NewGuid();
        var serverId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var expiredActor = new AuthenticatedSession(userId, Guid.NewGuid(), Guid.NewGuid(), Now);

        var data = new FakeChannelRealtimeData
        {
            Space = new ChatSpace { Id = channelId, SpaceType = 3, Status = 1 },
            Message = new TextMessage
            {
                Id = messageId,
                SpaceId = channelId,
                AuthorUserId = authorId,
                ClientMessageId = Guid.NewGuid(),
                ConversationSequence = 7,
                Version = 2,
                Content = "Xin chào",
                CreatedAt = Now.AddSeconds(-5)
            }
        };
        var authority = new FakeChannelAuthority((act, _, srv, ch, _, _) => MakePermits(act, srv, ch, membershipId, epoch: 1));
        var profiles = new FakeProfiles();
        var sut = new ChannelRealtimeAccess(data, authority, profiles, new FixedClock(Now));

        // Expired token rejected before authority/DB calls.
        var expiredRes = await sut.DeliverAsync(expiredActor, serverId, channelId, membershipId, messageId, (_, _) => Task.CompletedTask, CancellationToken.None);
        Assert.True(expiredRes.IsFailure);
        Assert.Equal("Common.Unauthorized", expiredRes.Error.Code);

        // Missing profile returns 503 AUTHORITY_UNAVAILABLE so Outbox retries without losing event.
        var activeActor = expiredActor with { AccessExpiresAt = Now.AddMinutes(5) };
        var missingProfile = await sut.DeliverAsync(activeActor, serverId, channelId, membershipId, messageId, (_, _) => Task.CompletedTask, CancellationToken.None);
        Assert.True(missingProfile.IsFailure);
        Assert.Equal("AUTHORITY_UNAVAILABLE", missingProfile.Error.Code);

        // Profile lookup must occur strictly outside active DB transactions.
        profiles.Users[authorId] = new UserSummary(authorId, "sang1", "Sáng 1");
        profiles.OnRead = () => Assert.Equal(0, data.ActiveTransactions);

        ChannelMessageResponse? delivered = null;
        var ok = await sut.DeliverAsync(activeActor, serverId, channelId, membershipId, messageId, (msg, _) =>
        {
            delivered = msg;
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.True(ok.IsSuccess);
        Assert.NotNull(delivered);
        Assert.Equal("7", delivered!.Sequence);
        Assert.Equal("2", delivered.Version);
    }

    [Fact]
    public async Task DeliverAsync_with_preloaded_cache_resolves_author_once_outside_transactions_for_multiple_subscribers()
    {
        var authorId = Guid.NewGuid();
        var serverId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var membershipId = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        var data = new FakeChannelRealtimeData
        {
            Space = new ChatSpace { Id = channelId, SpaceType = 3, Status = 1 },
            Message = new TextMessage
            {
                Id = messageId,
                SpaceId = channelId,
                AuthorUserId = authorId,
                ClientMessageId = Guid.NewGuid(),
                ConversationSequence = 12,
                Version = 1,
                Content = "Broadcast message",
                CreatedAt = Now.AddSeconds(-2)
            }
        };
        var authority = new FakeChannelAuthority((act, _, srv, ch, exp, _) =>
            MakePermits(act, srv, ch, exp ?? membershipId, epoch: 1));
        var profileReads = 0;
        var profiles = new FakeProfiles
        {
            OnRead = () =>
            {
                Assert.Equal(0, data.ActiveTransactions);
                Interlocked.Increment(ref profileReads);
            }
        };
        profiles.Users[authorId] = new UserSummary(authorId, "author1", "Author 1");

        var sut = new ChannelRealtimeAccess(data, authority, profiles, new FixedClock(Now));
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<Guid, UserSummary>();
        using var gate = new SemaphoreSlim(1, 1);

        async Task<UserSummary?> ResolveOnceAsync(Guid id, CancellationToken ct)
        {
            if (cache.TryGetValue(id, out var hit)) return hit;
            await gate.WaitAsync(ct);
            try
            {
                if (cache.TryGetValue(id, out hit)) return hit;
                var loaded = await profiles.ReadAsync([id], ct);
                if (loaded.TryGetValue(id, out var found))
                {
                    cache[id] = found;
                    return found;
                }
                return null;
            }
            finally { gate.Release(); }
        }

        var deliveredCount = 0;
        for (var i = 0; i < 5; i++)
        {
            var actor = new AuthenticatedSession(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(5));
            var res = await sut.DeliverAsync(
                actor,
                serverId,
                channelId,
                membershipId,
                messageId,
                (msg, _) =>
                {
                    Assert.Equal("Broadcast message", msg.Content);
                    Interlocked.Increment(ref deliveredCount);
                    return Task.CompletedTask;
                },
                CancellationToken.None,
                cache,
                ResolveOnceAsync);
            Assert.True(res.IsSuccess, res.Error.Code);
        }

        Assert.Equal(5, deliveredCount);
        Assert.Equal(1, profileReads);
        // First subscriber does read tx + delivery tx (2); next 4 use cached profile in 1 tx each (4) => 6 total commits.
        Assert.Equal(6, data.Commits);
    }

    [Fact]
    public async Task DisambiguateAccessChanged_maps_non_membership_drift_to_unavailable_and_real_rotation_to_ACCESS_CHANGED()
    {
        var serverId = Guid.NewGuid();
        var channelId = Guid.NewGuid();
        var oldMembershipId = Guid.NewGuid();
        var currentMembershipId = oldMembershipId;
        var actor = new AuthenticatedSession(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now.AddMinutes(5));

        var authority = new FakeChannelAuthority((act, _, srv, ch, exp, _) =>
        {
            // Simulated non-revoking transient fence or skew on expectedMembershipId while actual membershipId matches.
            if (exp is not null)
                throw new MessagingAccessFailure(SCDC.BuildingBlocks.Application.Results.Error.Conflict("ACCESS_CHANGED", "Fence or skew"));
            return MakePermits(act, srv, ch, currentMembershipId, epoch: 2);
        });
        var data = new FakeChannelRealtimeData { Space = new ChatSpace { Id = channelId, SpaceType = 3, Status = 1 } };
        var sut = new ChannelRealtimeAccess(data, authority, new FakeProfiles(), new FixedClock(Now));

        // 1) Transient fence / skew when membership did not rotate -> must fail with AUTHORITY_UNAVAILABLE, NOT ACCESS_CHANGED (no false membership_left!).
        var nonMembership = await sut.AuthorizeAsync(actor, serverId, channelId, CancellationToken.None, oldMembershipId);
        Assert.True(nonMembership.IsFailure);
        Assert.Equal("AUTHORITY_UNAVAILABLE", nonMembership.Error.Code);

        // 2) Real membership rotation -> returns ACCESS_CHANGED so reconciler emits membership_left.
        currentMembershipId = Guid.NewGuid();
        var rotated = await sut.AuthorizeAsync(actor, serverId, channelId, CancellationToken.None, oldMembershipId);
        Assert.True(rotated.IsFailure);
        Assert.Equal("ACCESS_CHANGED", rotated.Error.Code);
    }

    private static (IdentityPermit, ChannelAccessPermit) MakePermits(
        AuthenticatedSession actor,
        Guid serverId,
        Guid channelId,
        Guid membershipId,
        long epoch)
    {
        var opId = Guid.NewGuid();
        var idReq = new PermitRequest(actor, IdentityPurpose.ChannelRead, channelId, opId);
        var idPermit = new IdentityPermit(
            Guid.NewGuid(),
            AccessOwner.Messaging,
            idReq,
            [new(1, actor.UserId, Guid.Empty, 1), new(2, actor.UserId, actor.SessionId, 1)],
            Now,
            Now.AddSeconds(5));
        var commReq = new ChannelAccessRequest(actor, IdentityPurpose.ChannelRead, serverId, channelId, opId, membershipId);
        var commPermit = new ChannelAccessPermit(
            Guid.NewGuid(),
            AccessOwner.Messaging,
            commReq,
            [
                new(3, actor.UserId, serverId, Guid.Empty, membershipId, "", epoch),
                new(4, actor.UserId, serverId, channelId, membershipId, "", epoch),
                new(6, Guid.Empty, serverId, channelId, Guid.Empty, "", 1),
            ],
            Now,
            Now.AddSeconds(5));
        return (idPermit, commPermit);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeChannelAuthority(
        Func<AuthenticatedSession, IdentityPurpose, Guid, Guid, Guid?, Guid?, (IdentityPermit, ChannelAccessPermit)> factory) : IMessagingChannelAuthority
    {
        public Task<(IdentityPermit Identity, ChannelAccessPermit Community)> AcquireAsync(
            AuthenticatedSession actor,
            IdentityPurpose purpose,
            Guid serverId,
            Guid channelId,
            CancellationToken ct,
            Guid? expectedMembershipId = null,
            Guid? operation = null) =>
            Task.FromResult(factory(actor, purpose, serverId, channelId, expectedMembershipId, operation));
    }

    private sealed class FakeProfiles : IMessagingProfiles
    {
        public Dictionary<Guid, UserSummary> Users { get; } = [];
        public Action? OnRead { get; set; }
        public Task<IReadOnlyDictionary<Guid, UserSummary>> ReadAsync(IEnumerable<Guid> ids, CancellationToken ct)
        {
            OnRead?.Invoke();
            return Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(Users);
        }
    }

    private sealed class FakeChannelRealtimeData : IChannelRealtimeData
    {
        public int ActiveTransactions { get; private set; }
        public int Commits { get; private set; }
        public ChatSpace? Space { get; set; }
        public TextMessage? Message { get; set; }
        public Action<IdentityPermit, ChannelAccessPermit>? OnBegin { get; set; }

        public Task<IMessagingTransaction> BeginChannelAsync(IdentityPermit identityPermit, ChannelAccessPermit communityPermit, CancellationToken cancellationToken)
        {
            OnBegin?.Invoke(identityPermit, communityPermit);
            ActiveTransactions++;
            return Task.FromResult<IMessagingTransaction>(new Tx(() => ActiveTransactions--, () => Commits++));
        }

        public Task<ChatSpace?> LockChannelSpaceAsync(Guid serverId, Guid channelId, bool writer, CancellationToken cancellationToken) =>
            Task.FromResult(Space);

        public Task<List<HistoryRow>> ReadHistoryRowsAsync(Guid space, long frontier, long position, bool forward, bool hasCursor, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Guid?> ReadMessageAuthorAsync(Guid space, Guid message, CancellationToken token) =>
            Task.FromResult(Message?.Id == message ? (Guid?)Message.AuthorUserId : null);

        public Task<TextMessage?> ReadMessageAsync(Guid space, Guid message, CancellationToken token) =>
            Task.FromResult(Message?.Id == message ? Message : null);

        public Task EnsureChannelAccessAsync(IdentityPermit identityPermit, ChannelAccessPermit communityPermit, CancellationToken token) =>
            Task.CompletedTask;

        private sealed class Tx(Action onDispose, Action onCommit) : IMessagingTransaction
        {
            private bool disposed;
            public Task CommitAsync(CancellationToken ct) { onCommit(); return Task.CompletedTask; }
            public ValueTask DisposeAsync()
            {
                if (!disposed) { disposed = true; onDispose(); }
                return ValueTask.CompletedTask;
            }
        }
    }
}
