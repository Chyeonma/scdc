extern alias CommunityApi;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace SCDC.Api.Tests.Infrastructure;

// The component facade hosts Community controllers for regressions only.
// Their pending-operation responses belong to Community's actual HTTP adapter.
internal sealed class ComponentOwnerExceptionHandler : IExceptionHandler
{
    public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)
    {
        var path = context.Request.Path;
        var isServer = path.StartsWithSegments("/api/v1/servers", out var remaining);
        var isInvite = path.StartsWithSegments("/api/v1/invites")
            || path.StartsWithSegments("/api/v1/member-invitations");
        if (!isServer && !isInvite) return ValueTask.FromResult(false);
        if (isServer)
        {
            var parts = remaining.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts is { Length: >= 4 }
                && string.Equals(parts[1], "channels", StringComparison.OrdinalIgnoreCase)
                && string.Equals(parts[3], "messages", StringComparison.OrdinalIgnoreCase))
                return ValueTask.FromResult(false);
        }
        var handler = ActivatorUtilities.CreateInstance<CommunityApi::SCDC.Community.Api.Errors.GlobalExceptionHandler>(context.RequestServices);
        return handler.TryHandleAsync(context, exception, token);
    }
}
