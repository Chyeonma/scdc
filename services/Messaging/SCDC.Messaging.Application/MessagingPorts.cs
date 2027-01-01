using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal sealed class MessagingAccessFailure(Error error) : Exception("Messaging access could not be confirmed.")
{
    public Error Error { get; } = error;
}
internal class MessagingUnavailableException(Exception inner) : Exception("Messaging persistence is temporarily unavailable.", inner);
internal sealed class MessagingTransactionTimeoutException(Exception inner) : MessagingUnavailableException(inner);
internal sealed class MessagingLockContentionException(Exception inner) : MessagingUnavailableException(inner);
internal sealed class DirectConversationRaceException(Exception inner) : Exception("The direct conversation was created concurrently.", inner);
internal interface IMessagingAuthority
{
    Task<IdentityPermit> AcquireAsync(AuthenticatedSession actor, IdentityPurpose purpose, Guid resource,
        CancellationToken ct, Guid? peer = null, Guid? operation = null);
}
internal interface IMessagingProfiles
{
    Task<IReadOnlyDictionary<Guid, UserSummary>> ReadAsync(IEnumerable<Guid> ids, CancellationToken ct);
}
internal interface IMessageFingerprints
{
    string ActiveKeyId { get; }
    byte[]? Compute(string keyId, Guid space, Guid author, Guid client, string content);
}
internal interface IMessagingCursorProtection
{
    string Protect(string purpose, string value);
    string Unprotect(string purpose, string value);
}
internal interface IMessagingTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
}
internal sealed record InboxPosition(DateTimeOffset? Activity, Guid Id);
internal sealed record InboxRow(ChatSpace Space, DirectConversation Pair);
internal sealed record HistoryRow(Guid Id, Guid SpaceId, Guid? AuthorId, Guid? ClientId, long ConversationSequence,
    int Version, string? Content, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, DateTimeOffset? DeletedAt, Guid? ReplyToMessageId = null, string? Moderation = null);
