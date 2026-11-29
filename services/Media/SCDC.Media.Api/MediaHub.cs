using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SCDC.Media.Application;
using SCDC.Media.Domain;

namespace SCDC.Media.Api;

[Authorize]
public sealed class MediaHub(MediaRegistry registry, IIdentityAuthority authority) : Hub
{
    public async Task<object> RegisterMediaClient(Guid clientInstanceId)
    {
        try
        {
            CallRules.Uuid4(clientInstanceId);
            var claims = Context.User!;
            var id = Guid.Parse(claims.FindFirstValue("sub")!);
            var actor = new MediaActor(id, Guid.Parse(claims.FindFirstValue("sid")!), clientInstanceId,
                Guid.Parse(claims.FindFirstValue("sst")!), new(id, "", ""),
                DateTimeOffset.FromUnixTimeSeconds(long.Parse(claims.FindFirstValue("exp")!)));
            await authority.CheckAsync(actor, Context.ConnectionAborted);
            var user = await authority.ProfileAsync(id, Context.ConnectionAborted);
            registry.Register(Context.ConnectionId, actor with { User = user });
            return new { registered = true, clientInstanceId };
        }
        catch (MediaProblem problem) { throw new HubException(problem.Code); }
    }
    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Disconnected(Context.ConnectionId); return base.OnDisconnectedAsync(exception);
    }
}
public sealed class MediaUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User?.FindFirstValue("sub");
}
