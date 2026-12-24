using System.Numerics;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Modules.Community.Features.Invitations.Application;

internal sealed record InvitationCreationInput(Guid Operation, int? ExpiresInSeconds, int? MaxUses, Guid? Recipient)
{
    public string Kind => Recipient is null ? "create_invite" : "create_member_invitation";
}
internal sealed record InvitationFingerprint(string KeyId, byte[] Hash);
internal sealed record InvitationOperation(Guid ResourceId, byte[] Hash, string KeyId, short FingerprintVersion);
internal interface IInvitationFingerprints
{
    InvitationFingerprint Create(Guid actor, Guid server, InvitationCreationInput input);
    bool Matches(Guid actor, Guid server, InvitationCreationInput input, InvitationOperation operation);
}
internal sealed record InviteSecret(string Hash, string ProtectedToken);
internal interface IInviteSecrets
{
    InviteSecret Create(Guid server, Guid invite);
    string Hash(string? token);
    string Link(Guid server, Guid invite, string? protectedToken);
}
internal sealed record LinkInviteState(InviteView View, string? ProtectedToken)
{
    public bool Exhausted => View.MaxUses is int max && BigInteger.Parse(View.UseCount, System.Globalization.CultureInfo.InvariantCulture) >= max;
    public bool Usable(DateTimeOffset now) => View.RevokedAt is null && (View.ExpiresAt is null || View.ExpiresAt > now) && !Exhausted;
}
internal interface IInvitationQueries
{
    Task<CommunityPage<InviteView>> LinksAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct);
    Task<CommunityPage<MemberInvitationView>> DirectAsync(AccountActor actor, Guid? server, int limit, string? cursor, string? status, CancellationToken ct);
    Task<Guid> LinkServerAsync(AccountActor actor, string hash, CancellationToken ct);
    Task<Guid> RecipientServerAsync(AccountActor actor, Guid invitation, CancellationToken ct);
}
internal interface IInvitationTransactions
{
    Task<IInvitationTransaction> OpenAsync(AccountActor actor, Guid server, bool management, Guid? peer, CancellationToken ct, bool write = true);
}
internal interface IInvitationTransaction : IAdmissionTransaction
{
    Task<InvitationOperation?> FindOperationAsync(InvitationCreationInput input, CancellationToken ct);
    Task RecordOperationAsync(InvitationCreationInput input, InvitationFingerprint fingerprint, Guid resource, CancellationToken ct);
    Task<LinkInviteState?> LinkAsync(Guid invite, CancellationToken ct);
    Task<LinkInviteState?> LinkByHashAsync(string hash, CancellationToken ct);
    Task<InviteView> CreateLinkAsync(Guid invite, InviteSecret secret, int? maxUses, DateTimeOffset now, DateTimeOffset? expires, CancellationToken ct);
    Task RevokeLinkAsync(Guid invite, DateTimeOffset now, CancellationToken ct);
    Task ConsumeLinkAsync(Guid invite, CancellationToken ct);
    Task<ServerSummary> SummaryAsync(CancellationToken ct);
    Task<MembershipView?> MembershipAsync(Guid user, CancellationToken ct);
    Task<MembershipView> AdmitAsync(Guid user, Guid membership, DateTimeOffset now, CancellationToken ct);
    Task CompletePendingAsync(Guid user, Guid membership, DateTimeOffset now, CancellationToken ct);
    Task<MemberInvitationView?> DirectAsync(Guid invitation, CancellationToken ct);
    Task<MemberInvitationView?> PendingDirectAsync(Guid recipient, DateTimeOffset now, CancellationToken ct);
    Task ExpireDirectAsync(Guid recipient, DateTimeOffset now, CancellationToken ct);
    Task<MemberInvitationView> CreateDirectAsync(Guid id, Guid recipient, DateTimeOffset now, CancellationToken ct);
    Task<MemberInvitationView> ResolveDirectAsync(Guid id, string status, string reason, Guid? membership, DateTimeOffset now, CancellationToken ct);
}
