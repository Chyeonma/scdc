using System.Numerics;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Invitations.Application;

internal sealed class LinkInvitationService(IInvitationTransactions transactions, IInvitationQueries queries,
    IInvitationFingerprints fingerprints, IInviteSecrets secrets, TimeProvider clock) : ILinkInvitationService
{
    public Task<Result<CommunityPage<InviteView>>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () => { AdmissionRules.Page(limit); return await queries.LinksAsync(actor, server, limit, cursor, ct); });

    public Task<Result<CreateInviteResult>> CreateAsync(AccountActor actor, Guid server, CreateInviteCommand command, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Operation(command.ClientOperationId);
            if (command.ExpiresInSeconds is not (null or 3600 or 86400 or 604800))
                throw AdmissionRules.Invalid("expiresInSeconds", "Choose one hour, one day, seven days, or no expiry.");
            if (command.MaxUses is <= 0) throw AdmissionRules.Invalid("maxUses", "Max uses must be positive or null.");
            var input = new InvitationCreationInput(command.ClientOperationId, command.ExpiresInSeconds, command.MaxUses, null);
            await using var work = await transactions.OpenAsync(actor, server, true, null, ct);
            if (await work.FindOperationAsync(input, ct) is { } operation)
            {
                if (!fingerprints.Matches(actor.UserId, server, input, operation))
                    throw AdmissionRules.Conflict("OPERATION_CONFLICT", "Operation key was used with different data.");
                var current = await work.LinkAsync(operation.ResourceId, ct) ?? throw AdmissionRules.Missing();
                var url = current.Usable(clock.GetUtcNow()) ? secrets.Link(server, current.View.Id, current.ProtectedToken) : null;
                await work.CommitAsync(ct);
                return new CreateInviteResult(new(current.View, url), false);
            }
            var fingerprint = fingerprints.Create(actor.UserId, server, input);
            var id = Guid.CreateVersion7(); var now = clock.GetUtcNow();
            var secret = secrets.Create(server, id);
            var created = await work.CreateLinkAsync(id, secret, command.MaxUses, now,
                command.ExpiresInSeconds is int seconds ? now.AddSeconds(seconds) : null, ct);
            await work.RecordOperationAsync(input, fingerprint, id, ct);
            var link = secrets.Link(server, id, secret.ProtectedToken);
            await work.CommitAsync(ct);
            return new CreateInviteResult(new(created, link), true);
        });

    public Task<Result<InviteLink>> CopyAsync(AccountActor actor, Guid server, Guid invite, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            await using var work = await transactions.OpenAsync(actor, server, true, null, ct, write: false);
            var current = await work.LinkAsync(invite, ct) ?? throw AdmissionRules.Missing();
            ValidateUsable(current);
            var link = secrets.Link(server, invite, current.ProtectedToken);
            await work.CommitAsync(ct);
            return new InviteLink(link);
        });
    public async Task<Result> RevokeAsync(AccountActor actor, Guid server, Guid invite, string? expectedVersion, CancellationToken ct)
    {
        var result = await AdmissionRules.ExecuteAsync(async () =>
        {
            AdmissionRules.Version(expectedVersion);
            await using var work = await transactions.OpenAsync(actor, server, true, null, ct);
            var current = await work.LinkAsync(invite, ct) ?? throw AdmissionRules.Missing();
            AdmissionRules.MatchVersion(current.View.Version, expectedVersion);
            if (current.View.RevokedAt is null)
            {
                AdmissionRules.Capacity(AdmissionRules.Version(current.View.Version));
                await work.RevokeLinkAsync(invite, clock.GetUtcNow(), ct);
            }
            await work.CommitAsync(ct); return true;
        });
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error);
    }
    public Task<Result<InvitePreview>> PreviewAsync(AccountActor actor, string? token, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            var hash = secrets.Hash(token); var server = await queries.LinkServerAsync(actor, hash, ct);
            await using var work = await transactions.OpenAsync(actor, server, false, null, ct, write: false);
            var current = await work.LinkByHashAsync(hash, ct) ?? throw InvalidLink();
            ValidateUsable(current);
            var summary = await work.SummaryAsync(ct);
            int? remaining = current.View.MaxUses is int max ? checked((int)(max - BigInteger.Parse(current.View.UseCount, System.Globalization.CultureInfo.InvariantCulture))) : null;
            await work.CommitAsync(ct);
            return new InvitePreview(summary, current.View.ExpiresAt, remaining);
        });
    public Task<Result<MembershipView>> JoinAsync(AccountActor actor, string? token, CancellationToken ct)
        => AdmissionRules.ExecuteAsync(async () =>
        {
            var hash = secrets.Hash(token); var server = await queries.LinkServerAsync(actor, hash, ct);
            await using var work = await transactions.OpenAsync(actor, server, false, null, ct);
            var current = await work.LinkByHashAsync(hash, ct) ?? throw InvalidLink();
            ValidateUsable(current);
            var now = clock.GetUtcNow();
            var existing = await work.MembershipAsync(actor.UserId, ct);
            var membership = existing?.Status == "active" ? existing
                : await work.AdmitAsync(actor.UserId, Guid.CreateVersion7(), now, ct);
            if (existing?.Status != "active") await work.ConsumeLinkAsync(current.View.Id, ct);
            await work.CompletePendingAsync(actor.UserId, membership.MembershipId, now, ct);
            await work.CommitAsync(ct);
            return membership;
        });
    private void ValidateUsable(LinkInviteState state)
    {
        if (state.View.RevokedAt is not null || state.View.ExpiresAt is { } expiry && expiry <= clock.GetUtcNow()) throw InvalidLink();
        if (state.Exhausted) throw AdmissionRules.Conflict("INVITE_EXHAUSTED", "This invitation has no remaining uses.");
    }
    internal static AdmissionFailure InvalidLink() => new(Error.Validation("INVITE_INVALID", "The invitation is invalid or no longer usable."));
}
