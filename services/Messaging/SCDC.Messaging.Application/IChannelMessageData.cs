using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IChannelMessageData : IChannelHistoryData
{
    void ClearChanges();
    Task SaveAsync(CancellationToken cancellationToken);
    void Add(TextMessage value);
    void Add(SendOperation value);
    void Add(MessageOutbox value);
    Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken);
    Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken);
    Task<TextMessage> ReadReplayedMessageAsync(Guid messageId, Guid space, CancellationToken cancellationToken);
    Task<TextMessage?> TrackMessageAsync(Guid message, Guid space, CancellationToken cancellationToken);
}

