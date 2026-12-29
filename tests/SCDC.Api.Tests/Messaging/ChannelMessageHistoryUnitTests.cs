using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Api.Tests.Messaging;

public sealed class ChannelMessageHistoryUnitTests
{
    [Fact]
    public async Task Latest_before_and_catchup_pages_bind_server_channel_membership_and_frontier()
    {
        var h = new Harness();
        for (var i = 1; i <= 5; i++) h.AddRow(i, $"msg-{i}");

        var first = await h.Sut.ReadAsync(h.Req(limit: 2), default);
        Assert.True(first.IsSuccess, first.Error.Code);
        Assert.Equal(new[] { "4", "5" }, first.Value.Items.Select(x => x.Sequence).ToArray());
        Assert.All(first.Value.Items, x => Assert.Equal(h.ChannelId, x.ChannelId));
        Assert.Equal("5", first.Value.ThroughSequence);
        Assert.True(first.Value.HasMore);
        Assert.NotNull(first.Value.NextCursor);
        Assert.NotNull(first.Value.ResumeCursor);
        Assert.Equal([null], h.ExpectedMemberships);
        Assert.Equal(1, h.Commits);
        Assert.Equal(1, h.Disposals);

        // New message arrives after initial open; `before` keeps sealed frontier 5 and binds MembershipId.
        h.AddRow(6, "msg-6");
        var second = await h.Sut.ReadAsync(h.Req(limit: 2, before: first.Value.NextCursor), default);
        Assert.True(second.IsSuccess, second.Error.Code);
        Assert.Equal(new[] { "2", "3" }, second.Value.Items.Select(x => x.Sequence).ToArray());
        Assert.Equal("5", second.Value.ThroughSequence);
        Assert.True(second.Value.HasMore);
        Assert.Null(second.Value.ResumeCursor);
        Assert.Equal(h.MembershipId, h.ExpectedMemberships[^1]);

        var third = await h.Sut.ReadAsync(h.Req(limit: 2, before: second.Value.NextCursor), default);
        Assert.True(third.IsSuccess, third.Error.Code);
        Assert.Equal(new[] { "1" }, third.Value.Items.Select(x => x.Sequence).ToArray());
        Assert.False(third.Value.HasMore);
        Assert.Null(third.Value.NextCursor);
        Assert.Null(third.Value.ResumeCursor);

        // Catch-up from initial resumeCursor fetches msg-6 and returns new resumeCursor at 6.
        var catchup = await h.Sut.ReadAsync(h.Req(limit: 2, after: first.Value.ResumeCursor), default);
        Assert.True(catchup.IsSuccess, catchup.Error.Code);
        Assert.Equal(new[] { "6" }, catchup.Value.Items.Select(x => x.Sequence).ToArray());
        Assert.Equal("6", catchup.Value.ThroughSequence);
        Assert.False(catchup.Value.HasMore);
        Assert.NotNull(catchup.Value.ResumeCursor);
    }

