using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Invitations.Application;

internal sealed class MemberInvitationService(IInvitationTransactions transactions, IInvitationQueries queries,
    IInvitationFingerprints fingerprints, TimeProvider clock) : IMemberInvitationService
{
    public Task<Result<CommunityPage<MemberInvitationView>>> ListAsync(AccountActor actor, Guid? server, int limit, string? cursor, string? status, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Page(limit);
            if (status is not (null or "pending" or "accepted" or "rejected" or "cancelled" or "expired"))
                throw AdmissionRules.Invalid("status", "Invalid invitation status.");
            return await queries.DirectAsync(actor, server, limit, cursor, status, ct);
        });
    public Task<Result<CreateMemberInvitationResult>> CreateAsync(AccountActor actor, Guid server, CreateMemberInvitationCommand command, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Operation(command.ClientOperationId);
            if (command.RecipientUserId == Guid.Empty) throw AdmissionRules.Invalid("recipientUserId", "A recipient is required.");
            var input = new InvitationCreationInput(command.ClientOperationId, 604800, null, command.RecipientUserId);
            await using var work = await transactions.OpenAsync(actor, server, true, command.RecipientUserId, ct);
            if (await work.FindOperationAsync(input, ct) is { } operation)
            {
                if (!fingerprints.Matches(actor.UserId, server, input, operation))
                    throw AdmissionRules.Conflict("OPERATION_CONFLICT", "Operation key was used with different data.");
                var replay = await work.DirectAsync(operation.ResourceId, ct) ?? throw AdmissionRules.Missing();
                await work.CommitAsync(ct);
                return new CreateMemberInvitationResult(replay, false);
            }
            if (work.Server.Visibility != 2) throw AdmissionRules.Conflict("PRIVATE_SERVER_REQUIRED", "Direct invitations are only available for private communities.");
            if ((await work.MembershipAsync(command.RecipientUserId, ct))?.Status == "active")
                throw AdmissionRules.Conflict("ALREADY_MEMBER", "This person is already a member.");
            var now = clock.GetUtcNow();
            await work.ExpireDirectAsync(command.RecipientUserId, now, ct);
            var pending = await work.PendingDirectAsync(command.RecipientUserId, now, ct);
            var created = pending ?? await work.CreateDirectAsync(Guid.CreateVersion7(), command.RecipientUserId, now, ct);
            await work.RecordOperationAsync(input, fingerprints.Create(actor.UserId, server, input), created.Id, ct);
            await work.CommitAsync(ct);
            return new CreateMemberInvitationResult(created, pending is null);
        });
    public Task<Result<MembershipView>> AcceptAsync(AccountActor actor, Guid invitation, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            var server = await queries.RecipientServerAsync(actor, invitation, ct);
            await using var work = await transactions.OpenAsync(actor, server, false, null, ct);
            var current = await work.DirectAsync(invitation, ct) ?? throw AdmissionRules.Missing();
            if (current.RecipientUserId != actor.UserId) throw AdmissionRules.Missing();
            var existing = await work.MembershipAsync(actor.UserId, ct);
            if (current.Status == "accepted" && existing?.Status == "active" && existing.MembershipId == current.MembershipId)
            {
                await work.CommitAsync(ct); return existing;
            }
            Pending(current);
            var now = clock.GetUtcNow();
            if (existing?.Status == "active")
            {
                await work.ResolveDirectAsync(invitation, "cancelled", "joined_elsewhere", null, now, ct);
                await work.CompletePendingAsync(actor.UserId, existing.MembershipId, now, ct);
                await work.CommitAsync(ct); return existing;
            }
            var membership = await work.AdmitAsync(actor.UserId, Guid.CreateVersion7(), now, ct);
            await work.ResolveDirectAsync(invitation, "accepted", "recipient_accepted", membership.MembershipId, now, ct);
            await work.CompletePendingAsync(actor.UserId, membership.MembershipId, now, ct);
            await work.CommitAsync(ct);
            return membership;
        });
    public Task<Result<MemberInvitationView>> RejectAsync(AccountActor actor, Guid invitation, string? expectedVersion, CancellationToken ct)
        => ResolveAsync(actor, null, invitation, expectedVersion, ct);
    public Task<Result<MemberInvitationView>> CancelAsync(AccountActor actor, Guid server, Guid invitation, string? expectedVersion, CancellationToken ct)
        => ResolveAsync(actor, server, invitation, expectedVersion, ct);
    private Task<Result<MemberInvitationView>> ResolveAsync(AccountActor actor, Guid? managedServer, Guid invitation, string? expectedVersion, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Version(expectedVersion);
            var server = managedServer ?? await queries.RecipientServerAsync(actor, invitation, ct);
            await using var work = await transactions.OpenAsync(actor, server, managedServer is not null, null, ct);
            var current = await work.DirectAsync(invitation, ct) ?? throw AdmissionRules.Missing();
            if (managedServer is null && current.RecipientUserId != actor.UserId) throw AdmissionRules.Missing();
            AdmissionRules.MatchVersion(current.Version, expectedVersion); Pending(current);
            var result = await work.ResolveDirectAsync(invitation, managedServer is null ? "rejected" : "cancelled",
                managedServer is null ? "recipient_rejected" : "manager_cancelled", null, clock.GetUtcNow(), ct);
            await work.CommitAsync(ct); return result;
        });
    private void Pending(MemberInvitationView invitation)
    {
        if (invitation.Status != "pending" || invitation.ExpiresAt <= clock.GetUtcNow())
            throw AdmissionRules.Conflict("INVITATION_NOT_PENDING", "The invitation is no longer pending.");
        AdmissionRules.Capacity(AdmissionRules.Version(invitation.Version));
    }
}
