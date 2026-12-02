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
        public ChatSpace? Space { get; set; }
        public TextMessage? Message { get; set; }
        public Action<IdentityPermit, ChannelAccessPermit>? OnBegin { get; set; }

        public Task<IMessagingTransaction> BeginChannelAsync(IdentityPermit identityPermit, ChannelAccessPermit communityPermit, CancellationToken cancellationToken)
        {
            OnBegin?.Invoke(identityPermit, communityPermit);
            ActiveTransactions++;
            return Task.FromResult<IMessagingTransaction>(new Tx(() => ActiveTransactions--));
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

        private sealed class Tx(Action onDispose) : IMessagingTransaction
        {
            private bool disposed;
            public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
            public ValueTask DisposeAsync()
            {
                if (!disposed) { disposed = true; onDispose(); }
                return ValueTask.CompletedTask;
            }
        }
    }
}
