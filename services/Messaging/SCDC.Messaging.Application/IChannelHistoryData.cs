using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IMessagingChannelAuthority
{
    Task<(IdentityPermit Identity, ChannelAccessPermit Community)> AcquireAsync(
        AuthenticatedSession actor,
        IdentityPurpose purpose,
        Guid serverId,
        Guid channelId,
        CancellationToken ct,
        Guid? expectedMembershipId = null,
        Guid? operation = null);
}

internal interface IChannelHistoryData
{
    Task<IMessagingTransaction> BeginChannelAsync(
        IdentityPermit identityPermit,
        ChannelAccessPermit communityPermit,
        CancellationToken cancellationToken);
    Task<ChatSpace?> LockChannelSpaceAsync(
        Guid serverId,
        Guid channelId,
        bool writer,
        CancellationToken cancellationToken);
    Task<List<HistoryRow>> ReadHistoryRowsAsync(
        Guid space,
        long frontier,
        long position,
        bool forward,
        bool hasCursor,
        int limit,
        CancellationToken cancellationToken);
}

