using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Memberships.Application;

internal sealed record MembershipJoinSnapshot(short JoinMode, int ServerVersion, int AccessVersion, MembershipView? Existing);
internal sealed record JoinedMembership(MembershipView Membership, int ServerVersion, int AccessVersion);
internal interface IMembershipJoinTransactions
{
    Task<IMembershipJoinTransaction> OpenAsync(AccountActor actor, Guid server, CancellationToken ct);
}
internal interface IMembershipJoinTransaction : IAsyncDisposable
{
    MembershipJoinSnapshot Snapshot { get; }
    Task<JoinedMembership> PersistAsync(Guid membership, DateTimeOffset now, CancellationToken ct);
    Task AppendJoinedAsync(JoinedMembership joined, CancellationToken ct);
    Task<JoinRequestView?> FindPendingAsync(CancellationToken ct);
    Task<JoinRequestView> CreateRequestAsync(Guid request, DateTimeOffset now, CancellationToken ct);
    Task CompletePendingAsync(Guid membership, DateTimeOffset now, CancellationToken ct);
    Task CommitAsync(CancellationToken ct);
}
internal sealed class MembershipRequestFailure(Error error) : Exception
{
    public Error Error { get; } = error;
}
