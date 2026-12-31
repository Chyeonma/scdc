using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Api.Tests.Messaging;

public sealed class MessagingApplicationTests
{
    [Fact]
    public async Task Send_normalizes_content_and_stages_message_receipt_and_outbox_before_commit()
    {
        var h = new Harness(); var result = await h.Sender.SendAsync(h.Send("a\r\nb"), default);
        Assert.True(result.IsSuccess); Assert.Equal("a\nb", result.Value.Content);
        Assert.Equal("1", result.Value.Sequence); Assert.Equal(1, h.Space.LastMessageSequence);
        Assert.Single(h.Messages); Assert.Single(h.Receipts); Assert.Single(h.Events);
        Assert.Equal(h.Messages[0].Id, h.Receipts[0].MessageId);
        Assert.Equal(h.Messages[0].Id, h.Events[0].AggregateId);
        Assert.Equal(2, h.Saves); Assert.Equal(1, h.Commits); Assert.Equal(1, h.Disposals);
        Assert.Equal(new[] { IdentityPurpose.DmSendNew }, h.Purposes);
    }

    [Fact]
    public async Task Replay_returns_the_original_message_without_advancing_sequence_or_staging_writes()
    {
        var h = new Harness(); var command = h.Send(); h.PrepareReplay(command);
        var result = await h.Sender.SendAsync(command, default);
        Assert.True(result.IsSuccess); Assert.Equal(h.Message!.Id, result.Value.Id);
        Assert.Empty(h.Messages); Assert.Empty(h.Events); Assert.Empty(h.Receipts);
        Assert.Equal(0, h.Saves); Assert.Equal(1, h.Commits);
        Assert.Equal(new[] { IdentityPurpose.DmReplay }, h.Purposes);
    }

    [Fact]
    public async Task Existing_operation_with_different_fingerprint_conflicts_without_commit()
    {
        var h = new Harness(); var command = h.Send(); h.PrepareReplay(command); h.Fingerprint = [2];
        var result = await h.Sender.SendAsync(command, default);
        Assert.Equal("OPERATION_CONFLICT", result.Error.Code);
        Assert.Equal(0, h.Commits); Assert.Empty(h.Events); Assert.Equal(1, h.Disposals);
    }

