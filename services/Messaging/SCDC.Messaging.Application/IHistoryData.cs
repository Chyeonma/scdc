using SCDC.Contracts.Identity;
using SCDC.Modules.Messaging.Domain;

namespace SCDC.Modules.Messaging.Application;

internal interface IHistoryData : IMessagingTransactions, IGroupAccessData
{
    Task LockSpaceAsync(Guid space, bool writer, CancellationToken cancellationToken);
    Task<List<HistoryRow>> ReadHistoryRowsAsync(Guid space, long frontier, long position, bool forward, bool hasCursor, int limit, CancellationToken cancellationToken);
    Task<DirectConversation?> ReadPairAsync(Guid space, CancellationToken cancellationToken);
    Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken cancellationToken);
    Task<ChatSpace?> ReadActiveSpaceAsync(Guid space, CancellationToken cancellationToken);
}
