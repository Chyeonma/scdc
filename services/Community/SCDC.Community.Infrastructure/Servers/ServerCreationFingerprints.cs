using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Infrastructure.Idempotency;

namespace SCDC.Modules.Community.Infrastructure.Servers;

internal sealed class ServerCreationFingerprints(IOptionsMonitor<CommunityOptions> options) : IServerCreationFingerprints
{
    public ServerCreationFingerprint Create(Guid actor, ServerCreationInput input) => WithKeys(() =>
    {
        var keys = options.CurrentValue.Operations;
        var key = keys.ActiveKeyId;
        return new ServerCreationFingerprint(key, OperationFingerprint.Compute(keys.GetKey(key), actor,
            input.Operation, input.Name, input.Description, input.Visibility));
    });
    public bool Matches(Guid actor, ServerCreationInput input, ServerCreationOperation operation) => WithKeys(() =>
    {
        var key = options.CurrentValue.Operations.GetKey(operation.KeyId);
        var hash = OperationFingerprint.Compute(key, actor, input.Operation, input.Name, input.Description, input.Visibility, operation.FingerprintVersion);
        return CryptographicOperations.FixedTimeEquals(hash, operation.Fingerprint);
    });
    private static T WithKeys<T>(Func<T> action)
    {
        try { return action(); }
        catch (FingerprintKeyUnavailableException)
        { throw new ServerCreationFailure(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation key is unavailable.")); }
    }
}
