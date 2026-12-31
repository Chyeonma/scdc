using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Api.Tests.Messaging;

public sealed class ChannelMessageMutatorUnitTests
{
    private sealed class BlockedText : IContentDetector
    {
        public Task<Detection> CheckAsync(string text, byte[]? image, CancellationToken token) =>
            Task.FromResult(new Detection("HATE", null, null, null));
    }

    [Fact]
    public async Task Channel_moderation_applies_to_edits_and_removes_image_on_delete()
    {
        var h = new Harness();
        var message = h.SeedMessage(h.ActorId, "before");
        var mutator = new ChannelMessageMutator(h, h, h, h.Clock, new BlockedText());
        var edit = h.EditCmd(message.Id, "1", "after") with { Confirmed = true };
        Assert.Equal("CONTENT_REJECTED", (await mutator.MutateAsync(edit, default)).Error.Code);
        Assert.Equal("before", message.Content);
        new Review("IMAGE", "sanitized").Apply(message);
        Assert.Equal("IMAGE_EDIT_DISABLED", (await h.Sut.MutateAsync(edit, default)).Error.Code);
        var deleted = await mutator.MutateAsync(h.DeleteCmd(message.Id, "1"), default);
        Assert.True(deleted.IsSuccess, deleted.Error.Code);
        Assert.Null(deleted.Value.Moderation);
        Assert.False(message.Metadata.TryGetProperty("aiImage", out _));
    }

    [Fact]
    public async Task Edit_and_delete_increment_version_skip_noop_keep_tombstone_idempotent_and_write_body_free_outbox()
    {
        var h = new Harness();
        var msg = h.SeedMessage(h.ActorId, "Nội dung gốc");

        // 1) No-op edit with identical normalized text (\r\n -> \n) keeps version = 1, EditedAt = null, and writes 0 outbox rows.
        var noop = await h.Sut.MutateAsync(h.EditCmd(msg.Id, "1", "Nội dung gốc"), default);
        Assert.True(noop.IsSuccess, noop.Error.Code);
        Assert.Equal("1", noop.Value.Version);
        Assert.Null(noop.Value.EditedAt);
        Assert.Empty(h.Outbox);
        Assert.Equal(IdentityPurpose.ChannelEditOwn, h.Purposes[^1]);
        Assert.True(h.ObservedWriterLock);
        Assert.True(h.ProfileReadOutsideTransaction);

        // 2) Valid edit normalizes CRLF, increments version to 2, sets EditedAt, and emits body-free Messaging.ChannelMessageChanged.
        var edited = await h.Sut.MutateAsync(h.EditCmd(msg.Id, "1", "Dòng 1\r\nDòng 2 👨‍👩‍👧‍👦"), default);
        Assert.True(edited.IsSuccess, edited.Error.Code);
        Assert.Equal("Dòng 1\nDòng 2 👨‍👩‍👧‍👦", edited.Value.Content);
        Assert.Equal("2", edited.Value.Version);
        Assert.NotNull(edited.Value.EditedAt);
        Assert.Null(edited.Value.DeletedAt);
        Assert.Single(h.Outbox);
        Assert.Equal("Messaging.ChannelMessageChanged", h.Outbox[0].EventType);
        using (var payload = JsonDocument.Parse(h.Outbox[0].Payload))
        {
            Assert.Equal(msg.Id, payload.RootElement.GetProperty("messageId").GetGuid());
            Assert.Equal(h.ServerId, payload.RootElement.GetProperty("serverId").GetGuid());
            Assert.Equal(h.ChannelId, payload.RootElement.GetProperty("channelId").GetGuid());
            Assert.Equal("2", payload.RootElement.GetProperty("version").GetString());
            Assert.False(payload.RootElement.TryGetProperty("content", out _));
            Assert.False(payload.RootElement.TryGetProperty("body", out _));
        }

        // 3) Stale expectedVersion fails closed with 409 VERSION_CONFLICT for both edit and delete.
        var staleEdit = await h.Sut.MutateAsync(h.EditCmd(msg.Id, "1", "Ghi đè sai version"), default);
        Assert.Equal("VERSION_CONFLICT", staleEdit.Error.Code);
        var staleDelete = await h.Sut.MutateAsync(h.DeleteCmd(msg.Id, "1"), default);
        Assert.Equal("VERSION_CONFLICT", staleDelete.Error.Code);

        // 4) Delete with current version = 2 creates tombstone (Content = null, DeletedAt != null, version = 3, EditedAt preserved).
        var deleted = await h.Sut.MutateAsync(h.DeleteCmd(msg.Id, "2"), default);
        Assert.True(deleted.IsSuccess, deleted.Error.Code);
        Assert.Equal(IdentityPurpose.ChannelDeleteOwn, h.Purposes[^1]);
        Assert.Null(deleted.Value.Content);
        Assert.Equal("3", deleted.Value.Version);
        Assert.Equal(edited.Value.EditedAt, deleted.Value.EditedAt);
        Assert.NotNull(deleted.Value.DeletedAt);
        Assert.Equal(2, h.Outbox.Count);

        // 5) Repeat delete by author is idempotent (keeps version = 3, writes no extra outbox event); editing tombstone -> 409 MESSAGE_DELETED.
        var deletedAgain = await h.Sut.MutateAsync(h.DeleteCmd(msg.Id, "2"), default);
        Assert.True(deletedAgain.IsSuccess, deletedAgain.Error.Code);
        Assert.Equal("3", deletedAgain.Value.Version);
        Assert.Equal(2, h.Outbox.Count);

        var editDeleted = await h.Sut.MutateAsync(h.EditCmd(msg.Id, "3", "Thử sửa tin đã xóa"), default);
        Assert.Equal(ErrorType.Conflict, editDeleted.Error.Type);
        Assert.Equal("MESSAGE_DELETED", editDeleted.Error.Code);
    }

