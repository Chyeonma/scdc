using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IInboxData : IMessagingTransactions
{
    Task<List<InboxRow>> ReadInboxRowsAsync(Guid actor, int limit, InboxPosition? position, CancellationToken cancellationToken);
    Task<List<Guid>> ReadVisibleInboxIdsAsync(Guid[] ids, Guid actor, CancellationToken cancellationToken);
}
