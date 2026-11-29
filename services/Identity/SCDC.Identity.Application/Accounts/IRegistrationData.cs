using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

// Owner models and explicit operations; no IQueryable, DbContext or provider transaction.
internal interface IRegistrationData : IIdentityDataSession
{
    Task<bool> UsernameExistsAsync(string normalizedUsername, CancellationToken cancellationToken);
    Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task<Result> SaveRegistrationAsync(CancellationToken cancellationToken);
    void Add(User value);
    void Add(AccountToken value);
    void Add(AccountTokenPolicy value);
    Task<Guid?> FindVerificationOwnerAsync(string tokenHash, CancellationToken cancellationToken);
    Task<AccountToken?> FindVerificationTokenAsync(string tokenHash, CancellationToken cancellationToken);
    Task<AccountTokenPolicy> RequireVerificationPolicyAsync(Guid userId, CancellationToken cancellationToken);
    Task<List<AccountToken>> OtherVerificationTokensAsync(Guid userId, Guid tokenId, CancellationToken cancellationToken);
    Task<Guid?> FindPrimaryEmailOwnerAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task<UserEmail?> FindPrimaryEmailAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task<AccountTokenPolicy?> FindTokenPolicyAsync(Guid? userId, AccountTokenPurpose purpose, CancellationToken cancellationToken);
    Task<List<AccountToken>> OutstandingTokensAsync(Guid? userId, AccountTokenPurpose purpose, CancellationToken cancellationToken);
    Task<Guid?> FindResetOwnerAsync(string tokenHash, CancellationToken cancellationToken);
    Task<AccountToken?> FindResetTokenAsync(string tokenHash, CancellationToken cancellationToken);
    Task<AccountTokenPolicy> RequireResetPolicyAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> IsActiveTokenAsync(AccountToken token, CancellationToken cancellationToken);
}
