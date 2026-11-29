using System.Globalization;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Memberships.Application;

internal sealed class MembershipService(IMembershipJoinTransactions transactions, TimeProvider clock) : IMembershipService
{
    public async Task<Result<MembershipView>> JoinAsync(AccountActor actor, Guid serverId, CancellationToken ct)
    {
        try
        {
            await using var transaction = await transactions.OpenAsync(actor, serverId, ct);
            var state = transaction.Snapshot;
            if (state.Existing?.Status == "active")
            {
                await transaction.CommitAsync(ct);
                return Result.Success(state.Existing);
            }
            if (state.JoinMode != 1)
                throw new MembershipRequestFailure(Error.Conflict("JOIN_APPROVAL_REQUIRED", "This community requires approval to join."));
            if (state.ServerVersion == int.MaxValue || state.AccessVersion == int.MaxValue
                || state.Existing?.Version == int.MaxValue.ToString(CultureInfo.InvariantCulture))
                throw new MembershipRequestFailure(Error.Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached."));
            var membership = Guid.CreateVersion7();
            var joined = await transaction.PersistAsync(membership, clock.GetUtcNow(), ct);
            await transaction.AppendJoinedAsync(joined, ct);
            await transaction.CommitAsync(ct);
            return Result.Success(joined.Membership);
        }
        catch (MembershipRequestFailure failure) { return Result.Failure<MembershipView>(failure.Error); }
    }
}
