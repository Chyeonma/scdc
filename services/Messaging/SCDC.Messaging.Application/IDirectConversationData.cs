using SCDC.Contracts.Identity;
using SCDC.Modules.Messaging.Domain;

namespace SCDC.Modules.Messaging.Application;

internal interface IDirectConversationData : IMessagingTransactions
{
    Task SaveAsync(CancellationToken cancellationToken);
    void ClearChanges();
    Task LockSpaceAsync(Guid space, bool writer, CancellationToken cancellationToken);
    void AddMembers(params SpaceMember[] members);
    void Add(ChatSpace value);
    void Add(DirectConversation value);
    Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken cancellationToken);
    Task<DirectConversation?> ReadPairByUsersAsync(Guid low, Guid high, CancellationToken cancellationToken);
    Task<ChatSpace?> ReadActiveSpaceAsync(Guid space, CancellationToken cancellationToken);
}