    [Fact]
    public async Task Authorship_channel_access_validation_and_lock_contention_retry_behave_strictly()
    {
        var h = new Harness();
        var otherAuthor = Guid.NewGuid();
        var otherMsg = h.SeedMessage(otherAuthor, "Tin của người khác");
        var ownMsg = h.SeedMessage(h.ActorId, "Tin của chính tôi");

        // 1) Non-author (including server owner!) cannot edit or delete another member's message -> 403 AUTHOR_REQUIRED.
        var nonAuthorEdit = await h.Sut.MutateAsync(h.EditCmd(otherMsg.Id, "1", "Sửa hộ"), default);
        Assert.Equal(ErrorType.Forbidden, nonAuthorEdit.Error.Type);
        Assert.Equal("AUTHOR_REQUIRED", nonAuthorEdit.Error.Code);

        var nonAuthorDelete = await h.Sut.MutateAsync(h.DeleteCmd(otherMsg.Id, "1"), default);
        Assert.Equal(ErrorType.Forbidden, nonAuthorDelete.Error.Type);
        Assert.Equal("AUTHOR_REQUIRED", nonAuthorDelete.Error.Code);

        // 2) Missing message or outsider/lost channel access -> 404 RESOURCE_NOT_FOUND without leaking authorship or validation.
        var missingMsg = await h.Sut.MutateAsync(h.EditCmd(Guid.NewGuid(), "1", "Không tồn tại"), default);
        Assert.Equal("RESOURCE_NOT_FOUND", missingMsg.Error.Code);

        h.DenyUser = h.ActorId;
        var lostAccess = await h.Sut.MutateAsync(h.EditCmd(ownMsg.Id, "bad", ""), default);
        Assert.Equal("RESOURCE_NOT_FOUND", lostAccess.Error.Code);
        h.DenyUser = null;

        // 3) Invalid expectedVersion strings -> 400 Common.ValidationFailed.
        foreach (var badVer in new string?[] { null, "", "0", "01", "-1", "abc", "1.0" })
        {
            var res = await h.Sut.MutateAsync(h.EditCmd(ownMsg.Id, badVer, "Hợp lệ"), default);
            Assert.Equal("Common.ValidationFailed", res.Error.Code);
        }

        // 4) COM-024 text policy boundaries (empty, 2001 UTF-16 rejected; 2000 UTF-16 accepted; lock contention retried cleanly).
        Assert.Equal("CONTENT_EMPTY", (await h.Sut.MutateAsync(h.EditCmd(ownMsg.Id, "1", "   \u200B "), default)).Error.Code);
        Assert.Equal("CONTENT_TOO_LONG", (await h.Sut.MutateAsync(h.EditCmd(ownMsg.Id, "1", new string('a', 2001)), default)).Error.Code);

        h.LockTimeoutsRemaining = 2;
        var maxOk = await h.Sut.MutateAsync(h.EditCmd(ownMsg.Id, "1", new string('a', 2000)), default);
        Assert.True(maxOk.IsSuccess, maxOk.Error.Code);
        Assert.Equal(2000, maxOk.Value.Content!.Length);
        Assert.Equal("2", maxOk.Value.Version);
    }

