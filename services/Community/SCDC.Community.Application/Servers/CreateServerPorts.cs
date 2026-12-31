using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Servers.Domain;
using SCDC.Modules.Community.Features.Memberships.Domain;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.BuildingBlocks.Application.Results;

namespace SCDC.Modules.Community.Features.Servers.Application;

internal sealed record ServerCreationInput(Guid Operation, string Name, string? Description, short Visibility);
internal sealed record ServerCreationOperation(Guid ActorUserId, Guid ClientOperationId, Guid ResourceId,
    short FingerprintVersion, string KeyId, byte[] Fingerprint, DateTimeOffset CreatedAt);
internal sealed record ServerCreationFingerprint(string KeyId, byte[] Hash);

internal interface IServerCreationAccess
{
    Task<IdentityPermit> AcquireAsync(AccountActor actor, Guid operation, CancellationToken ct);
}
internal interface IServerCreationFingerprints
{
    ServerCreationFingerprint Create(Guid actor, ServerCreationInput input);
    bool Matches(Guid actor, ServerCreationInput input, ServerCreationOperation operation);
}
internal interface IServerCreationTransactions
{
    Task<IServerCreationTransaction> OpenAsync(IdentityPermit permit, CancellationToken ct);
}
// All writes, the operation receipt and outbox use the same owner transaction.
// Commit rechecks the admitted permit immediately before the database commit.
internal interface IServerCreationTransaction : IAsyncDisposable
{
    Task<ServerCreationOperation?> FindOperationAsync(Guid operation, CancellationToken ct);
    Task InsertAsync(Server server, Membership owner, Role everyone, ServerCreationOperation operation, CancellationToken ct);
    Task AppendCreatedAsync(Guid server, Guid owner, CancellationToken ct);
    Task<ServerSummary?> ReadAsync(Guid server, bool requireExisting, CancellationToken ct);
    Task CommitAsync(CancellationToken ct);
}
internal sealed class ServerCreationRaceException(Exception? inner = null) : Exception("A concurrent creation committed this operation.", inner);
internal sealed class ServerCreationFailure(Error error, bool transactionAborted = false) : Exception
{
    public bool TransactionAborted { get; } = transactionAborted;
    public Error Error { get; } = error;
}
