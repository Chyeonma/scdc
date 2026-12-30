namespace SCDC.Messaging.Application;

internal sealed record OutboxClaim(
    Guid Id,
    string EventType,
    Guid SpaceId,
    Guid MessageId,
    Guid? ServerId,
    Guid LeaseToken,
    int Attempt,
    DateTimeOffset LeaseExpiresAt);

internal interface IOutboxStore
{
    Task<OutboxClaim?> ClaimAsync(int leaseSeconds, Guid? spaceId, CancellationToken token);
    Task CompleteAsync(OutboxClaim claim, string? error, CancellationToken token);
    Task<int> PrunePublishedAsync(int retentionSeconds, int batchSize, CancellationToken token);
}
