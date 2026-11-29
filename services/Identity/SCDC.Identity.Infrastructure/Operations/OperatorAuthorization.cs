using Microsoft.Extensions.Configuration;
using SCDC.Modules.Identity.Application;

namespace SCDC.Modules.Identity.Infrastructure.Services;

internal sealed class OperatorAuthorization(IConfiguration configuration) : IOperatorAuthorization
{
    public string? Authorize(OperatorCredential credential, string environment, Guid userId, string action)
    {
        var policy = configuration.GetSection("Modules:Identity:Operator");
        if (!policy.GetValue<bool>("Enabled") || string.IsNullOrWhiteSpace(environment)
            || environment != policy["Environment"] || userId == Guid.Empty
            || credential.CertificateSha256 is not { Length: 64 } || credential.CertificateSha256.Any(c => !Uri.IsHexDigit(c))) return null;
        var grant = policy.GetSection("Grants:" + credential.CertificateSha256.ToUpperInvariant());
        var id = grant["OperatorId"];
        return !string.IsNullOrWhiteSpace(id) && id == id.Trim() && id.Length <= 100 && IdentityInput.IsText(id) && !id.Any(char.IsControl)
            && (grant.GetSection("Actions").Get<string[]>() ?? []).Contains(action, StringComparer.Ordinal)
            && (grant.GetSection("UserIds").Get<Guid[]>() ?? []).Contains(userId) ? id : null;
    }
}