    private sealed class Harness : IChannelMessageData, IMessagingChannelAuthority, IMessagingProfiles
    {
        public Guid ActorId { get; } = Guid.NewGuid();
        public Guid SessionId { get; } = Guid.NewGuid();
        public Guid SecurityStamp { get; } = Guid.NewGuid();
        public Guid ServerId { get; } = Guid.NewGuid();
        public Guid ChannelId { get; } = Guid.CreateVersion7();
        public Guid MembershipId { get; } = Guid.CreateVersion7();
        public Guid? DenyUser { get; set; }
        public int LockTimeoutsRemaining { get; set; }
        public bool ObservedWriterLock { get; private set; }
        public bool ProfileReadOutsideTransaction { get; private set; }
        public bool ActiveTx { get; private set; }
        public List<IdentityPurpose> Purposes { get; } = [];
        public List<TextMessage> Messages { get; } = [];
        public List<MessageOutbox> Outbox { get; } = [];
        public FakeClock Clock { get; } = new();
        public ChatSpace Space { get; }
        public ChannelMessageMutator Sut { get; }

        public Harness()
        {
            Space = new ChatSpace
            {
                Id = ChannelId,
                SpaceType = 3,
                Status = 1,
                LastMessageSequence = 0
            };
            Sut = new ChannelMessageMutator(this, this, this, Clock);
        }

        public TextMessage SeedMessage(Guid authorId, string content)
        {
            var msg = new TextMessage
            {
                Id = Guid.CreateVersion7(),
                SpaceId = ChannelId,
                AuthorUserId = authorId,
                ClientMessageId = Guid.NewGuid(),
                ConversationSequence = Messages.Count + 1,
                Version = 1,
                Content = content,
                CreatedAt = Clock.GetUtcNow()
            };
            Messages.Add(msg);
            Space.LastMessageSequence = msg.ConversationSequence;
            return msg;
        }

        public MutateChannelMessage EditCmd(Guid messageId, string? expectedVersion, string? content) =>
            new(ActorId, SessionId, SecurityStamp, ServerId, ChannelId, messageId, expectedVersion, content, Delete: false, Clock.GetUtcNow().AddMinutes(10));

        public MutateChannelMessage DeleteCmd(Guid messageId, string? expectedVersion) =>
            new(ActorId, SessionId, SecurityStamp, ServerId, ChannelId, messageId, expectedVersion, Content: null, Delete: true, Clock.GetUtcNow().AddMinutes(10));

        public void ClearChanges() { }
        public Task SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Add(TextMessage value) => Messages.Add(value);
        public void Add(SendOperation value) { }
        public void Add(MessageOutbox value) => Outbox.Add(value);
        public Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) => Task.FromResult<SendOperation?>(null);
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
            var dict = ids.ToDictionary(id => id, id => new UserSummary(id, "sang1", "Sáng 1"));
            return Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(dict);
        }

        private sealed class Tx(Harness h) : IMessagingTransaction
        {
            public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
            public ValueTask DisposeAsync()
            {
                h.ActiveTx = false;
                return ValueTask.CompletedTask;
            }
        }

        public sealed class FakeClock : TimeProvider
        {
            public DateTimeOffset Now { get; set; } = new(2026, 12, 3, 4, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => Now;
        }
    }
}

