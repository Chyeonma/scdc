using System.Security.Cryptography;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;
using SCDC.Messaging.Infrastructure.Security;

namespace SCDC.Api.Tests.Messaging;

public sealed class ChannelMessageSenderUnitTests
{
    private sealed class Detector(Harness h) : IContentDetector
    {
        public int Calls { get; private set; }
        public Task<Detection> CheckAsync(string text, byte[]? image, CancellationToken token)
        {
            Assert.False(h.ActiveTx);
            Calls++;
            return Task.FromResult(image is null
                ? new Detection("HATE", null, null, null)
                : new Detection("CLEAN", new("NSFW"), new("NO_TEXT", false), "sanitized"));
        }
    }

    [Fact]
    public async Task Channel_checks_images_and_text_before_commit_and_replays_without_inference()
    {
        var h = new Harness();
        var detector = new Detector(h);
        var sender = new ChannelMessageSender(h, h, h, h, h.Clock, detector);
        var request = h.Cmd(Guid.NewGuid(), "[Ảnh]") with { Image = [1, 2] };
        Assert.Equal("MODERATION_UNAVAILABLE", (await h.Sut.SendAsync(request, default)).Error.Code);
        Assert.Equal("CONTENT_REJECTED", (await sender.SendAsync(h.Cmd(Guid.NewGuid(), "blocked"), default)).Error.Code);
        Assert.Equal("CONFIRMATION_REQUIRED", (await sender.SendAsync(request, default)).Error.Code);
        Assert.Empty(h.Messages);
        var confirmed = request with { Confirmed = true };
        var sent = await sender.SendAsync(confirmed, default);
        Assert.True(sent.IsSuccess, sent.Error.Code);
        Assert.Equal("HIDE", sent.Value.Moderation);
        Assert.Equal("sanitized", Assert.Single(h.Messages).Metadata.GetProperty("aiImage").GetString());
        Assert.DoesNotContain("sanitized", JsonSerializer.Serialize(sent.Value));
        var again = await sender.SendAsync(confirmed, default);
        Assert.Equal(sent.Value.Id, again.Value.Id);
        var changed = await sender.SendAsync(confirmed with { Image = [3] }, default);
        Assert.Equal("OPERATION_CONFLICT", changed.Error.Code);
        Assert.Equal(3, detector.Calls);
        Assert.Single(h.Messages);
    }

    [Fact]
    public async Task New_send_allocates_sequence_normalizes_line_endings_writes_privacy_safe_outbox_and_replays_current_state()
    {
        var h = new Harness();
        var clientId = Guid.NewGuid();

        var first = await h.Sut.SendAsync(h.Cmd(clientId, "  Xin chào\r\nphòng #1  "), default);
        Assert.True(first.IsSuccess, first.Error.Code);
        Assert.Equal("  Xin chào\nphòng #1  ", first.Value.Content);
        Assert.Equal("1", first.Value.Sequence);
        Assert.Equal("1", first.Value.Version);
        Assert.Equal(h.ChannelId, first.Value.ChannelId);
        Assert.Equal(clientId, first.Value.ClientMessageId);
        Assert.Equal(IdentityPurpose.ChannelSend, h.Purposes[^1]);
        Assert.True(h.ObservedWriterLock);
        Assert.True(h.ProfileReadOutsideTransaction);
        Assert.Single(h.Messages);
        Assert.Single(h.Operations);
        Assert.Single(h.Outbox);
        Assert.Equal(1, h.Commits);
        Assert.Equal(1, h.Disposals);

        // Outbox must be Messaging.ChannelMessageChanged and never include message content/body.
        var outbox = h.Outbox[0];
        Assert.Equal("Messaging.ChannelMessageChanged", outbox.EventType);
        using (var payload = JsonDocument.Parse(outbox.Payload))
        {
            Assert.Equal(first.Value.Id, payload.RootElement.GetProperty("messageId").GetGuid());
            Assert.Equal(h.ServerId, payload.RootElement.GetProperty("serverId").GetGuid());
            Assert.Equal(h.ChannelId, payload.RootElement.GetProperty("channelId").GetGuid());
            Assert.Equal("1", payload.RootElement.GetProperty("version").GetString());
            Assert.False(payload.RootElement.TryGetProperty("content", out _));
            Assert.False(payload.RootElement.TryGetProperty("body", out _));
        }

        // Exact replay (even with \r vs \r\n that normalizes to the same text) uses ChannelReplay and writes nothing new.
        var replay = await h.Sut.SendAsync(h.Cmd(clientId, "  Xin chào\rphòng #1  "), default);
        Assert.True(replay.IsSuccess, replay.Error.Code);
        Assert.Equal(IdentityPurpose.ChannelReplay, h.Purposes[^1]);
        Assert.Equal(first.Value.Id, replay.Value.Id);
        Assert.Single(h.Messages);
        Assert.Single(h.Outbox);

        // If the stored message was later edited or soft-deleted, replay returns the current state/tombstone.
        var editedAt = h.Clock.GetUtcNow().AddMinutes(1);
        h.Messages[0].Content = "Đã sửa nội dung";
        h.Messages[0].Version = 2;
        h.Messages[0].EditedAt = editedAt;
        var replayEdited = await h.Sut.SendAsync(h.Cmd(clientId, "  Xin chào\nphòng #1  "), default);
        Assert.Equal("Đã sửa nội dung", replayEdited.Value.Content);
        Assert.Equal("2", replayEdited.Value.Version);
        Assert.Equal(editedAt, replayEdited.Value.EditedAt);

        var deletedAt = h.Clock.GetUtcNow().AddMinutes(2);
        h.Messages[0].Content = null;
        h.Messages[0].Version = 3;
        h.Messages[0].DeletedAt = deletedAt;
        var replayDeleted = await h.Sut.SendAsync(h.Cmd(clientId, "  Xin chào\nphòng #1  "), default);
        Assert.Null(replayDeleted.Value.Content);
        Assert.Equal("3", replayDeleted.Value.Version);
        Assert.Equal(deletedAt, replayDeleted.Value.DeletedAt);
    }

