using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Application;
using SCDC.Modules.Identity.Domain;
using SCDC.Contracts.Identity;

namespace SCDC.Modules.Identity.Application;

internal sealed class AuthenticationService(IAuthenticationData data, IIdentityPasswordHasher passwordHasher,
    ITokenService tokenService, IdentityApplicationPolicy options, TimeProvider timeProvider,
    IIdentitySessionPublisher publisher, IIdentitySecurityChanges revocations,
    SCDC.Contracts.Identity.IAuthenticatedSessionReader sessionReader) : IAuthenticationService
{
    private const string PasswordAlgorithm = "aspnetcore-identity-v3";
    private readonly IdentityApplicationPolicy _options = options;

    public async Task<Result<AuthResponse>> LoginAsync(
        LoginCommand command,
        CancellationToken cancellationToken)
    {
        var normalizedLogin = command.Login.Trim().ToLowerInvariant();
        var userId = await data.FindLoginOwnerAsync(normalizedLogin, cancellationToken);
        if (userId is null)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.InvalidCredentials);
        }

        await using var transaction = await data.BeginAsync(userId.Value, cancellationToken);
        var user = await data.LoadLoginUserAsync(userId.Value, cancellationToken);

        if (user?.PasswordCredential is null || user.SecurityState is null || user.Profile is null)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.InvalidCredentials);
        }

        var now = timeProvider.GetUtcNow();
        if (user.SecurityState.LockedUntil > now)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.AccountLocked(user.SecurityState.LockedUntil.Value));
        }

        var verificationResult = VerifyPassword(user, user.PasswordCredential.PasswordHash, command.Password);
        if (verificationResult == PasswordVerificationResult.Failed)
        {
            user.SecurityState.FailedLoginCount++;
            user.SecurityState.LastFailedLoginAt = now;
            user.SecurityState.UpdatedAt = now;

            if (user.SecurityState.FailedLoginCount >= _options.MaxFailedLoginAttempts)
            {
                user.SecurityState.LockedUntil = now.AddMinutes(_options.LockoutMinutes);
            }

            data.Add(IdentityData.SecurityEvent(
                user.Id,
                "login_failed",
                command.Context,
                now,
                new { reason = "invalid_password", failed_count = user.SecurityState.FailedLoginCount }));
            await data.SaveAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return user.SecurityState.LockedUntil > now
                ? Result.Failure<AuthResponse>(IdentityErrors.AccountLocked(user.SecurityState.LockedUntil.Value))
                : Result.Failure<AuthResponse>(IdentityErrors.InvalidCredentials);
        }

        if (user.Status == UserStatus.PendingVerification
            || user.Emails.Single(email => email.IsPrimary).VerifiedAt is null)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.EmailNotVerified);
        }

        if (user.Status != UserStatus.Active)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.AccountUnavailable);
        }

        if (verificationResult == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordCredential.PasswordHash = passwordHasher.HashPassword(user, command.Password);
            user.PasswordCredential.HashAlgorithm = PasswordAlgorithm;
            user.PasswordCredential.PasswordVersion++;
            user.PasswordCredential.PasswordChangedAt = now;
            user.PasswordCredential.UpdatedAt = now;
        }

        user.SecurityState.FailedLoginCount = 0;
        user.SecurityState.LastFailedLoginAt = null;
        user.SecurityState.LockedUntil = null;
        user.SecurityState.LastSuccessfulLoginAt = now;
        user.SecurityState.UpdatedAt = now;

        var sessionExpiresAt = now.AddDays(_options.SessionDays);
        // PostgreSQL stores microseconds. Return the same deadline that refresh will read later.
        sessionExpiresAt = sessionExpiresAt.AddTicks(-(sessionExpiresAt.Ticks % 10));
        var session = new AuthSession
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            User = user,
            DeviceName = IdentityData.Truncate(command.Context.DeviceName, 100),
            UserAgent = IdentityData.Truncate(command.Context.UserAgent, 500),
            CreatedByIp = IdentityData.ParseIp(command.Context.IpAddress),
            LastSeenIp = IdentityData.ParseIp(command.Context.IpAddress),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = sessionExpiresAt
        };
        var rawRefreshToken = tokenService.CreateOpaqueToken();
        session.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            Session = session,
            TokenHash = rawRefreshToken.Hash,
            CreatedAt = now,
            ExpiresAt = sessionExpiresAt
        });
        data.Add(session);
        data.Add(IdentityData.SecurityEvent(
            user.Id,
            "login_succeeded",
            command.Context,
            now,
            new { session_id = session.Id }));

        await data.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await publisher.PublishUserAsync(user.Id, cancellationToken);
        var response = CreateAuthResponse(user, session, rawRefreshToken.Value);
        if (!(await sessionReader.ReadAsync(new(user.Id, session.Id, user.SecurityState.SecurityStamp, response.AccessTokenExpiresAt), cancellationToken)).Allowed)
            throw new AccessCheckException("ACCESS_CHANGED");
        return Result.Success(response);
    }

    public async Task<Result<AuthResponse>> RefreshAsync(
        RefreshSessionCommand command,
        CancellationToken cancellationToken)
    {
        var tokenHash = tokenService.HashOpaqueToken(command.RefreshToken);
        var userId = await FindTokenUserIdAsync(tokenHash, cancellationToken);
        if (userId is null)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.InvalidRefreshToken);
        }

        await using var transaction = await data.BeginAsync(userId.Value, cancellationToken);
        var currentToken = await data.LockRefreshTokenAsync(tokenHash, cancellationToken);

        if (currentToken is null)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.InvalidRefreshToken);
        }

        var session = await data.LoadRefreshSessionAsync(currentToken.SessionId, cancellationToken);
        var now = timeProvider.GetUtcNow();

        if (currentToken.UsedAt is not null || currentToken.ReplacedByTokenId is not null)
        {
            await revocations.AcceptAndCompleteAsync( session.UserId,
                new("refresh_token_reuse", "refresh_token_reuse_detected", [session.Id], command.Context), transaction, cancellationToken);
            return Result.Failure<AuthResponse>(IdentityErrors.RefreshTokenReuse);
        }

        if (currentToken.RevokedAt is not null
            || currentToken.ExpiresAt <= now
            || session.RevokedAt is not null
            || session.ExpiresAt <= now
            || session.User.Status != UserStatus.Active
            || session.User.SecurityState is null)
        {
            return Result.Failure<AuthResponse>(IdentityErrors.InvalidRefreshToken);
        }

        var rawRefreshToken = tokenService.CreateOpaqueToken();
        var nextToken = new RefreshToken
        {
            Id = Guid.CreateVersion7(),
            SessionId = session.Id,
            Session = session,
            ParentTokenId = currentToken.Id,
            TokenHash = rawRefreshToken.Hash,
            CreatedAt = now,
            ExpiresAt = session.ExpiresAt
        };
        currentToken.UsedAt = now;
        session.LastSeenAt = now;
        session.LastSeenIp = IdentityData.ParseIp(command.Context.IpAddress);
        data.Add(nextToken);

        data.Add(IdentityData.SecurityEvent(
            session.UserId,
            "refresh_token_rotated",
            command.Context,
            now,
            new { session_id = session.Id }));
        await data.SaveAsync(cancellationToken);

        currentToken.ReplacedByTokenId = nextToken.Id;
        await data.SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await publisher.PublishUserAsync(session.UserId, cancellationToken);
        var response = CreateAuthResponse(session.User, session, rawRefreshToken.Value);
        if (!(await sessionReader.ReadAsync(new(session.UserId, session.Id, session.User.SecurityState.SecurityStamp, response.AccessTokenExpiresAt), cancellationToken)).Allowed)
            throw new AccessCheckException("ACCESS_CHANGED");
        return Result.Success(response);
    }

    public async Task<Result> LogoutAsync(
        LogoutCommand command,
        CancellationToken cancellationToken)
    {
        var tokenHash = tokenService.HashOpaqueToken(command.RefreshToken);
        var userId = await FindTokenUserIdAsync(tokenHash, cancellationToken);
        if (userId is null)
        {
            return Result.Success();
        }

        await using var transaction = await data.BeginAsync(userId.Value, cancellationToken);
        var token = await data.LoadLogoutTokenAsync(tokenHash, cancellationToken);

        if (token is null)
        {
            return Result.Success();
        }

        await revocations.AcceptAndCompleteAsync( token.Session.UserId,
            new("user_logout", "logout", [token.SessionId], command.Context), transaction, cancellationToken);
        return Result.Success();
    }

    public async Task<Result> LogoutAllAsync(
        Guid userId,
        RequestContext context,
        CancellationToken cancellationToken)
    {
        await using var transaction = await data.BeginAsync(userId, cancellationToken);
        var sessions = await data.LoadActiveSessionsAsync(userId, cancellationToken);
        await revocations.AcceptAndCompleteAsync( userId,
            new("user_logout_all", "logout_all", sessions.Select(s => s.Id).ToArray(), context), transaction, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<SessionResponse>>> GetSessionsAsync(
        Guid userId,
        Guid currentSessionId,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var sessions = await data.ReadSessionsAsync(userId, currentSessionId, now, cancellationToken);

        return Result.Success<IReadOnlyList<SessionResponse>>(sessions);
    }

    public async Task<Result> RevokeSessionAsync(
        Guid userId,
        Guid sessionId,
        RequestContext context,
        CancellationToken cancellationToken)
    {
        await using var transaction = await data.BeginAsync(userId, cancellationToken);
        var session = await data.FindOwnedSessionAsync(userId, sessionId, cancellationToken);
        if (session is null)
        {
            return Result.Failure(IdentityErrors.SessionNotFound);
        }

        if (session.RevokedAt is null)
        {
            await revocations.AcceptAndCompleteAsync( userId,
                new("user_revoked_session", "session_revoked", [session.Id], context), transaction, cancellationToken);
            return Result.Success();
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    private Task<Guid?> FindTokenUserIdAsync(string tokenHash, CancellationToken cancellationToken) =>
        data.FindRefreshOwnerAsync(tokenHash, cancellationToken);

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

    private AuthResponse CreateAuthResponse(User user, AuthSession session, string refreshToken)
    {
        var securityState = user.SecurityState
            ?? throw new InvalidOperationException("User security state is missing.");
        var displayName = user.Profile?.DisplayName
            ?? throw new InvalidOperationException("User profile is missing.");
        var accessToken = tokenService.CreateAccessToken(
            user,
            displayName,
            session.Id,
            securityState.SecurityStamp);

        return new AuthResponse(
            accessToken.Value,
            accessToken.ExpiresAt,
            refreshToken,
            session.ExpiresAt,
            IdentityData.ToResponse(user));
    }
}
