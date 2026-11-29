using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

internal sealed record OperatorAudit(string OperatorId, string Environment, string Action, string Decision, string Reason, int ExpectedVersion);
internal sealed record OperatorReceipt(Guid UserId, string Fingerprint, AccountOperationResult Result);
internal interface IOperatorAuthorization
{
    string? Authorize(OperatorCredential credential, string environment, Guid userId, string action);
}
internal interface IAccountOperatorData
{
    Task<IIdentityTransaction> BeginAsync(Guid userId, CancellationToken ct);
    Task<User?> LoadAsync(Guid userId, CancellationToken ct, bool includeSessions = false);
    Task<OperatorReceipt?> ReadAsync(Guid operationId, CancellationToken ct);
    Task<bool> HasPendingAsync(Guid userId, CancellationToken ct);
    Task<bool> AcceptAsync(AccountOperation command, string fingerprint, CancellationToken ct);
}
