using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

internal sealed class UserAccountService(IUserAccountData data, IIdentityPasswordHasher passwordHasher,
    TimeProvider timeProvider, IIdentitySecurityChanges revocations) : IUserAccountService
{
    private const string PasswordAlgorithm = "aspnetcore-identity-v3";

    public async Task<Result<UserAccountResponse>> GetAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await LoadUserAsync(userId, cancellationToken);
        return user is null
            ? Result.Failure<UserAccountResponse>(IdentityErrors.UserNotFound)
            : Result.Success(IdentityData.ToResponse(user));
    }

    public async Task<Result<UserAccountResponse>> UpdateProfileAsync(
        UpdateProfileCommand command,
        CancellationToken cancellationToken)
    {
        command = command with { DisplayName = IdentityInput.Text(command.DisplayName), Bio = IdentityInput.OptionalText(command.Bio),
            Locale = IdentityInput.Text(command.Locale), Timezone = IdentityInput.Text(command.Timezone) };
        var validationError = IdentityValidation.ValidateProfile(command);
        if (validationError is not null)
        {
            return Result.Failure<UserAccountResponse>(validationError);
        }

        var user = await LoadUserAsync(command.UserId, cancellationToken);
        if (user?.Profile is null)
        {
            return Result.Failure<UserAccountResponse>(IdentityErrors.UserNotFound);
        }

        var now = timeProvider.GetUtcNow();
        user.Profile.DisplayName = command.DisplayName.Trim();
        user.Profile.Bio = string.IsNullOrWhiteSpace(command.Bio) ? null : command.Bio.Trim();
        user.Profile.Locale = command.Locale.Trim();
        user.Profile.Timezone = command.Timezone.Trim();
        user.Profile.UpdatedAt = now;
        user.UpdatedAt = now;

        await data.SaveAsync(cancellationToken);
        return Result.Success(IdentityData.ToResponse(user));
    }

    public async Task<Result> ChangePasswordAsync(
        ChangePasswordCommand command,
        CancellationToken cancellationToken)
    {
        var validationError = IdentityValidation.ValidatePassword("newPassword", command.NewPassword);
        if (validationError is not null)
        {
            return Result.Failure(validationError);
        }

        await using var transaction = await data.BeginAsync(command.UserId, cancellationToken);
        var user = await data.LoadPasswordUserAsync(command.UserId, cancellationToken);
        if (user?.PasswordCredential is null || user.SecurityState is null)
        {
            return Result.Failure(IdentityErrors.UserNotFound);
        }

        var currentPasswordResult = VerifyPassword(
            user,
            user.PasswordCredential.PasswordHash,
            command.CurrentPassword);
        if (currentPasswordResult == PasswordVerificationResult.Failed)
        {
            return Result.Failure(IdentityErrors.CurrentPasswordInvalid);
        }

        if (VerifyPassword(user, user.PasswordCredential.PasswordHash, command.NewPassword)
            != PasswordVerificationResult.Failed)
        {
            return Result.Failure(IdentityErrors.PasswordUnchanged);
        }

        var hash = passwordHasher.HashPassword(user, command.NewPassword);
        await revocations.AcceptAndCompleteAsync(user.Id,
            new("password_changed", "password_changed", user.Sessions.Where(s => s.RevokedAt == null).Select(s => s.Id).ToArray(),
                command.Context, PasswordHash: hash, RequestSessionId: command.SessionId), transaction, cancellationToken);
        return Result.Success();
    }

    private async Task<User?> LoadUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await data.LoadProfileUserAsync(userId, cancellationToken);

    private PasswordVerificationResult VerifyPassword(User user, string hash, string password)
    {
        try
        {
            return passwordHasher.VerifyHashedPassword(user, hash, password);
        }
        catch (FormatException)
        {
            return PasswordVerificationResult.Failed;
        }
    }
}
