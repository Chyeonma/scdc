using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IMessagingTransactions
{
    Task<IMessagingTransaction> BeginAsync(IdentityPermit permit, CancellationToken cancellationToken);
}
