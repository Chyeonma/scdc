using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IGroupData
{
    Task<IMessagingTransaction> BeginAsync(IReadOnlyList<IdentityPermit> permits, CancellationToken token);
    Task<bool> IsOwnedGroupAsync(Guid id, Guid actor, CancellationToken token);
    Task<bool> TryInsertGroupSpaceAsync(Guid id, Guid actor, DateTimeOffset now, CancellationToken token);
    void Add(GroupConversation group);
    void AddMembers(params SpaceMember[] members);
    Task SaveAsync(CancellationToken token);
    Task<GroupSummary?> ReadMemberGroupAsync(Guid actor, Guid id, CancellationToken token);
    Task<List<Guid>> ReadActiveMembersAsync(Guid id, CancellationToken token);
    Task<List<Guid>> ReadAllMembersAsync(Guid id, CancellationToken token);
    Task<List<GroupSummary>> ListMemberGroupsAsync(Guid actor, Guid? after, int count, CancellationToken token);
    Task RenameAsync(Guid id, string name, CancellationToken token);
}
internal interface IGroupMessageData : IMessagingTransactions
{
    Task<bool> LockGroupMemberAsync(Guid actor, Guid space, bool write, CancellationToken token);
    Task<Guid?> ReadLiveAuthorAsync(Guid space, Guid message, CancellationToken token);
    Task SetReactionAsync(Guid message, Guid actor, string emoji, bool added, CancellationToken token);
    Task<Dictionary<Guid, MessageLikes>> ReadLikesAsync(Guid[] messages, Guid actor, CancellationToken token);
}
internal interface IGroupAccessData
{
    Task<ChatSpace?> LockGroupAsync(Guid actor, Guid space, bool write, CancellationToken token);
    Task<Dictionary<Guid, MessageReply>> ReadRepliesAsync(Guid space, Guid[] ids, CancellationToken token);
    Task<Dictionary<Guid, MessageLikes>> ReadLikesAsync(Guid[] messages, Guid actor, CancellationToken token);
}
