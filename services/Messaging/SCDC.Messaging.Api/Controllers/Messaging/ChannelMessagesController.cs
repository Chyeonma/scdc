using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Messaging.Api.Authentication;
using SCDC.Messaging.Application;

namespace SCDC.Messaging.Api.Controllers.Messaging;

[Authorize]
[Route("api/v1/servers/{serverId:guid}/channels/{channelId:guid}/messages")]
public sealed class ChannelMessagesController(IChannelMessageHistory history) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<ChannelMessagePage>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChannelMessagePage>> History(
        Guid serverId,
        Guid channelId,
        [FromQuery, Range(1, 100)] int limit = 50,
        [FromQuery] string? before = null,
        [FromQuery] string? after = null,
        [FromQuery] string? through = null,
        CancellationToken cancellationToken = default)
    {
        if (Request.Query.ContainsKey("before")) before = Request.Query["before"].ToString();
        if (Request.Query.ContainsKey("after")) after = Request.Query["after"].ToString();
        if (Request.Query.ContainsKey("through")) through = Request.Query["through"].ToString();

        return FromResult(await history.ReadAsync(
            new(
                User.GetUserId(),
                User.GetSessionId(),
                Guid.Parse(User.FindFirst("sst")!.Value),
                serverId,
                channelId,
                limit,
                before,
                after,
                through,
                User.GetAccessExpiresAt()),
            cancellationToken));
    }
}

