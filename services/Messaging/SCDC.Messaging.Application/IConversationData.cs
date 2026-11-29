using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IConversationData : IMessagingTransactions
{
    Task<DirectConversation?> ReadPairAsync(Guid space, CancellationToken token);
    Task<List<Guid>> ReadMembersAsync(Guid space, CancellationToken token);
    Task LockSpaceAsync(Guid space, bool writer, CancellationToken token);
    Task<ChatSpace?> ReadConversationSpaceAsync(Guid space, bool tracked, CancellationToken token);
    Task<bool> HasGroupAsync(Guid space, CancellationToken token);
    Task<Guid?> ReadMessageAuthorAsync(Guid space, Guid message, CancellationToken token);
    Task<TextMessage?> ReadMessageAsync(Guid space, Guid message, CancellationToken token);
    Task<Dictionary<Guid, MessageReply>> ReadRepliesAsync(Guid space, Guid[] ids, CancellationToken token);
    Task EnsureAccessAsync(IdentityPermit permit, CancellationToken token);
}
