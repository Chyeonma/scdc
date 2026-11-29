using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Memberships.Domain;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Features.Servers.Domain;

namespace SCDC.Api.Tests.Community;

public sealed class CreateServerUseCaseTests
{
    private static readonly AccountActor Actor = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(1));
    private static CreateServerCommand Command(string name = "Example") => new(Guid.NewGuid(), name, null, "public");

    [Fact]
    public async Task Invalid_input_is_rejected_before_authority_or_storage_is_called()
    {
        var harness = new Harness();
        var result = await harness.UseCase.ExecuteAsync(Actor, Command(" "), default);
        Assert.Equal("VALIDATION_FAILED", result.Error.Code);
        Assert.Empty(harness.Calls);
    }

    [Fact]
    public async Task Creation_normalizes_input_and_commits_entities_receipt_and_event_together()
    {
        var harness = new Harness(); var transaction = new Work(harness.Calls); harness.Works.Enqueue(transaction);
        var result = await harness.UseCase.ExecuteAsync(Actor, Command("  Example  "), default);
        Assert.True(result.IsSuccess); Assert.True(result.Value.Created);
        Assert.Equal("Example", transaction.Server!.Name);
        Assert.Equal(transaction.Server.Id.ToString("N"), transaction.Server.Slug);
        Assert.Equal(Actor.UserId, transaction.Owner!.UserId);
        Assert.True(transaction.Everyone!.IsDefault); Assert.True(transaction.Everyone.IsSystem);
        Assert.Equal(transaction.Server.Id, transaction.Operation!.ResourceId);
        Assert.Equal(new[] { "authorize", "open", "find", "insert", "event", "read", "commit", "dispose" }, harness.Calls);
    }

    [Fact]
    public async Task Replay_reads_current_authorized_resource_without_writing_another_event()
    {
        var harness = new Harness(); var command = Command();
        var transaction = new Work(harness.Calls) { Existing = Receipt(command), View = Detail(Guid.NewGuid()) };
        harness.Works.Enqueue(transaction);
        var result = await harness.UseCase.ExecuteAsync(Actor, command, default);
        Assert.True(result.IsSuccess); Assert.False(result.Value.Created);
        Assert.Equal(new[] { "authorize", "open", "find", "match", "read-existing", "commit", "dispose" }, harness.Calls);
    }

    [Fact]
    public async Task Different_payload_for_existing_operation_is_rejected_without_commit()
    {
        var harness = new Harness { Match = false }; var command = Command();
        harness.Works.Enqueue(new Work(harness.Calls) { Existing = Receipt(command) });
        var result = await harness.UseCase.ExecuteAsync(Actor, command, default);
        Assert.Equal("OPERATION_CONFLICT", result.Error.Code);
        Assert.DoesNotContain("commit", harness.Calls); Assert.DoesNotContain("event", harness.Calls);
    }

    [Theory]
    [InlineData(false, "RESOURCE_NOT_FOUND")]
    [InlineData(true, "PERMISSION_DENIED")]
    public async Task Replay_uses_current_visibility_and_membership(bool publicView, string code)
    {
        var harness = new Harness(); var command = Command();
        harness.Works.Enqueue(new Work(harness.Calls)
        {
            Existing = Receipt(command),
            View = publicView ? new ServerSummary(Guid.NewGuid(), "Example", null, "public", "immediate", "1") : null
        });
        var result = await harness.UseCase.ExecuteAsync(Actor, command, default);
        Assert.Equal(code, result.Error.Code); Assert.DoesNotContain("commit", harness.Calls);
    }

    [Fact]
    public async Task Concurrent_winner_is_replayed_only_after_disposal_and_fresh_authorization()
    {
        var harness = new Harness(); var command = Command();
        harness.Works.Enqueue(new Work(harness.Calls) { Race = true });
        harness.Works.Enqueue(new Work(harness.Calls) { Existing = Receipt(command), View = Detail(Guid.NewGuid()) });
        var result = await harness.UseCase.ExecuteAsync(Actor, command, default);
        Assert.True(result.IsSuccess); Assert.False(result.Value.Created);
        Assert.Equal(new[] { "authorize", "open", "find", "insert", "dispose", "authorize", "open", "find", "match", "read-existing", "commit", "dispose" }, harness.Calls);
    }

    [Fact]
    public async Task Failure_before_commit_disposes_the_transaction_and_does_not_report_success()
    {
        var harness = new Harness(); harness.Works.Enqueue(new Work(harness.Calls) { RejectCommit = true });
        await Assert.ThrowsAsync<AccessCheckException>(() => harness.UseCase.ExecuteAsync(Actor, Command(), default));
        Assert.Equal("dispose", harness.Calls.Last());
    }

    private static ServerCreationOperation Receipt(CreateServerCommand command) => new(Actor.UserId, command.ClientOperationId,
        Guid.NewGuid(), 1, "test", [1], DateTimeOffset.UtcNow);
    private static ServerDetail Detail(Guid id) => new(id, "Example", null, "public", "immediate", "1", Actor.UserId, "1",
        new(id, Actor.UserId, Guid.NewGuid(), "active", DateTimeOffset.UtcNow, null, "1"), []);

    private sealed class Harness : IServerCreationAccess, IServerCreationTransactions, IServerCreationFingerprints
    {
        public List<string> Calls { get; } = [];
        public Queue<Work> Works { get; } = new();
        public bool Match { get; init; } = true;
        public CreateServerUseCase UseCase => new(this, this, this, TimeProvider.System);
        public Task<IdentityPermit> AcquireAsync(AccountActor actor, Guid operation, CancellationToken ct)
        {
            Calls.Add("authorize");
            return Task.FromResult(new IdentityPermit(Guid.NewGuid(), AccessOwner.Community,
                new(new(actor.UserId, actor.SessionId, actor.SecurityStamp, actor.AccessExpiresAt), IdentityPurpose.CommunityWrite, operation, operation),
                [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(5)));
        }
        public Task<IServerCreationTransaction> OpenAsync(IdentityPermit permit, CancellationToken ct)
        { Calls.Add("open"); return Task.FromResult<IServerCreationTransaction>(Works.Dequeue()); }
        public ServerCreationFingerprint Create(Guid actor, ServerCreationInput input) => new("test", [1]);
        public bool Matches(Guid actor, ServerCreationInput input, ServerCreationOperation operation) { Calls.Add("match"); return Match; }
    }
    private sealed class Work(List<string> calls) : IServerCreationTransaction
    {
        public ServerCreationOperation? Existing { get; init; }
        public ServerSummary? View { get; init; }
        public bool Race { get; init; }
        public bool RejectCommit { get; init; }
        public Server? Server { get; private set; }
        public Membership? Owner { get; private set; }
        public Role? Everyone { get; private set; }
        public ServerCreationOperation? Operation { get; private set; }
        public Task<ServerCreationOperation?> FindOperationAsync(Guid operation, CancellationToken ct) { calls.Add("find"); return Task.FromResult(Existing); }
        public Task InsertAsync(Server server, Membership owner, Role everyone, ServerCreationOperation operation, CancellationToken ct)
        {
            calls.Add("insert"); if (Race) throw new ServerCreationRaceException();
            Server = server; Owner = owner; Everyone = everyone; Operation = operation; return Task.CompletedTask;
        }
        public Task AppendCreatedAsync(Guid server, Guid owner, CancellationToken ct) { calls.Add("event"); return Task.CompletedTask; }
        public Task<ServerSummary?> ReadAsync(Guid server, bool requireExisting, CancellationToken ct)
        { calls.Add(requireExisting ? "read-existing" : "read"); return Task.FromResult(requireExisting ? View : Detail(server)); }
        public Task CommitAsync(CancellationToken ct) { calls.Add("commit"); if (RejectCommit) throw new AccessCheckException(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { calls.Add("dispose"); return ValueTask.CompletedTask; }
    }
}
