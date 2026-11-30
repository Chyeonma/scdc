using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Invitations.Application;

public sealed record InviteView(Guid Id, Guid ServerId, Guid CreatedByUserId, DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt, DateTimeOffset? RevokedAt, int? MaxUses, string UseCount, string Version);
public sealed record InviteCreationResult(InviteView Invite, string? InviteUrl);
public sealed record CreateInviteResult(InviteCreationResult Result, bool Created);
public sealed record InviteLink(string InviteUrl);
public sealed record InvitePreview(ServerSummary Server, DateTimeOffset? ExpiresAt, int? RemainingUses);
public sealed record CreateInviteCommand(Guid ClientOperationId, int? ExpiresInSeconds, int? MaxUses);
public sealed record CreateMemberInvitationCommand(Guid ClientOperationId, Guid RecipientUserId);
public sealed record MemberInvitationView(Guid Id, ServerSummary Server, Guid RecipientUserId, Guid CreatedByUserId,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string Status, string? Reason, Guid? MembershipId,
    DateTimeOffset? ResolvedAt, string Version);
public sealed record CreateMemberInvitationResult(MemberInvitationView Invitation, bool Created);
public interface ILinkInvitationService
{
    Task<Result<CommunityPage<InviteView>>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct);
    Task<Result<CreateInviteResult>> CreateAsync(AccountActor actor, Guid server, CreateInviteCommand command, CancellationToken ct);
    Task<Result<InviteLink>> CopyAsync(AccountActor actor, Guid server, Guid invite, CancellationToken ct);
    Task<Result> RevokeAsync(AccountActor actor, Guid server, Guid invite, string? expectedVersion, CancellationToken ct);
    Task<Result<InvitePreview>> PreviewAsync(AccountActor actor, string? token, CancellationToken ct);
    Task<Result<MembershipView>> JoinAsync(AccountActor actor, string? token, CancellationToken ct);
}
public interface IMemberInvitationService
{
    Task<Result<CommunityPage<MemberInvitationView>>> ListAsync(AccountActor actor, Guid? server, int limit, string? cursor, string? status, CancellationToken ct);
    Task<Result<CreateMemberInvitationResult>> CreateAsync(AccountActor actor, Guid server, CreateMemberInvitationCommand command, CancellationToken ct);
    Task<Result<MembershipView>> AcceptAsync(AccountActor actor, Guid invitation, CancellationToken ct);
    Task<Result<MemberInvitationView>> RejectAsync(AccountActor actor, Guid invitation, string? expectedVersion, CancellationToken ct);
    Task<Result<MemberInvitationView>> CancelAsync(AccountActor actor, Guid server, Guid invitation, string? expectedVersion, CancellationToken ct);
}
