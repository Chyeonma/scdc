using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Community.Api.Errors;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Community.Api.Controllers.Community;

[Authorize]
[Route("api/v1/servers/{serverId:guid}")]
public sealed class MembershipsController(IMembershipService memberships) : ApiControllerBase
{
    [HttpPost("join")]
    [RequestSizeLimit(1024)]
    [ProducesResponseType(typeof(MembershipView), 200)]
    [ProducesResponseType(typeof(JoinRequestView), 202)]
    public async Task<IActionResult> Join(Guid serverId, CancellationToken ct)
    {
        if (await Request.Body.ReadAsync(new byte[1], ct) != 0)
            return ApiErrorMapper.ToObjectResult(Error.Validation("VALIDATION_FAILED", "Join does not accept a request body."), HttpContext);
        var actor = CommunityHttpActor.Read(this);
        var result = await memberships.JoinAsync(actor, serverId, ct);
        if (result.IsFailure) return ApiErrorMapper.ToObjectResult(result.Error, HttpContext);
        return result.Value.Request is { } request
            ? Accepted($"/api/v1/servers/{serverId}/join-requests/me", request)
            : Ok(result.Value.Membership);
    }

    private Guid Claim(string name) => Guid.TryParse(User.FindFirst(name)?.Value, out var id) ? id
        : throw new InvalidOperationException($"Required claim '{name}' is missing.");
}
