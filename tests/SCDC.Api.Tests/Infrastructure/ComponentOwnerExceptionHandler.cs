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
        if (!context.Request.Path.StartsWithSegments("/api/v1/servers")
            && !context.Request.Path.StartsWithSegments("/api/v1/invites")
            && !context.Request.Path.StartsWithSegments("/api/v1/member-invitations")) return ValueTask.FromResult(false);
        var handler = ActivatorUtilities.CreateInstance<CommunityApi::SCDC.Community.Api.Errors.GlobalExceptionHandler>(context.RequestServices);
        return handler.TryHandleAsync(context, exception, token);
    }
}
