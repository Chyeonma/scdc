using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Application;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Api.Tests.Identity;

internal abstract class IdentityDataStub : IRegistrationData, IAuthenticationData, IUserAccountData
{
    public virtual Task<bool> UsernameExistsAsync(string normalizedUsername, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<IIdentityTransaction> BeginAsync(Guid? lockedUser, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task SaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<Result> SaveRegistrationAsync(CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(User value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(AccountToken value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(AccountTokenPolicy value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(SecurityEvent value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(OutboxEvent value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(AuthSession value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(RefreshToken value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<Guid?> FindVerificationOwnerAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AccountToken?> FindVerificationTokenAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AccountTokenPolicy> RequireVerificationPolicyAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<AccountToken>> OtherVerificationTokensAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<Guid?> FindPrimaryEmailOwnerAsync(string normalizedEmail, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<UserEmail?> FindPrimaryEmailAsync(string normalizedEmail, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AccountTokenPolicy?> FindTokenPolicyAsync(Guid? userId, AccountTokenPurpose purpose, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<AccountToken>> OutstandingTokensAsync(Guid? userId, AccountTokenPurpose purpose, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<Guid?> FindResetOwnerAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AccountToken?> FindResetTokenAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AccountTokenPolicy> RequireResetPolicyAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<Guid?> FindLoginOwnerAsync(string normalizedLogin, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<User?> LoadLoginUserAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<RefreshToken?> LockRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AuthSession> LoadRefreshSessionAsync(Guid sessionId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<RefreshToken?> LoadLogoutTokenAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<AuthSession>> LoadActiveSessionsAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<SessionResponse>> ReadSessionsAsync(Guid userId, Guid currentSessionId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<AuthSession?> FindOwnedSessionAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<User?> LoadPasswordUserAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<bool> IsActiveTokenAsync(AccountToken token, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<Guid?> FindRefreshOwnerAsync(string tokenHash, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<User?> LoadProfileUserAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
}