    [Fact]
    public async Task Validation_and_cursor_tampering_wrong_server_channel_actor_limit_direction_and_expiry_fail_closed()
    {
        var h = new Harness();
        for (var i = 1; i <= 3; i++) h.AddRow(i, $"m-{i}");
        var page = (await h.Sut.ReadAsync(h.Req(limit: 1), default)).Value;
        var before = page.NextCursor!;
        var resume = page.ResumeCursor!;

        // Parameter syntax validation fails before authority RPCs.
        var callsBefore = h.AuthorityCalls;
        foreach (var bad in new[]
        {
            h.Req(limit: 0),
            h.Req(limit: 101),
            h.Req(server: Guid.Empty),
            h.Req(channel: Guid.Empty),
            h.Req(before: before, after: resume),
            h.Req(before: before, through: "3"),
            h.Req(through: "3"),
            h.Req(after: "0", through: "3")
        })
        {
            var invalid = await h.Sut.ReadAsync(bad, default);
            Assert.True(invalid.IsFailure);
            Assert.Equal(ErrorType.Validation, invalid.Error.Type);
            Assert.Equal("Common.ValidationFailed", invalid.Error.Code);
        }
        Assert.Equal(callsBefore, h.AuthorityCalls);

        // Cursor mismatches fail with CURSOR_INVALID.
        foreach (var bad in new[]
        {
            h.Req(limit: 2, before: before),
            h.Req(limit: 1, after: before),
            h.Req(limit: 1, before: resume),
            h.Req(limit: 1, before: ""),
            h.Req(limit: 1, after: "42"),
            h.Req(limit: 1, before: "not-a-cursor"),
            h.Req(limit: 1, before: before[..^6] + "tamper"),
            h.Req(limit: 1, after: new string('x', 4097)),
            h.Req(limit: 1, after: resume, through: "99"),
            h.Req(limit: 1, before: before, actor: Guid.NewGuid()),
            h.Req(limit: 1, before: before, server: h.OtherServerId, channel: h.OtherServerChannelId),
            h.Req(limit: 1, before: before, channel: h.OtherChannelId)
        })
        {
            var invalid = await h.Sut.ReadAsync(bad, default);
            Assert.True(invalid.IsFailure);
            Assert.Equal("CURSOR_INVALID", invalid.Error.Code);
        }

        // Expired cursor (> 24 hours) is rejected.
        h.Clock.Advance(TimeSpan.FromHours(24).Add(TimeSpan.FromSeconds(1)));
        var expired = await h.Sut.ReadAsync(h.Req(limit: 1, before: before), default);
        Assert.Equal("CURSOR_INVALID", expired.Error.Code);
    }

    [Fact]
    public async Task Outsider_with_stolen_cursor_receives_not_found_without_leaking_cursor_validity_or_membership_hint()
    {
        var h = new Harness();
        h.AddRow(1, "secret");
        var stolenCursor = (await h.Sut.ReadAsync(h.Req(limit: 1), default)).Value.ResumeCursor!;

        var outsider = Guid.NewGuid();
        h.DenyUser = outsider;
        var denied = await h.Sut.ReadAsync(h.Req(limit: 1, after: stolenCursor, actor: outsider), default);
        Assert.True(denied.IsFailure);
        Assert.Equal("RESOURCE_NOT_FOUND", denied.Error.Code);
        // Must not forward another actor's membershipId as expectedMembershipId.
        Assert.Null(h.ExpectedMemberships[^1]);
    }

    [Fact]
    public async Task Rejoined_member_reusing_old_epoch_cursor_is_rejected_with_access_changed()
    {
        var h = new Harness();
        h.AddRow(1, "before-leave");
        var oldCursor = (await h.Sut.ReadAsync(h.Req(limit: 1), default)).Value.ResumeCursor!;

        // Simulate leaving and rejoining under a new MembershipId.
        h.MembershipId = Guid.NewGuid();
        var stale = await h.Sut.ReadAsync(h.Req(limit: 1, after: oldCursor), default);
        Assert.True(stale.IsFailure);
        Assert.Equal("ACCESS_CHANGED", stale.Error.Code);

        // Fresh open without the old cursor succeeds under the new MembershipId.
        var fresh = await h.Sut.ReadAsync(h.Req(limit: 1), default);
        Assert.True(fresh.IsSuccess, fresh.Error.Code);
        Assert.Single(fresh.Value.Items);
    }

