using SCDC.Modules.Identity.Application;
using SCDC.Modules.Identity.Domain;
using SCDC.Modules.Identity.Infrastructure.Persistence;
using SCDC.Modules.Identity.Infrastructure.Services;

namespace SCDC.Modules.Identity.Infrastructure.Security;

internal sealed class IdentityPasswordHasher(Microsoft.AspNetCore.Identity.IPasswordHasher<User> hasher) : IIdentityPasswordHasher
{
    public string HashPassword(User user, string password) => hasher.HashPassword(user, password);
    public Application.PasswordVerificationResult VerifyHashedPassword(User user, string hash, string password)
        => hasher.VerifyHashedPassword(user, hash, password) switch
        {
            Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success => Application.PasswordVerificationResult.Success,
            Microsoft.AspNetCore.Identity.PasswordVerificationResult.SuccessRehashNeeded => Application.PasswordVerificationResult.SuccessRehashNeeded,
            _ => Application.PasswordVerificationResult.Failed
        };
}

internal sealed class IdentitySecurityChanges(IdentityDbContext db, IdentityRevocations revocations) : IIdentitySecurityChanges
{
    public Task AcceptAndCompleteAsync(Guid userId, IdentitySecurityChange change, IIdentityTransaction transaction, CancellationToken ct)
    {
        if (transaction is not IdentityAccountTransaction owned)
            throw new InvalidOperationException("A PostgreSQL Identity transaction is required.");
        return revocations.AcceptAndCompleteAsync(db, userId, change, owned.For(db), ct);
    }
}
