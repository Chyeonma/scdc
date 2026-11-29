using SCDC.Modules.Identity.Domain;
namespace SCDC.Modules.Identity.Application;

internal interface ITokenService
{
    IssuedAccessToken CreateAccessToken(
        User user,
        string displayName,
        Guid sessionId,
        Guid securityStamp);

    OpaqueToken CreateOpaqueToken();

    string HashOpaqueToken(string token);
}

internal sealed record IssuedAccessToken(string Value, DateTimeOffset ExpiresAt);

internal sealed record OpaqueToken(string Value, string Hash);

internal enum PasswordVerificationResult { Failed, Success, SuccessRehashNeeded }
internal interface IIdentityPasswordHasher
{
    string HashPassword(User user, string password);
    PasswordVerificationResult VerifyHashedPassword(User user, string hash, string password);
}
internal interface IAccountEmailQueue
{
    void Enqueue(User user, AccountToken token, string rawToken, DateTimeOffset now);
}
internal interface IIdentitySessionPublisher
{
    Task PublishUserAsync(Guid user, CancellationToken ct);
}
internal interface IIdentityTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
}
internal sealed record IdentitySecurityChange(string Reason, string EventType, Guid[] SessionIds,
    RequestContext Context, string? PasswordHash = null, Guid? ResetTokenId = null, Guid? RequestSessionId = null,
    int? AccountStatus = null, Guid? OperationId = null, OperatorAudit? Operator = null);
internal interface IIdentitySecurityChanges
{
    Task AcceptAndCompleteAsync(Guid userId, IdentitySecurityChange change, IIdentityTransaction transaction, CancellationToken ct);
}