    [Theory]
    [InlineData("null_author")]
    [InlineData("null_client")]
    [InlineData("null_content")]
    [InlineData("missing_profile")]
    [InlineData("lock_timeout")]
    [InlineData("db_unavailable")]
    [InlineData("commit_failed")]
    public async Task Corrupt_legacy_rows_missing_profiles_and_persistence_faults_fail_closed_and_dispose_transaction(string fault)
    {
        var h = new Harness();
        if (fault == "null_author")
        {
            h.Rows.Add(new(Guid.NewGuid(), h.ChannelId, null, Guid.NewGuid(), 1, 1, "system", DateTimeOffset.UtcNow, null, null));
            h.Space.LastMessageSequence = 1;
        }
        else if (fault == "null_client")
        {
            h.Rows.Add(new(Guid.NewGuid(), h.ChannelId, h.ActorId, null, 1, 1, "legacy", DateTimeOffset.UtcNow, null, null));
            h.Space.LastMessageSequence = 1;
        }
        else if (fault == "null_content")
        {
            h.Rows.Add(new(Guid.NewGuid(), h.ChannelId, h.ActorId, Guid.NewGuid(), 1, 1, null, DateTimeOffset.UtcNow, null, null));
            h.Space.LastMessageSequence = 1;
        }
        else
            h.AddRow(1, "normal");

        if (fault == "missing_profile") h.OmitProfiles = true;
        if (fault == "lock_timeout") h.ThrowLockTimeout = true;
        if (fault == "db_unavailable") h.ThrowUnavailable = true;
        if (fault == "commit_failed") h.ThrowOnCommit = true;

        var result = await h.Sut.ReadAsync(h.Req(), default);
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.ServiceUnavailable, result.Error.Type);
        Assert.Equal("AUTHORITY_UNAVAILABLE", result.Error.Code);
        if (fault != "lock_timeout") Assert.Equal(1, h.Disposals);
    }

    [Fact]
    public async Task Profile_lookup_runs_strictly_outside_the_Messaging_transaction_and_preserves_tombstones()
    {
        var h = new Harness();
        var editedTime = DateTimeOffset.UtcNow.AddMinutes(-2);
        var deletedTime = DateTimeOffset.UtcNow.AddMinutes(-1);
        h.Rows.Add(new(Guid.NewGuid(), h.ChannelId, h.ActorId, Guid.NewGuid(), 1, 3, "edited-latest", DateTimeOffset.UtcNow.AddMinutes(-5), editedTime, null));
        h.Rows.Add(new(Guid.NewGuid(), h.ChannelId, h.ActorId, Guid.NewGuid(), 2, 2, "must-not-leak", DateTimeOffset.UtcNow.AddMinutes(-4), null, deletedTime));
        h.Space.LastMessageSequence = 2;

        var result = await h.Sut.ReadAsync(h.Req(), default);
        Assert.True(result.IsSuccess, result.Error.Code);
        Assert.True(h.ProfileReadObservedCommittedAndDisposed);
        Assert.Equal("edited-latest", result.Value.Items[0].Content);
        Assert.Equal("3", result.Value.Items[0].Version);
        Assert.Equal(editedTime, result.Value.Items[0].EditedAt);
        Assert.Null(result.Value.Items[1].Content);
        Assert.Equal(deletedTime, result.Value.Items[1].DeletedAt);
    }

    [Fact]
    public async Task After_catchup_completion_refreshes_resumeCursor_sliding_24h_ttl()
    {
        var h = new Harness();
        h.AddRow(1, "initial-1");

        var first = await h.Sut.ReadAsync(h.Req(limit: 10), default);
        Assert.True(first.IsSuccess, first.Error.Code);
        var resume1 = first.Value.ResumeCursor!;

        // Advance 23.5 hours: resume1 is still valid; catching up at this point mints resume2 with a fresh 24h TTL.
        h.Clock.Advance(TimeSpan.FromHours(23.5));
        h.AddRow(2, "msg-2");

        var catchup1 = await h.Sut.ReadAsync(h.Req(limit: 10, after: resume1), default);
        Assert.True(catchup1.IsSuccess, catchup1.Error.Code);
        Assert.Single(catchup1.Value.Items);
        Assert.False(catchup1.Value.HasMore);
        var resume2 = catchup1.Value.ResumeCursor!;

        // Advance another 1 hour (24.5 hours past resume1 creation): resume1 would be expired, but resume2 MUST still succeed!
        h.Clock.Advance(TimeSpan.FromHours(1));
        h.AddRow(3, "msg-3");

        var expiredOld = await h.Sut.ReadAsync(h.Req(limit: 10, after: resume1), default);
        Assert.True(expiredOld.IsFailure);
        Assert.Equal("CURSOR_INVALID", expiredOld.Error.Code);

        var catchup2 = await h.Sut.ReadAsync(h.Req(limit: 10, after: resume2), default);
        Assert.True(catchup2.IsSuccess, catchup2.Error.Code);
        Assert.Single(catchup2.Value.Items);
        Assert.Equal("msg-3", catchup2.Value.Items[0].Content);
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan delta) => now = now.Add(delta);
    }

    private sealed class Harness : IChannelHistoryData, IMessagingChannelAuthority, IMessagingProfiles, IMessagingCursorProtection
    {
        private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
        public FakeClock Clock { get; } = new();
        public Guid ActorId { get; } = Guid.NewGuid();
        public Guid SessionId { get; } = Guid.NewGuid();
        public Guid Stamp { get; } = Guid.NewGuid();
        public Guid ServerId { get; } = Guid.NewGuid();
        public Guid ChannelId { get; } = Guid.NewGuid();
        public Guid OtherChannelId { get; } = Guid.NewGuid();
        public Guid OtherServerId { get; } = Guid.NewGuid();
        public Guid OtherServerChannelId { get; } = Guid.NewGuid();
        public Guid MembershipId { get; set; } = Guid.NewGuid();
        public Guid? DenyUser { get; set; }
        public ChatSpace Space { get; }
        public ChatSpace OtherChannelSpace { get; }
        public ChatSpace OtherServerChannelSpace { get; }
        public List<HistoryRow> Rows { get; } = [];
        public List<Guid?> ExpectedMemberships { get; } = [];
        public int AuthorityCalls, Commits, Disposals;
        public bool OmitProfiles, ThrowLockTimeout, ThrowUnavailable, ThrowOnCommit, ActiveTx, ProfileReadObservedCommittedAndDisposed;

        public Harness()
        {
            Space = new ChatSpace { Id = ChannelId, SpaceType = 3, Status = 1, LastMessageSequence = 0 };
            OtherChannelSpace = new ChatSpace { Id = OtherChannelId, SpaceType = 3, Status = 1, LastMessageSequence = 0 };
            OtherServerChannelSpace = new ChatSpace { Id = OtherServerChannelId, SpaceType = 3, Status = 1, LastMessageSequence = 0 };
        }

        public ChannelMessageHistory Sut => new(this, this, this, this, Clock);

        public ChannelHistoryRequest Req(int limit = 50, string? before = null, string? after = null, string? through = null,
            Guid? actor = null, Guid? server = null, Guid? channel = null) =>
            new(actor ?? ActorId, SessionId, Stamp, server ?? ServerId, channel ?? ChannelId, limit, before, after, through,
                Clock.GetUtcNow().AddHours(1));

        public void AddRow(long sequence, string content)
        {
            Rows.Add(new(Guid.NewGuid(), ChannelId, ActorId, Guid.NewGuid(), sequence, 1, content, Clock.GetUtcNow(), null, null));
            Space.LastMessageSequence = Math.Max(Space.LastMessageSequence ?? 0, sequence);
        }

        private bool IsAuthorizedChannel(Guid serverId, Guid channelId) =>
            (serverId == ServerId && (channelId == ChannelId || channelId == OtherChannelId))
            || (serverId == OtherServerId && channelId == OtherServerChannelId);

        public Task<(IdentityPermit Identity, ChannelAccessPermit Community)> AcquireAsync(
            AuthenticatedSession actor, IdentityPurpose purpose, Guid serverId, Guid channelId,
            CancellationToken ct, Guid? expectedMembershipId = null, Guid? operation = null)
        {
            AuthorityCalls++;
            ExpectedMemberships.Add(expectedMembershipId);
            if (DenyUser == actor.UserId || !IsAuthorizedChannel(serverId, channelId))
                throw new MessagingAccessFailure(Error.NotFound("RESOURCE_NOT_FOUND", "Channel unavailable."));
            if (expectedMembershipId is Guid expected && expected != MembershipId)
                throw new MessagingAccessFailure(Error.Conflict("ACCESS_CHANGED", "Membership changed."));
            var op = operation ?? Guid.NewGuid();
            var now = Clock.GetUtcNow();
            var identity = new IdentityPermit(Guid.NewGuid(), AccessOwner.Messaging,
                new(actor, purpose, channelId, op), [new(1, actor.UserId, Guid.Empty, 1), new(2, actor.UserId, actor.SessionId, 1)],
                now, now.AddSeconds(5));
            var community = new ChannelAccessPermit(Guid.NewGuid(), AccessOwner.Messaging,
                new(actor, purpose, serverId, channelId, op, expectedMembershipId),
                [
                    new(3, actor.UserId, serverId, Guid.Empty, MembershipId, "", 1),
                    new(4, actor.UserId, serverId, channelId, MembershipId, "", 1),
                    new(6, Guid.Empty, serverId, channelId, Guid.Empty, "", 1)
                ],
                now, now.AddSeconds(5));
            return Task.FromResult((identity, community));
        }

        public Task<IMessagingTransaction> BeginChannelAsync(IdentityPermit identityPermit, ChannelAccessPermit communityPermit, CancellationToken cancellationToken)
        {
            if (ThrowLockTimeout) throw new MessagingLockContentionException(new IOException("Lock timeout."));
            ActiveTx = true;
            return Task.FromResult<IMessagingTransaction>(new Tx(this));
        }

        public Task<ChatSpace?> LockChannelSpaceAsync(Guid serverId, Guid channelId, bool writer, CancellationToken cancellationToken)
        {
            Assert.False(writer);
            if (ThrowUnavailable) throw new MessagingUnavailableException(new IOException("DB unavailable."));
            if (serverId == ServerId && channelId == ChannelId) return Task.FromResult<ChatSpace?>(Space);
            if (serverId == ServerId && channelId == OtherChannelId) return Task.FromResult<ChatSpace?>(OtherChannelSpace);
            if (serverId == OtherServerId && channelId == OtherServerChannelId) return Task.FromResult<ChatSpace?>(OtherServerChannelSpace);
            return Task.FromResult<ChatSpace?>(null);
        }

        public Task<List<HistoryRow>> ReadHistoryRowsAsync(Guid space, long frontier, long position, bool forward, bool hasCursor, int limit, CancellationToken cancellationToken)
        {
            var q = Rows.Where(r => r.SpaceId == space && r.ConversationSequence <= frontier);
            if (forward) q = q.Where(r => r.ConversationSequence > position).OrderBy(r => r.ConversationSequence);
            else
            {
                if (hasCursor) q = q.Where(r => r.ConversationSequence < position);
                q = q.OrderByDescending(r => r.ConversationSequence);
            }
            return Task.FromResult(q.Take(limit + 1).ToList());
        }

        public Task<IReadOnlyDictionary<Guid, UserSummary>> ReadAsync(IEnumerable<Guid> ids, CancellationToken ct)
        {
            ProfileReadObservedCommittedAndDisposed = !ActiveTx && Commits > 0 && Disposals > 0;
            var dict = new Dictionary<Guid, UserSummary>();
            if (!OmitProfiles)
            {
                foreach (var id in ids) dict[id] = new(id, "sang", "Sáng");
            }
            return Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(dict);
        }

        public string Protect(string purpose, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(purpose + "|" + value);
            var tag = HMACSHA256.HashData(key, bytes);
            return Convert.ToBase64String(tag.Concat(bytes).ToArray());
        }

        public string Unprotect(string purpose, string value)
        {
            byte[] raw;
            try { raw = Convert.FromBase64String(value); }
            catch (FormatException e) { throw new CryptographicException("Invalid base64.", e); }
            if (raw.Length < 33) throw new CryptographicException("Truncated token.");
            var tag = raw[..32];
            var payload = raw[32..];
            if (!CryptographicOperations.FixedTimeEquals(tag, HMACSHA256.HashData(key, payload)))
                throw new CryptographicException("Tampered token.");
            var text = Encoding.UTF8.GetString(payload);
            var prefix = purpose + "|";
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) throw new CryptographicException("Wrong purpose.");
            return text[prefix.Length..];
        }

        private sealed class Tx(Harness h) : IMessagingTransaction
        {
            private bool disposed;
            public Task CommitAsync(CancellationToken ct)
            {
                if (h.ThrowOnCommit) throw new MessagingUnavailableException(new IOException("Commit failed."));
                h.Commits++;
                return Task.CompletedTask;
            }
            public ValueTask DisposeAsync()
            {
                if (disposed) return ValueTask.CompletedTask;
                disposed = true;
                h.ActiveTx = false;
                h.Disposals++;
                return ValueTask.CompletedTask;
            }
        }
    }
}

