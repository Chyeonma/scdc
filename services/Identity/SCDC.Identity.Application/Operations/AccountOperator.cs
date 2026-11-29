using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

internal sealed class AccountOperator(IAccountOperatorData data, IOperatorAuthorization authorization,
    IIdentitySecurityChanges revocations) : IAccountOperator
{
    private static Error Denied => Error.Forbidden("Operator.Denied", "Operator scope is not authorized.");
    private static Error Conflict => Error.Conflict("Operator.Conflict", "Reinspect the account and accepted operation before continuing.");

    public async Task<Result<AccountInspection>> InspectAsync(OperatorCredential credential, string environment, Guid userId, CancellationToken ct)
    {
        if (authorization.Authorize(credential, environment, userId, "inspect") is null)
            return Result.Failure<AccountInspection>(Denied);
        var user = await data.LoadAsync(userId, ct);
        return user is null ? Result.Failure<AccountInspection>(IdentityErrors.UserNotFound)
            : Result.Success(new AccountInspection(user.Id, user.Status.ToString(), user.Version, user.Emails.Any(e => e.IsPrimary && e.VerifiedAt != null)));
    }

    public async Task<Result<AccountOperationResult>> ExecuteAsync(OperatorCredential credential, AccountOperation command, CancellationToken ct)
    {
        var operatorId = authorization.Authorize(credential, command.Environment, command.UserId, command.Action);
        if (operatorId is null) return Result.Failure<AccountOperationResult>(Denied);
        if (command.OperationId == Guid.Empty || command.UserId == Guid.Empty || command.ExpectedVersion < 1
            || command.Action is not ("lock" or "unlock")
            || !ValidText(command.Decision, 100) || !ValidText(command.Reason, 200)
            || !Enum.TryParse<UserStatus>(command.ExpectedStatus, false, out var expected) || !Enum.IsDefined(expected)
            || command.ExpectedStatus != expected.ToString())
            return Result.Failure<AccountOperationResult>(Error.Validation("Operator.Invalid", "Operation, decision, reason and expected state/version are required."));
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { operatorId, command }))));
        await using var tx = await data.BeginAsync(command.UserId, ct);
        var receipt = await data.ReadAsync(command.OperationId, ct);
        if (receipt is not null)
            return receipt.UserId == command.UserId && receipt.Fingerprint == fingerprint
                ? Result.Success(receipt.Result) : Result.Failure<AccountOperationResult>(Conflict);
        var user = await data.LoadAsync(command.UserId, ct, includeSessions: true);
        if (user is null) return Result.Failure<AccountOperationResult>(IdentityErrors.UserNotFound);
        if (user.Version != command.ExpectedVersion || user.Status != expected || user.SecurityState is null || await data.HasPendingAsync(user.Id, ct))
            return Result.Failure<AccountOperationResult>(Conflict);
        var locking = command.Action == "lock";
        if (locking ? user.Status is not (UserStatus.Active or UserStatus.PendingVerification) : user.Status != UserStatus.Suspended)
            return Result.Failure<AccountOperationResult>(Conflict);
        var next = locking ? UserStatus.Suspended
            : user.Emails.Any(e => e.IsPrimary && e.VerifiedAt != null) ? UserStatus.Active : UserStatus.PendingVerification;
        if (!await data.AcceptAsync(command, fingerprint, ct)) return Result.Failure<AccountOperationResult>(Conflict);
        try
        {
            await revocations.AcceptAndCompleteAsync(user.Id, new(
                locking ? "account_locked" : "account_unlocked", locking ? "account_locked" : "account_unlocked",
                user.Sessions.Where(s => s.RevokedAt == null).Select(s => s.Id).ToArray(), new(null, null),
                AccountStatus: (int)next, OperationId: command.OperationId,
                Operator: new(operatorId, command.Environment, command.Action, command.Decision, command.Reason, command.ExpectedVersion)), tx, ct);
        }
        catch (AccessCheckException error) when (error.Code == "ACCESS_PENDING" && error.OperationId == command.OperationId)
        {
            return Result.Success((await data.ReadAsync(command.OperationId, ct))!.Result);
        }
        // Read in a new transaction/connection after coordinator finalization.
        return Result.Success((await data.ReadAsync(command.OperationId, ct))!.Result);
    }

    private static bool ValidText(string? text, int max) => text is { Length: > 0 } && text.Length <= max
        && text == text.Trim() && IdentityInput.IsText(text) && !text.Any(char.IsControl);

    public async Task<Result<AccountOperationResult>> StatusAsync(OperatorCredential credential, string environment, Guid userId, Guid operationId, CancellationToken ct)
    {
        if (authorization.Authorize(credential, environment, userId, "inspect") is null)
            return Result.Failure<AccountOperationResult>(Denied);
        var receipt = await data.ReadAsync(operationId, ct);
        return receipt is not null && receipt.UserId == userId ? Result.Success(receipt.Result)
            : Result.Failure<AccountOperationResult>(Error.NotFound("Operator.NotFound", "No accepted operation was found in this scope."));
    }
}
