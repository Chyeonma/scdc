using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;

namespace SCDC.Modules.Community.Infrastructure.Invitations;

internal sealed class InviteSecrets(IDataProtectionProvider provider, IKeyManager keys,
    IOptions<CommunityOptions> options) : IInviteSecrets
{
    private IDataProtector Protector(Guid server, Guid invite)
        => provider.CreateProtector("Community.InviteSecret.v1", server.ToString("D"), invite.ToString("D"));
    public InviteSecret Create(Guid server, Guid invite) => WithKey(() =>
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var envelope = Protector(server, invite).Protect(token);
        RequirePersistedKey(envelope);
        return new InviteSecret(Hash(token), envelope);
    });
    public string Hash(string? token)
    {
        // Canonical 32-byte base64url only; no token or derived secret in errors/logs.
        try
        {
            if (token is null || token.Length != 43) throw LinkInvitationService.InvalidLink();
            var raw = WebEncoders.Base64UrlDecode(token);
            if (raw.Length != 32 || WebEncoders.Base64UrlEncode(raw) != token) throw LinkInvitationService.InvalidLink();
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
        }
        catch (FormatException) { throw LinkInvitationService.InvalidLink(); }
    }
    public string Link(Guid server, Guid invite, string? protectedToken) => WithKey(() =>
    {
        if (protectedToken is null) throw Unavailable();
        RequirePersistedKey(protectedToken);
        var token = Protector(server, invite).Unprotect(protectedToken);
        _ = Hash(token);
        return options.Value.Invitations.PublicOrigin.TrimEnd('/') + "/invite#token=" + token;
    });
    private void RequirePersistedKey(string protectedToken)
    {
        // Data Protection payload header: 4-byte magic followed by the key UUID.
        // Inspect the persisted ring, even if this provider still caches a deleted key.
        var bytes = WebEncoders.Base64UrlDecode(protectedToken);
        if (bytes.Length < 20) throw Unavailable();
        var id = new Guid(bytes.AsSpan(4, 16));
        if (!keys.GetAllKeys().Any(key => key.KeyId == id && !key.IsRevoked)) throw Unavailable();
    }
    private static AdmissionFailure Unavailable() => new(Error.ServiceUnavailable("INVITE_KEY_UNAVAILABLE",
        "The invitation secret key is unavailable. No replacement invitation was created."));
    private static T WithKey<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or XmlException or FormatException)
        { throw Unavailable(); }
    }
}
