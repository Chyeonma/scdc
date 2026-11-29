using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Modules.Messaging.Application;

namespace SCDC.Modules.Messaging.Infrastructure.Security;

internal sealed class MessagingCursorProtection([FromKeyedServices("Messaging.Cursors")] IDataProtectionProvider provider) : IMessagingCursorProtection
{
    public string Protect(string purpose, string value) => provider.CreateProtector(purpose).Protect(value);
    public string Unprotect(string purpose, string value) => provider.CreateProtector(purpose).Unprotect(value);
}