    [Fact]
    public async Task Send_permission_rejection_can_only_fall_back_to_an_operation_that_now_exists()
    {
        var h = new Harness { RejectNewSend = true }; var command = h.Send(); h.PrepareReplay(command); h.DiscoverReplayAfterRejection = true;
        var result = await h.Sender.SendAsync(command, default);
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { IdentityPurpose.DmSendNew, IdentityPurpose.DmReplay }, h.Purposes);
        Assert.Empty(h.Messages); Assert.Empty(h.Events);
    }

    [Fact]
    public async Task A_replay_permit_never_creates_a_message_when_the_operation_disappears()
    {
        var h = new Harness { HintReplayOnly = true };
        var result = await h.Sender.SendAsync(h.Send(), default);
        Assert.Equal("ACCESS_CHANGED", result.Error.Code);
        Assert.Empty(h.Messages); Assert.Equal(0, h.Commits);
    }

    [Fact]
    public async Task Mutation_checks_expected_version_before_changing_content_or_writing_an_event()
    {
        var h = new Harness(); h.Message = new() { Id = Guid.NewGuid(), SpaceId = h.Space.Id, AuthorUserId = h.Actor, Content = "old", Version = 2 };
        var result = await h.Mutator.MutateAsync(h.Edit("1"), default);
        Assert.Equal("VERSION_CONFLICT", result.Error.Code);
        Assert.Equal("old", h.Message.Content); Assert.Equal(2, h.Message.Version);
        Assert.Empty(h.Events); Assert.Equal(0, h.Saves); Assert.Equal(0, h.Commits);
    }

    [Fact]
    public async Task Mutation_cannot_edit_another_authors_message()
    {
        var h = new Harness(); h.Message = new() { Id = Guid.NewGuid(), SpaceId = h.Space.Id, AuthorUserId = h.Peer, Content = "old" };
        var result = await h.Mutator.MutateAsync(h.Edit("1"), default);
        Assert.Equal("AUTHOR_REQUIRED", result.Error.Code); Assert.Empty(h.Events); Assert.Equal(0, h.Commits);
    }

    [Fact]
    public async Task Failure_at_commit_never_reports_a_successful_send()
    {
        var h = new Harness { FailCommit = true };
        var result = await h.Sender.SendAsync(h.Send(), default);
        Assert.Equal("AUTHORITY_UNAVAILABLE", result.Error.Code); Assert.Equal(1, h.Disposals);
    }

    [Fact]
    public async Task Lock_contention_retries_with_fresh_permits_and_stops_after_three_attempts()
    {
        var h = new Harness { ContendedBegins = 2 };
        Assert.True((await h.Sender.SendAsync(h.Send(), default)).IsSuccess);
        Assert.Equal(3, h.Purposes.Count); Assert.Equal(2, h.Resets);
        Assert.Single(h.Messages); Assert.Single(h.Receipts); Assert.Single(h.Events);
        var blocked = new Harness { ContendedBegins = 10 };
        Assert.Equal("AUTHORITY_UNAVAILABLE", (await blocked.Sender.SendAsync(blocked.Send(), default)).Error.Code);
        Assert.Equal(3, blocked.Purposes.Count); Assert.Empty(blocked.Messages);
    }

    [Fact]
    public async Task Aborted_transaction_gets_one_fresh_permit_but_ambiguous_failure_is_not_replayed()
    {
        var h = new Harness { TimedOutBegins = 1 };
        Assert.True((await h.Sender.SendAsync(h.Send(), default)).IsSuccess);
        Assert.Equal(2, h.Purposes.Count);
        Assert.Equal(1, h.Resets);
        Assert.Single(h.Messages);
        Assert.Single(h.Receipts);
        Assert.Single(h.Events);

        var blocked = new Harness { TimedOutBegins = 2 };
        Assert.Equal("AUTHORITY_UNAVAILABLE", (await blocked.Sender.SendAsync(blocked.Send(), default)).Error.Code);
        Assert.Equal(2, blocked.Purposes.Count);
        Assert.Empty(blocked.Messages);

        var unknown = new Harness { Disconnect = true };
        Assert.Equal("AUTHORITY_UNAVAILABLE", (await unknown.Sender.SendAsync(unknown.Send(), default)).Error.Code);
        Assert.Single(unknown.Purposes);
        Assert.Equal(0, unknown.Resets);
    }

    [Fact]
    public async Task Warning_needs_confirmation_and_does_not_publish_the_first_attempt()
    {
        var h = new Harness();
        var sender = new TextMessageSender(h, h, h, h, TimeProvider.System,
            new Detector(new("OFFENSIVE", null, null, null)));
        var command = h.Send();
        var first = await sender.SendAsync(command, default);
        Assert.Equal("CONFIRMATION_REQUIRED", first.Error.Code);
        Assert.Empty(h.Events);
        Assert.Empty(h.Messages);
        var accepted = await sender.SendAsync(command with { Confirmed = true }, default);
        Assert.Equal("WARN", accepted.Value.Moderation);
        Assert.Single(h.Events);
    }

    [Theory]
    [InlineData("HATE", "SFW", "NO_TEXT")]
    [InlineData("CLEAN", "NSFL", "CLEAN")]
    [InlineData("CLEAN", "SFW", "HATE")]
    public async Task Confirmation_never_overrides_rejection(string text, string image, string ocr)
    {
        var h = new Harness();
        var sender = new TextMessageSender(h, h, h, h, TimeProvider.System,
            new Detector(new(text, new(image), new(ocr, false), "AQID")));
        var result = await sender.SendAsync(h.Send() with { Confirmed = true, Image = [1, 2] }, default);
        Assert.Equal("CONTENT_REJECTED", result.Error.Code);
        Assert.Empty(h.Events);
        Assert.Empty(h.Messages);
    }

    [Theory]
    [InlineData("SFW", "NO_TEXT", false, "IMAGE")]
    [InlineData("SFW", "OFFENSIVE", false, "HIDE")]
    [InlineData("NSFW", "CLEAN", false, "HIDE")]
    [InlineData("SFW", "NO_TEXT", true, "HIDE")]
    public async Task Image_visibility_survives_replay_and_deletion_removes_the_bytes(string image, string ocr, bool uncertain, string action)
    {
        var h = new Harness();
        var sender = new TextMessageSender(h, h, h, h, TimeProvider.System,
            new Detector(new("CLEAN", new(image), new(ocr, uncertain), "AQID")));
        var command = h.Send() with { Confirmed = true, Image = [1, 2] };
        var result = await sender.SendAsync(command, default);
        Assert.Equal(action, result.Value.Moderation);
        Assert.DoesNotContain("AQID", System.Text.Json.JsonSerializer.Serialize(result.Value));
        h.Message = Assert.Single(h.Messages);
        h.Existing = Assert.Single(h.Receipts);
        Assert.Equal(action, (await h.Sender.SendAsync(command, default)).Value.Moderation);
        Assert.Equal("IMAGE_EDIT_DISABLED", (await h.Mutator.MutateAsync(h.Edit("1"), default)).Error.Code);
        var deleted = await h.Mutator.MutateAsync(h.Edit("1") with { Delete = true }, default);
        Assert.True(deleted.IsSuccess);
        Assert.False(h.Message.Metadata.TryGetProperty("aiImage", out _));
    }

    [Fact]
    public async Task Missing_or_incomplete_detector_never_accepts_an_image()
    {
        var h = new Harness();
        var result = await h.Sender.SendAsync(h.Send() with { Image = [1] }, default);
        Assert.Equal("MODERATION_UNAVAILABLE", result.Error.Code);
        Assert.Equal("MODERATION_UNAVAILABLE", Review.Decide(new("CLEAN", new("SFW"), null, "AQID"), true, true).Error?.Code);
        Assert.Empty(h.Messages);
    }

    [Fact]
    public async Task Edit_is_moderated_before_it_can_replace_the_existing_message()
    {
        var h = new Harness();
        h.Message = new() { Id = Guid.NewGuid(), SpaceId = h.Space.Id, AuthorUserId = h.Actor, Content = "old" };
        var mutator = new MessageMutator(h, h, h, TimeProvider.System, new Detector(new("HATE", null, null, null)));
        Assert.Equal("CONTENT_REJECTED", (await mutator.MutateAsync(h.Edit("1"), default)).Error.Code);
        Assert.Equal("old", h.Message.Content);
        Assert.Empty(h.Events);
    }

    private sealed class Detector(Detection result) : IContentDetector
    {
        public Task<Detection> CheckAsync(string text, byte[]? image, CancellationToken token) => Task.FromResult(result);
    }

    private sealed class Harness : MessagingDataStub, IMessagingAuthority, IMessagingProfiles, IMessageFingerprints
    {
        public Guid Actor { get; } = Guid.NewGuid();
        public Guid Peer { get; } = Guid.NewGuid();
        public ChatSpace Space { get; } = new() { Id = Guid.NewGuid(), LastMessageSequence = 0 };
        public TextMessage? Message;
        public SendOperation? Existing;
        public bool RejectNewSend, DiscoverReplayAfterRejection, HintReplayOnly, FailCommit;
        public byte[] Fingerprint = [1];
        public int Saves, Commits, Disposals, Hints, ContendedBegins, TimedOutBegins, Resets;
        public bool Disconnect;
        public List<TextMessage> Messages { get; } = [];
        public List<SendOperation> Receipts { get; } = [];
        public List<MessageOutbox> Events { get; } = [];
        public List<IdentityPurpose> Purposes { get; } = [];
        public TextMessageSender Sender => new(this, this, this, this, TimeProvider.System);
        public MessageMutator Mutator => new(this, this, this, TimeProvider.System);
        public SendTextMessage Send(string content = "same") => new(Actor, Guid.NewGuid(), Guid.NewGuid(), Space.Id, Guid.NewGuid(), content, DateTimeOffset.UtcNow.AddHours(1));
        public MutateMessage Edit(string version) => new(Actor, Guid.NewGuid(), Guid.NewGuid(), Space.Id, Message!.Id, version, "new", false, DateTimeOffset.UtcNow.AddHours(1));
        public void PrepareReplay(SendTextMessage command)
        {
            Message = new()
            {
                Id = Guid.NewGuid(),
                SpaceId = Space.Id,
                AuthorUserId = Actor,
                ClientMessageId = command.ClientMessageId,
                ConversationSequence = 1,
                Content = command.Content
            };
            Existing = new()
            {
                SpaceId = Space.Id,
                AuthorUserId = Actor,
                ClientMessageId = command.ClientMessageId,
                MessageId = Message.Id,
                FingerprintVersion = 1,
                KeyId = "test",
                Fingerprint = [1]
            };
        }
        public override Task<DirectConversation?> ReadPairAsync(Guid space, CancellationToken ct)
            => Task.FromResult<DirectConversation?>(new() { SpaceId = Space.Id, UserLowId = Actor, UserHighId = Peer });
        public override Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken ct)
        { Hints++; return Task.FromResult(HintReplayOnly || Existing is not null && (!DiscoverReplayAfterRejection || Hints > 1)); }
        public override Task<ChatSpace?> TrackActiveSpaceAsync(Guid space, CancellationToken ct) => Task.FromResult<ChatSpace?>(Space);
        public override Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken ct) => Task.FromResult(new List<Guid> { Actor, Peer });
        public override Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken ct) => Task.FromResult(Existing);
        public override Task<TextMessage> ReadReplayedMessageAsync(Guid message, Guid space, CancellationToken ct) => Task.FromResult(Message!);
        public override Task<bool> HasActiveSpaceAsync(Guid space, CancellationToken ct) => Task.FromResult(true);
        public override Task<TextMessage?> TrackMessageAsync(Guid message, Guid space, CancellationToken ct) => Task.FromResult(Message);
        public override Task LockSpaceAsync(Guid space, bool writer, CancellationToken ct) { Assert.True(writer); return Task.CompletedTask; }
        public override Task<IMessagingTransaction> BeginAsync(IdentityPermit permit, CancellationToken ct)
        {
            if (Disconnect) throw new MessagingUnavailableException(new IOException("Disconnected."));
            if (TimedOutBegins-- > 0) throw new MessagingTransactionTimeoutException(new IOException("Aborted."));
            if (ContendedBegins-- > 0) throw new MessagingLockContentionException(new IOException("Confirmed lock timeout."));
            return Task.FromResult<IMessagingTransaction>(new Transaction(this));
        }
        public override void ClearChanges() { Resets++; }
        public override void Add(TextMessage value) => Messages.Add(value);
        public override void Add(SendOperation value) => Receipts.Add(value);
        public override void Add(MessageOutbox value) => Events.Add(value);
        public override Task SaveAsync(CancellationToken ct) { Saves++; return Task.CompletedTask; }
        public Task<IdentityPermit> AcquireAsync(AuthenticatedSession actor, IdentityPurpose purpose, Guid resource, CancellationToken ct, Guid? peer = null, Guid? operation = null)
        {
            Purposes.Add(purpose);
            if (RejectNewSend && purpose == IdentityPurpose.DmSendNew)
                throw new MessagingAccessFailure(Error.NotFound("RESOURCE_NOT_FOUND", "Peer unavailable."));
            return Task.FromResult(new IdentityPermit(Guid.NewGuid(), AccessOwner.Messaging,
                new(actor, purpose, resource, operation ?? Guid.NewGuid(), peer), [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(5)));
        }
        public Task<IReadOnlyDictionary<Guid, UserSummary>> ReadAsync(IEnumerable<Guid> ids, CancellationToken ct)
            => Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(new Dictionary<Guid, UserSummary> { [Actor] = new(Actor, "actor", "Actor"), [Peer] = new(Peer, "peer", "Peer") });
        public string ActiveKeyId => "test";
        public byte[]? Compute(string key, Guid space, Guid author, Guid client, string content) => Fingerprint;
        private sealed class Transaction(Harness h) : IMessagingTransaction
        {
            public Task CommitAsync(CancellationToken ct)
            { h.Commits++; if (h.FailCommit) throw new MessagingUnavailableException(new IOException("Lost acknowledgement.")); return Task.CompletedTask; }
            public ValueTask DisposeAsync() { h.Disposals++; return ValueTask.CompletedTask; }
        }
    }
}
