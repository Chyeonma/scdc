using SCDC.Contracts.Identity;
using SCDC.Modules.Messaging.Domain;

namespace SCDC.Modules.Messaging.Application;

internal interface IMessagingTransactions
{
    Task<IMessagingTransaction> BeginAsync(IdentityPermit permit, CancellationToken cancellationToken);
}
