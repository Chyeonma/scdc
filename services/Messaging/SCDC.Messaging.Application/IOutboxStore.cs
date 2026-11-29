namespace SCDC.Messaging.Application;

internal sealed record OutboxClaim(Guid Id, Guid SpaceId, Guid MessageId, Guid LeaseToken, int Attempt, DateTimeOffset LeaseExpiresAt);
internal interface IOutboxStore
{
    Task<OutboxClaim?> ClaimAsync(int leaseSeconds, Guid? spaceId, CancellationToken token);
    Task CompleteAsync(OutboxClaim claim, string? error, CancellationToken token);
}
