using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Application;
using SCDC.Modules.Identity.Domain;
using SCDC.Modules.Identity.Infrastructure.Persistence;

namespace SCDC.Modules.Identity.Infrastructure.Services;

internal sealed class IdentityAccountData(IdentityDbContext dbContext) : IRegistrationData, IAuthenticationData, IUserAccountData
{
    public Task<bool> UsernameExistsAsync(string normalizedUsername, CancellationToken cancellationToken)
        => dbContext.Users.AnyAsync(user => user.NormalizedUsername == normalizedUsername, cancellationToken);
    public Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken cancellationToken)
        => dbContext.UserEmails.AnyAsync(item => item.NormalizedEmail == normalizedEmail, cancellationToken);
    public async Task<IIdentityTransaction> BeginAsync(Guid? lockedUser, CancellationToken cancellationToken)
    {
        var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (lockedUser is Guid user) await dbContext.LockUserAsync(user, cancellationToken);
            return new IdentityAccountTransaction(dbContext, transaction);
        }
        catch { await transaction.DisposeAsync(); throw; }
    }
    public Task SaveAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);
    public async Task<Result> SaveRegistrationAsync(CancellationToken cancellationToken)
    {
        try { await dbContext.SaveChangesAsync(cancellationToken); return Result.Success(); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            return Result.Failure(postgres.ConstraintName switch
            {
                "ux_users_normalized_username" => IdentityErrors.UsernameTaken,
                "ux_user_emails_normalized_email" => IdentityErrors.EmailTaken,
                _ => IdentityErrors.RegistrationConflict
            });
        }
    }
    public void Add(User value) => dbContext.Set<User>().Add(value);
    public void Add(AccountToken value) => dbContext.Set<AccountToken>().Add(value);
    public void Add(AccountTokenPolicy value) => dbContext.Set<AccountTokenPolicy>().Add(value);
    public void Add(SecurityEvent value) => dbContext.Set<SecurityEvent>().Add(value);
    public void Add(OutboxEvent value) => dbContext.Set<OutboxEvent>().Add(value);
    public void Add(AuthSession value) => dbContext.Set<AuthSession>().Add(value);
    public void Add(RefreshToken value) => dbContext.Set<RefreshToken>().Add(value);

    public Task<Guid?> FindVerificationOwnerAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.AccountTokens
            .Where(token => token.TokenHash == tokenHash && token.Purpose == AccountTokenPurpose.VerifyEmail)
            .Select(token => (Guid?)token.UserId).SingleOrDefaultAsync(cancellationToken);

    public Task<AccountToken?> FindVerificationTokenAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.AccountTokens
            .Include(token => token.User)
            .ThenInclude(user => user.Emails)
            .SingleOrDefaultAsync(
                token => token.TokenHash == tokenHash
                    && token.Purpose == AccountTokenPurpose.VerifyEmail,
                cancellationToken);

    public Task<AccountTokenPolicy> RequireVerificationPolicyAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.AccountTokenPolicies.SingleAsync(item => item.UserId == userId
            && item.Purpose == AccountTokenPurpose.VerifyEmail, cancellationToken);

    public Task<List<AccountToken>> OtherVerificationTokensAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken) =>
        dbContext.AccountTokens
            .Where(token => token.UserId == userId
                && token.Purpose == AccountTokenPurpose.VerifyEmail
                && token.ConsumedAt == null
                && token.Id != tokenId)
            .ToListAsync(cancellationToken);

    public Task<Guid?> FindPrimaryEmailOwnerAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        dbContext.UserEmails
            .Where(item => item.NormalizedEmail == normalizedEmail && item.IsPrimary)
            .Select(item => (Guid?)item.UserId).SingleOrDefaultAsync(cancellationToken);

    public Task<UserEmail?> FindPrimaryEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        dbContext.UserEmails.Include(item => item.User)
            .SingleOrDefaultAsync(item => item.NormalizedEmail == normalizedEmail && item.IsPrimary, cancellationToken);

    public Task<AccountTokenPolicy?> FindTokenPolicyAsync(Guid? userId, AccountTokenPurpose purpose, CancellationToken cancellationToken) =>
        dbContext.AccountTokenPolicies.SingleOrDefaultAsync(item => item.UserId == userId
            && item.Purpose == purpose, cancellationToken);

    public Task<List<AccountToken>> OutstandingTokensAsync(Guid? userId, AccountTokenPurpose purpose, CancellationToken cancellationToken) =>
        dbContext.AccountTokens.Where(token => token.UserId == userId
            && token.Purpose == purpose && token.ConsumedAt == null).ToListAsync(cancellationToken);

    public Task<Guid?> FindResetOwnerAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.AccountTokens
            .Where(token => token.TokenHash == tokenHash
                && token.Purpose == AccountTokenPurpose.ResetPassword)
            .Select(token => (Guid?)token.UserId)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<AccountToken?> FindResetTokenAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.AccountTokens
            .Include(token => token.User)
            .ThenInclude(user => user.PasswordCredential)
            .Include(token => token.User)
            .ThenInclude(user => user.SecurityState)
            .Include(token => token.User)
            .ThenInclude(user => user.Emails)
            .Include(token => token.User)
            .ThenInclude(user => user.Sessions)
            .ThenInclude(session => session.RefreshTokens)
            .SingleOrDefaultAsync(
                token => token.TokenHash == tokenHash
                    && token.Purpose == AccountTokenPurpose.ResetPassword,
                cancellationToken);

    public Task<AccountTokenPolicy> RequireResetPolicyAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.AccountTokenPolicies.SingleAsync(item => item.UserId == userId
            && item.Purpose == AccountTokenPurpose.ResetPassword, cancellationToken);

    public Task<Guid?> FindLoginOwnerAsync(string normalizedLogin, CancellationToken cancellationToken) =>
        dbContext.Users
            .Where(item => item.NormalizedUsername == normalizedLogin
                || item.Emails.Any(email => email.NormalizedEmail == normalizedLogin))
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<User?> LoadLoginUserAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.Users
            .Include(item => item.Profile)
            .Include(item => item.Emails)
            .Include(item => item.PasswordCredential)
            .Include(item => item.SecurityState)
            .SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);

    public Task<RefreshToken?> LockRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.RefreshTokens
            .FromSqlInterpolated($$"""
                SELECT id, session_id, parent_token_id, replaced_by_token_id,
                       token_hash, created_at, expires_at, used_at, revoked_at, revoke_reason
                FROM identity.refresh_tokens
                WHERE token_hash = {{tokenHash}}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<AuthSession> LoadRefreshSessionAsync(Guid sessionId, CancellationToken cancellationToken) =>
        dbContext.AuthSessions
            .AsSplitQuery()
            .Include(item => item.RefreshTokens)
            .Include(item => item.User)
            .ThenInclude(user => user.Profile)
            .Include(item => item.User)
            .ThenInclude(user => user.Emails)
            .Include(item => item.User)
            .ThenInclude(user => user.SecurityState)
            .SingleAsync(item => item.Id == sessionId, cancellationToken);

    public Task<RefreshToken?> LoadLogoutTokenAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.RefreshTokens
            .Include(item => item.Session)
            .ThenInclude(session => session.RefreshTokens)
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);

    public Task<List<AuthSession>> LoadActiveSessionsAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.AuthSessions
            .Include(session => session.RefreshTokens)
            .Where(session => session.UserId == userId && session.RevokedAt == null)
            .ToListAsync(cancellationToken);

    public Task<List<SessionResponse>> ReadSessionsAsync(Guid userId, Guid currentSessionId, DateTimeOffset now, CancellationToken cancellationToken) =>
        dbContext.AuthSessions
            .AsNoTracking()
            .Where(session => session.UserId == userId
                && session.RevokedAt == null
                && session.ExpiresAt > now)
            .OrderByDescending(session => session.LastSeenAt)
            .Select(session => new SessionResponse(
                session.Id,
                session.DeviceName,
                session.UserAgent,
                session.LastSeenIp == null ? null : session.LastSeenIp.ToString(),
                session.CreatedAt,
                session.LastSeenAt,
                session.ExpiresAt,
                session.Id == currentSessionId))
            .ToListAsync(cancellationToken);

    public Task<AuthSession?> FindOwnedSessionAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) =>
        dbContext.AuthSessions
            .Include(item => item.RefreshTokens)
            .SingleOrDefaultAsync(
                item => item.Id == sessionId && item.UserId == userId,
                cancellationToken);

    public Task<User?> LoadPasswordUserAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.Users
            .Include(item => item.PasswordCredential)
            .Include(item => item.SecurityState)
            .Include(item => item.Sessions)
            .ThenInclude(session => session.RefreshTokens)
            .SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);

    public Task<bool> IsActiveTokenAsync(AccountToken token, CancellationToken cancellationToken) =>
        dbContext.AccountTokenPolicies.AnyAsync(policy => policy.UserId == token.UserId
            && policy.Purpose == token.Purpose && policy.ActiveTokenId == token.Id, cancellationToken);

    public Task<Guid?> FindRefreshOwnerAsync(string tokenHash, CancellationToken cancellationToken) =>
        dbContext.RefreshTokens
            .Where(token => token.TokenHash == tokenHash)
            .Select(token => (Guid?)token.Session.UserId)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<User?> LoadProfileUserAsync(Guid userId, CancellationToken cancellationToken) =>
        dbContext.Users
            .Include(item => item.Profile)
            .Include(item => item.Emails)
            .SingleOrDefaultAsync(item => item.Id == userId, cancellationToken);
}

internal sealed class IdentityAccountTransaction(IdentityDbContext context, IDbContextTransaction transaction) : IIdentityTransaction
{
    internal IDbContextTransaction For(IdentityDbContext owner) => ReferenceEquals(owner, context)
        ? transaction : throw new InvalidOperationException("Identity transaction belongs to another request.");
    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}
