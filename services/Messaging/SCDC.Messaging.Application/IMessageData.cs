using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IMessageData : IMessagingTransactions, IGroupAccessData
{
    void ClearChanges();
    Task SaveAsync(CancellationToken cancellationToken);
    Task LockSpaceAsync(Guid space, bool writer, CancellationToken cancellationToken);
    void Add(TextMessage value);
    void Add(SendOperation value);
    void Add(MessageOutbox value);
    Task<DirectConversation?> ReadPairAsync(Guid space, CancellationToken cancellationToken);
    Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken);
    Task<ChatSpace?> TrackActiveSpaceAsync(Guid space, CancellationToken cancellationToken);
    Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken cancellationToken);
    Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken);
    Task<TextMessage> ReadReplayedMessageAsync(Guid messageId, Guid space, CancellationToken cancellationToken);
    Task<bool> HasActiveSpaceAsync(Guid space, CancellationToken cancellationToken);
    Task<TextMessage?> TrackMessageAsync(Guid message, Guid space, CancellationToken cancellationToken);
}
