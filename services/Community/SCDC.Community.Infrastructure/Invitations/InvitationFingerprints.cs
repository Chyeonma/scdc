using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Infrastructure.Idempotency;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed class InvitationFingerprints(IOptionsMonitor<CommunityOptions> options) : IInvitationFingerprints
{
    public InvitationFingerprint Create(Guid actor, Guid server, InvitationCreationInput input) => WithKeys(() =>
    {
        var keys = options.CurrentValue.Operations; var id = keys.ActiveKeyId;
        return new InvitationFingerprint(id, OperationFingerprint.ComputeInvitation(keys.GetKey(id), actor, server, input));
    });
    public bool Matches(Guid actor, Guid server, InvitationCreationInput input, InvitationOperation operation) => WithKeys(() =>
        CryptographicOperations.FixedTimeEquals(operation.Hash, OperationFingerprint.ComputeInvitation(
            options.CurrentValue.Operations.GetKey(operation.KeyId), actor, server, input, operation.FingerprintVersion)));
    private static T WithKeys<T>(Func<T> action)
    {
        try { return action(); }
        catch (FingerprintKeyUnavailableException)
        { throw new AdmissionFailure(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation key is unavailable.")); }
    }
}
