using SCDC.Contracts.Identity;
using SCDC.Modules.Messaging.Application;
using SCDC.Modules.Messaging.Domain;

namespace SCDC.Api.Tests.Messaging;

internal abstract class MessagingDataStub : IMessageData, IDirectConversationData, IHistoryData, IInboxData
{
    public virtual Task<IMessagingTransaction> BeginAsync(IdentityPermit permit, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<ChatSpace?> LockGroupAsync(Guid actor, Guid space, bool write, CancellationToken token) => throw new NotSupportedException("Unexpected group operation.");
    public virtual Task<Dictionary<Guid, MessageReply>> ReadRepliesAsync(Guid space, Guid[] ids, CancellationToken token) => ids.Length == 0 ? Task.FromResult(new Dictionary<Guid, MessageReply>()) : throw new NotSupportedException("Unexpected reply read.");
    public virtual Task<Dictionary<Guid, MessageLikes>> ReadLikesAsync(Guid[] messages, Guid actor, CancellationToken token) => throw new NotSupportedException("Unexpected like read.");
    public virtual Task SaveAsync(CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void ClearChanges() => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task LockSpaceAsync(Guid space, bool writer, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void AddMembers(params SpaceMember[] members) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<InboxRow>> ReadInboxRowsAsync(Guid actor, int limit, InboxPosition? position, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<Guid>> ReadVisibleInboxIdsAsync(Guid[] ids, Guid actor, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<HistoryRow>> ReadHistoryRowsAsync(Guid space, long frontier, long position, bool forward, bool hasCursor, int limit, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(TextMessage value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(SendOperation value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(MessageOutbox value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(ChatSpace value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual void Add(DirectConversation value) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<DirectConversation?> ReadPairAsync(Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<bool> HasSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<ChatSpace?> TrackActiveSpaceAsync(Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<SendOperation?> ReadSendOperationAsync(Guid space, Guid actor, Guid client, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<TextMessage> ReadReplayedMessageAsync(Guid messageId, Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<bool> HasActiveSpaceAsync(Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<TextMessage?> TrackMessageAsync(Guid message, Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<DirectConversation?> ReadPairByUsersAsync(Guid low, Guid high, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
    public virtual Task<ChatSpace?> ReadActiveSpaceAsync(Guid space, CancellationToken cancellationToken) => throw new NotSupportedException("Unexpected persistence operation.");
}
