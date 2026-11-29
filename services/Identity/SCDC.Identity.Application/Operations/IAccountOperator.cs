using SCDC.BuildingBlocks.Application.Results;

namespace SCDC.Modules.Identity.Application;

// Credential is derived from the authenticated mTLS certificate by the host, never a body claim.
public sealed record OperatorCredential(string CertificateSha256);
public sealed record AccountOperation(Guid OperationId, string Environment, Guid UserId, string Action,
    int ExpectedVersion, string ExpectedStatus, string Decision, string Reason);
public sealed record AccountInspection(Guid UserId, string Status, int Version, bool EmailVerified);
public sealed record AccountOperationResult(Guid OperationId, string Phase, long Version);

public interface IAccountOperator
{
    Task<Result<AccountInspection>> InspectAsync(OperatorCredential credential, string environment, Guid userId, CancellationToken ct);
    Task<Result<AccountOperationResult>> StatusAsync(OperatorCredential credential, string environment, Guid userId, Guid operationId, CancellationToken ct);
    Task<Result<AccountOperationResult>> ExecuteAsync(OperatorCredential credential, AccountOperation command, CancellationToken ct);
}
