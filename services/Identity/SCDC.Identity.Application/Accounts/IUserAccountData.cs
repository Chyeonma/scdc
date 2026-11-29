using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

// Owner models and explicit operations; no IQueryable, DbContext or provider transaction.
internal interface IUserAccountData : IIdentityDataSession
{
    Task<User?> LoadPasswordUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<User?> LoadProfileUserAsync(Guid userId, CancellationToken cancellationToken);
}