    [Fact]
    public async Task Validation_conflict_outsider_privacy_and_unsupported_reply_behave_strictly()
    {
        var h = new Harness();
        var clientId = Guid.NewGuid();
        Assert.True((await h.Sut.SendAsync(h.Cmd(clientId, "Gốc"), default)).IsSuccess);

        // Same clientMessageId with different normalized content -> 409 OPERATION_CONFLICT.
        var conflict = await h.Sut.SendAsync(h.Cmd(clientId, "Khác nội dung"), default);
        Assert.True(conflict.IsFailure);
        Assert.Equal(ErrorType.Conflict, conflict.Error.Type);
        Assert.Equal("OPERATION_CONFLICT", conflict.Error.Code);

        // Outsider / unauthorized channel receives 404 RESOURCE_NOT_FOUND even with invalid content or UUIDv7!
        var outsider = Guid.NewGuid();
        h.DenyUser = outsider;
        var denied = await h.Sut.SendAsync(h.Cmd(Guid.CreateVersion7(), "", actor: outsider), default);
        Assert.Equal("RESOURCE_NOT_FOUND", denied.Error.Code);

        // Empty server/channel, non-UUIDv4 clientMessageId, or non-null replyToMessageId -> 400 Common.ValidationFailed.
        foreach (var bad in new[]
        {
            h.Cmd(Guid.NewGuid(), "ok", server: Guid.Empty),
            h.Cmd(Guid.NewGuid(), "ok", channel: Guid.Empty),
            h.Cmd(Guid.Empty, "ok"),
            h.Cmd(Guid.CreateVersion7(), "ok"),
            h.Cmd(Guid.NewGuid(), "ok", replyTo: Guid.NewGuid())
        })
        {
            var res = await h.Sut.SendAsync(bad, default);
            Assert.True(res.IsFailure);
            Assert.Equal("Common.ValidationFailed", res.Error.Code);
        }

        // Content validation: null, blank/invisible, >2000 UTF-16, NUL, lone surrogate.
        Assert.Equal("CONTENT_EMPTY", (await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), null), default)).Error.Code);
        Assert.Equal("CONTENT_EMPTY", (await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), "   \u200B\n\t "), default)).Error.Code);
        Assert.Equal("CONTENT_TOO_LONG", (await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), new string('a', 2001)), default)).Error.Code);
        Assert.Equal("CONTENT_INVALID", (await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), "abc\0def"), default)).Error.Code);
        Assert.Equal("CONTENT_INVALID", (await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), "bad\ud800"), default)).Error.Code);
        Assert.True((await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), new string('v', 2000)), default)).IsSuccess);
    }

    [Theory]
    [InlineData("missing_active_key", "FINGERPRINT_KEY_UNAVAILABLE")]
    [InlineData("missing_replay_key", "FINGERPRINT_KEY_UNAVAILABLE")]
    [InlineData("unverifiable_legacy", "OPERATION_UNVERIFIABLE")]
    [InlineData("stale_replay_hint", "ACCESS_CHANGED")]
    [InlineData("sequence_overflow", "AUTHORITY_UNAVAILABLE")]
    [InlineData("missing_profile", "AUTHORITY_UNAVAILABLE")]
    [InlineData("ambiguous_save_error", "AUTHORITY_UNAVAILABLE")]
    public async Task Key_outages_legacy_operations_overflow_and_ambiguous_persistence_errors_fail_closed_without_retry(string mode, string expectedCode)
    {
        var h = new Harness();
        var clientId = Guid.NewGuid();
        if (mode is "missing_replay_key" or "unverifiable_legacy")
        {
            Assert.True((await h.Sut.SendAsync(h.Cmd(clientId, "seed"), default)).IsSuccess);
            if (mode == "missing_replay_key") h.MissingKeys.Add(h.ActiveKeyId);
            if (mode == "unverifiable_legacy")
            {
                h.Operations[0].FingerprintVersion = null;
                h.Operations[0].KeyId = null;
                h.Operations[0].Fingerprint = null;
            }
        }
        if (mode == "missing_active_key") h.MissingKeys.Add(h.ActiveKeyId);
        if (mode == "stale_replay_hint") h.ForceReplayHintTrue = true;
        if (mode == "sequence_overflow") h.Space.LastMessageSequence = long.MaxValue;
        if (mode == "missing_profile") h.OmitProfiles = true;
        if (mode == "ambiguous_save_error") h.ThrowUnavailableOnSave = true;

        var savesBefore = h.Saves;
        var res = await h.Sut.SendAsync(h.Cmd(clientId, "seed"), default);
        Assert.True(res.IsFailure);
        Assert.Equal(expectedCode, res.Error.Code);
        if (mode == "ambiguous_save_error") Assert.Equal(savesBefore + 1, h.Saves);
    }

    [Fact]
    public async Task Lock_contention_retries_up_to_twice_with_clean_tracker_and_fails_closed_after_exhausting_budget()
    {
        var h = new Harness { LockTimeoutsRemaining = 2 };
        var ok = await h.Sut.SendAsync(h.Cmd(Guid.NewGuid(), "sau-khi-nhả-lock"), default);
        Assert.True(ok.IsSuccess, ok.Error.Code);
        Assert.Equal(2, h.ClearedCount);
        Assert.Single(h.Messages);

        var exhausted = new Harness { LockTimeoutsRemaining = 3 };
        var fail = await exhausted.Sut.SendAsync(exhausted.Cmd(Guid.NewGuid(), "quá-hạn-lock"), default);
        Assert.True(fail.IsFailure);
        Assert.Equal("AUTHORITY_UNAVAILABLE", fail.Error.Code);
        Assert.Equal(2, exhausted.ClearedCount);
        Assert.Empty(exhausted.Messages);
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 1, 5, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Harness : IChannelMessageData, IMessagingChannelAuthority, IMessagingProfiles, IMessageFingerprints
    {
        private readonly Dictionary<string, byte[]> keys = new() { ["dm-local-v1"] = RandomNumberGenerator.GetBytes(32) };
        public FakeClock Clock { get; } = new();
        public string ActiveKeyId { get; set; } = "dm-local-v1";
        public HashSet<string> MissingKeys { get; } = [];
        public Guid ActorId { get; } = Guid.NewGuid();
        public Guid SessionId { get; } = Guid.NewGuid();
        public Guid Stamp { get; } = Guid.NewGuid();
        public Guid ServerId { get; } = Guid.NewGuid();
        public Guid ChannelId { get; } = Guid.NewGuid();
        public Guid MembershipId { get; } = Guid.NewGuid();
        public Guid? DenyUser { get; set; }
        public ChatSpace Space { get; }
        public List<TextMessage> Messages { get; } = [];
        public List<SendOperation> Operations { get; } = [];
        public List<MessageOutbox> Outbox { get; } = [];
        public List<IdentityPurpose> Purposes { get; } = [];
        public int LockTimeoutsRemaining, ClearedCount, Commits, Disposals, Saves;
        public bool ForceReplayHintTrue, OmitProfiles, ThrowUnavailableOnSave, ActiveTx, ObservedWriterLock, ProfileReadOutsideTransaction;

        public Harness()
        {
            Space = new ChatSpace { Id = ChannelId, SpaceType = 3, Status = 1, LastMessageSequence = 0 };
        }

        public ChannelMessageSender Sut => new(this, this, this, this, Clock);

        public SendChannelMessage Cmd(Guid clientId, string? content, Guid? actor = null, Guid? server = null, Guid? channel = null, Guid? replyTo = null) =>
            new(actor ?? ActorId, SessionId, Stamp, server ?? ServerId, channel ?? ChannelId, clientId, content, Clock.GetUtcNow().AddHours(1), replyTo);

        public void ClearChanges() => ClearedCount++;

        public Task SaveAsync(CancellationToken cancellationToken)
        {
            Saves++;
            if (ThrowUnavailableOnSave) throw new MessagingUnavailableException(new IOException("Connection reset during save."));
            return Task.CompletedTask;
        }

        public void Add(TextMessage value) => Messages.Add(value);
        public void Add(SendOperation value) => Operations.Add(value);
        public void Add(MessageOutbox value) => Outbox.Add(value);

        public Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) =>
            Task.FromResult(ForceReplayHintTrue || Operations.Any(o => o.SpaceId == space && o.AuthorUserId == actor && o.ClientMessageId == client));

        public Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) =>
            Task.FromResult(Operations.SingleOrDefault(o => o.SpaceId == space && o.AuthorUserId == actor && o.ClientMessageId == client));

        public Task<TextMessage> ReadReplayedMessageAsync(Guid messageId, Guid space, CancellationToken cancellationToken) =>
            Task.FromResult(Messages.Single(m => m.Id == messageId && m.SpaceId == space));

        public Task<TextMessage?> TrackMessageAsync(Guid message, Guid space, CancellationToken cancellationToken) =>
            Task.FromResult(Messages.SingleOrDefault(m => m.Id == message && m.SpaceId == space));

        public Task<(IdentityPermit Identity, ChannelAccessPermit Community)> AcquireAsync(
            AuthenticatedSession actor, IdentityPurpose purpose, Guid serverId, Guid channelId,
            CancellationToken ct, Guid? expectedMembershipId = null, Guid? operation = null)
        {
            Purposes.Add(purpose);
            if (DenyUser == actor.UserId || serverId != ServerId || channelId != ChannelId)
                throw new MessagingAccessFailure(Error.NotFound("RESOURCE_NOT_FOUND", "Channel unavailable."));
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
            if (LockTimeoutsRemaining > 0)
            {
                LockTimeoutsRemaining--;
                throw new MessagingLockContentionException(new IOException("Lock timeout."));
            }
            ActiveTx = true;
            return Task.FromResult<IMessagingTransaction>(new Tx(this));
        }

        public Task<ChatSpace?> LockChannelSpaceAsync(Guid serverId, Guid channelId, bool writer, CancellationToken cancellationToken)
        {
            ObservedWriterLock = writer;
            return Task.FromResult(serverId == ServerId && channelId == ChannelId ? Space : null);
        }

        public Task<List<HistoryRow>> ReadHistoryRowsAsync(Guid space, long frontier, long position, bool forward, bool hasCursor, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, UserSummary>> ReadAsync(IEnumerable<Guid> ids, CancellationToken ct)
        {
            ProfileReadOutsideTransaction = !ActiveTx;
            var dict = new Dictionary<Guid, UserSummary>();
            if (!OmitProfiles)
            {
                foreach (var id in ids) dict[id] = new(id, "sang1", "Sáng 1");
            }
            return Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(dict);
        }

        public byte[]? Compute(string keyId, Guid space, Guid author, Guid client, string content)
        {
            if (MissingKeys.Contains(keyId) || !keys.TryGetValue(keyId, out var key)) return null;
            return MessageFingerprint.Hash(key, space, author, client, content);
        }

        private sealed class Tx(Harness h) : IMessagingTransaction
        {
            private bool disposed;
            public Task CommitAsync(CancellationToken ct)
            {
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

