using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

internal sealed class RegistrationService(IRegistrationData data, IIdentityPasswordHasher passwordHasher,
    ITokenService tokenService, IdentityApplicationPolicy options, TimeProvider timeProvider,
    IAccountEmailQueue emailQueue, IIdentitySecurityChanges revocations) : IRegistrationService
{
    private const string PasswordAlgorithm = "aspnetcore-identity-v3";
    private readonly IdentityApplicationPolicy _options = options;

    public async Task<Result<RegistrationResponse>> RegisterAsync(
        RegisterUserCommand command,
        CancellationToken cancellationToken)
    {
        command = command with { Username = IdentityInput.Text(command.Username), DisplayName = IdentityInput.Text(command.DisplayName), Email = IdentityInput.Email(command.Email) };
        var validationError = IdentityValidation.ValidateRegistration(command);
        if (validationError is not null)
        {
            return Result.Failure<RegistrationResponse>(validationError);
        }

        var username = command.Username.Trim();
        var normalizedUsername = username.ToLowerInvariant();
        var email = command.Email.Trim();
        var normalizedEmail = email.ToLowerInvariant();

        if (await data.UsernameExistsAsync(normalizedUsername, cancellationToken))
        {
            return Result.Failure<RegistrationResponse>(IdentityErrors.UsernameTaken);
        }

        if (await data.EmailExistsAsync(normalizedEmail, cancellationToken))
        {
            return Result.Failure<RegistrationResponse>(IdentityErrors.EmailTaken);
        }

        var now = timeProvider.GetUtcNow();
        var verificationToken = tokenService.CreateOpaqueToken();
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Username = username,
            Status = UserStatus.PendingVerification,
            CreatedAt = now,
            UpdatedAt = now,
            Version = 1
        };
        user.Profile = new UserProfile
        {
            UserId = user.Id,
            User = user,
            DisplayName = command.DisplayName.Trim(),
            Locale = "vi-VN",
            Timezone = "Asia/Ho_Chi_Minh",
            CreatedAt = now,
            UpdatedAt = now
        };
        user.Emails.Add(new UserEmail
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            User = user,
            Email = email,
            IsPrimary = true,
            CreatedAt = now,
            UpdatedAt = now
        });
        user.PasswordCredential = new PasswordCredential
        {
            UserId = user.Id,
            User = user,
            PasswordHash = passwordHasher.HashPassword(user, command.Password),
            HashAlgorithm = PasswordAlgorithm,
            PasswordVersion = 1,
            PasswordChangedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
        user.SecurityState = new UserSecurityState
        {
            UserId = user.Id,
            User = user,
            SecurityStamp = Guid.NewGuid(),
            UpdatedAt = now
        };
        var accountToken = new AccountToken
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            User = user,
            Purpose = AccountTokenPurpose.VerifyEmail,
            TokenHash = verificationToken.Hash,
            TargetValue = email,
            CreatedByIp = IdentityData.ParseIp(command.Context.IpAddress),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(_options.EmailVerificationTokenMinutes)
        };
        user.AccountTokens.Add(accountToken);

        data.Add(user);
        data.Add(IdentityData.SecurityEvent(
            user.Id,
            "registration_succeeded",
            command.Context,
            now,
            new { email_verified = false }));
        data.Add(new AccountTokenPolicy
        {
            UserId = user.Id,
            Purpose = AccountTokenPurpose.VerifyEmail,
            LastIssuedAt = now,
            ActiveTokenId = accountToken.Id
        });
        emailQueue.Enqueue(user, accountToken, verificationToken.Value, now);

        await using var transaction = await data.BeginAsync(null, cancellationToken);
        var saved = await data.SaveRegistrationAsync(cancellationToken);
        if (saved.IsFailure) return Result.Failure<RegistrationResponse>(saved.Error);
        await transaction.CommitAsync(cancellationToken);

        return Result.Success(new RegistrationResponse(
            user.Id,
            user.Username,
            email,
            true,
            ExposeDevelopmentTokens ? verificationToken.Value : null));
    }

    public async Task<Result> VerifyEmailAsync(
        VerifyEmailCommand command,
        CancellationToken cancellationToken)
    {
        var tokenHash = tokenService.HashOpaqueToken(command.Token);
        var userId = await data.FindVerificationOwnerAsync(tokenHash, cancellationToken);
        if (userId is null) return Result.Failure(IdentityErrors.InvalidAccountToken);

        await using var transaction = await data.BeginAsync(userId.Value, cancellationToken);
        var accountToken = await data.FindVerificationTokenAsync(tokenHash, cancellationToken);
        var now = timeProvider.GetUtcNow();

        if (accountToken is null
            || accountToken.ConsumedAt is not null
            || accountToken.ExpiresAt <= now
            || accountToken.User.Status is not (UserStatus.PendingVerification or UserStatus.Active)
            || !await IsActiveTokenAsync(accountToken, cancellationToken))
        {
            return Result.Failure(IdentityErrors.InvalidAccountToken);
        }

        var email = accountToken.User.Emails.SingleOrDefault(item =>
            item.IsPrimary
            && item.Email.Equals(accountToken.TargetValue, StringComparison.OrdinalIgnoreCase));
        if (email is null)
        {
            return Result.Failure(IdentityErrors.InvalidAccountToken);
        }

        email.VerifiedAt ??= now;
        email.UpdatedAt = now;
        accountToken.ConsumedAt = now;
        var policy = await data.RequireVerificationPolicyAsync(accountToken.UserId, cancellationToken);
        policy.ActiveTokenId = null;

        if (accountToken.User.Status == UserStatus.PendingVerification)
        {
            accountToken.User.Status = UserStatus.Active;
            accountToken.User.UpdatedAt = now;
        }

        var otherTokens = await data.OtherVerificationTokensAsync(accountToken.UserId, accountToken.Id, cancellationToken);
        foreach (var token in otherTokens)
        {
            token.ConsumedAt = now;
        }

        data.Add(IdentityData.SecurityEvent(
            accountToken.UserId,
            "email_verified",
            command.Context,
            now));
        data.Add(IdentityData.Outbox(
            "Identity.EmailVerified",
            accountToken.UserId,
            accountToken.User.Version,
            now,
            new { user_id = accountToken.UserId, email = email.Email }));

        await data.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<VerificationRequestedResponse>> ResendVerificationAsync(
        ResendVerificationCommand command,
        CancellationToken cancellationToken)
    {
        var result = await RequestTokenAsync(command.Email, command.Context,
            AccountTokenPurpose.VerifyEmail, cancellationToken);
        return result.IsFailure ? Result.Failure<VerificationRequestedResponse>(result.Error)
            : Result.Success(new VerificationRequestedResponse(true));
    }

    public async Task<Result<PasswordResetRequestedResponse>> ForgotPasswordAsync(
        ForgotPasswordCommand command,
        CancellationToken cancellationToken)
    {
        var result = await RequestTokenAsync(command.Email, command.Context,
            AccountTokenPurpose.ResetPassword, cancellationToken);
        return result.IsFailure ? Result.Failure<PasswordResetRequestedResponse>(result.Error)
            : Result.Success(new PasswordResetRequestedResponse(true, result.Value));
    }

    private async Task<Result<string?>> RequestTokenAsync(
        string requestedEmail, RequestContext context, AccountTokenPurpose purpose,
        CancellationToken cancellationToken)
    {
        if (!IdentityValidation.IsValidEmail(requestedEmail)) return Result.Success<string?>(null);
        var normalizedEmail = requestedEmail.Trim().ToLowerInvariant();
        var userId = await data.FindPrimaryEmailOwnerAsync(normalizedEmail, cancellationToken);
        if (userId is null) return Result.Success<string?>(null);

        await using var transaction = await data.BeginAsync(userId.Value, cancellationToken);
        var email = await data.FindPrimaryEmailAsync(normalizedEmail, cancellationToken);
        if (email is null || email.User.Status is not (UserStatus.PendingVerification or UserStatus.Active)
            || purpose == AccountTokenPurpose.VerifyEmail && email.VerifiedAt is not null)
            return Result.Success<string?>(null);

        var now = timeProvider.GetUtcNow();
        var policy = await data.FindTokenPolicyAsync(userId, purpose, cancellationToken);
        if (policy is not null && now < policy.LastIssuedAt.AddSeconds(_options.AccountTokenCooldownSeconds))
            return Result.Success<string?>(null);

        var oldTokens = await data.OutstandingTokensAsync(userId, purpose, cancellationToken);
        foreach (var oldToken in oldTokens) oldToken.ConsumedAt = now;

        var rawToken = tokenService.CreateOpaqueToken();
        var token = new AccountToken
        {
            Id = Guid.CreateVersion7(),
            UserId = email.UserId,
            User = email.User,
            Purpose = purpose,
            TokenHash = rawToken.Hash,
            TargetValue = email.Email,
            CreatedByIp = IdentityData.ParseIp(context.IpAddress),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(purpose == AccountTokenPurpose.VerifyEmail
                ? _options.EmailVerificationTokenMinutes : _options.PasswordResetTokenMinutes)
        };
        data.Add(token);
        if (policy is null)
        {
            policy = new AccountTokenPolicy { UserId = email.UserId, Purpose = purpose };
            data.Add(policy);
        }
        policy.LastIssuedAt = now;
        policy.ActiveTokenId = token.Id;
        emailQueue.Enqueue(email.User, token, rawToken.Value, now);
        data.Add(IdentityData.SecurityEvent(email.UserId,
            purpose == AccountTokenPurpose.VerifyEmail ? "email_verification_requested" : "password_reset_requested",
            context, now, new { purpose = (short)purpose, account_token_id = token.Id }));
        await data.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success<string?>(ExposeDevelopmentTokens ? rawToken.Value : null);
    }

    private bool ExposeDevelopmentTokens => _options.ExposeDevelopmentTokens;

    private Task<bool> IsActiveTokenAsync(AccountToken token, CancellationToken cancellationToken) =>
        data.IsActiveTokenAsync(token, cancellationToken);

    public async Task<Result> ResetPasswordAsync(
        ResetPasswordCommand command,
        CancellationToken cancellationToken)
    {
        var validationError = IdentityValidation.ValidatePassword("newPassword", command.NewPassword);
        if (validationError is not null)
        {
            return Result.Failure(validationError);
        }

        var tokenHash = tokenService.HashOpaqueToken(command.Token);
        var userId = await data.FindResetOwnerAsync(tokenHash, cancellationToken);
        if (userId is null)
        {
            return Result.Failure(IdentityErrors.InvalidAccountToken);
        }

        await using var transaction = await data.BeginAsync(userId.Value, cancellationToken);
        var accountToken = await data.FindResetTokenAsync(tokenHash, cancellationToken);
        var now = timeProvider.GetUtcNow();

        if (accountToken is null
            || accountToken.ConsumedAt is not null
            || accountToken.ExpiresAt <= now
            || accountToken.User.PasswordCredential is null
            || accountToken.User.SecurityState is null
            || accountToken.User.Status is not (UserStatus.PendingVerification or UserStatus.Active)
            || !accountToken.User.Emails.Any(email => email.IsPrimary && email.Email == accountToken.TargetValue)
            || !await IsActiveTokenAsync(accountToken, cancellationToken))
        {
            return Result.Failure(IdentityErrors.InvalidAccountToken);
        }

        var policy = await data.RequireResetPolicyAsync(accountToken.UserId, cancellationToken);
        policy.ActiveTokenId = null;
        var hash = passwordHasher.HashPassword(accountToken.User, command.NewPassword);
        await revocations.AcceptAndCompleteAsync(accountToken.UserId,
            new("password_reset", "password_reset_succeeded", accountToken.User.Sessions.Where(s => s.RevokedAt == null).Select(s => s.Id).ToArray(),
                command.Context, PasswordHash: hash, ResetTokenId: accountToken.Id), transaction, cancellationToken);
        return Result.Success();
    }

}
