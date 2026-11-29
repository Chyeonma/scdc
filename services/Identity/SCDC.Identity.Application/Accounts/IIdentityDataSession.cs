using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

// Owner models and explicit operations; no IQueryable, DbContext or provider transaction.
internal interface IIdentityDataSession
{
    Task<IIdentityTransaction> BeginAsync(Guid? lockedUser, CancellationToken cancellationToken);
    Task SaveAsync(CancellationToken cancellationToken);
    void Add(SecurityEvent value);
    void Add(OutboxEvent value);
}
