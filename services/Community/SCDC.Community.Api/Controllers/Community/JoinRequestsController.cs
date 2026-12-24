using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Memberships.Application;

namespace SCDC.Community.Api.Controllers.Community;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RequestDecisionBody(string? ExpectedVersion);

[Authorize]
[Route("api/v1/servers/{serverId:guid}/join-requests")]
public sealed class JoinRequestsController(IJoinRequestService requests) : ApiControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<MyJoinRequest>> Mine(Guid serverId, CancellationToken ct)
        => FromResult(await requests.MineAsync(CommunityHttpActor.Read(this), serverId, ct));
    [HttpGet]
    public async Task<ActionResult<CommunityPage<JoinRequestView>>> List(Guid serverId, [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, [FromQuery] string? status = null, CancellationToken ct = default)
        => FromResult(await requests.ListAsync(CommunityHttpActor.Read(this), serverId, limit, cursor, status, ct));
    [HttpPost("{requestId:guid}/approve")]
    [RequestSizeLimit(4096)]
    public async Task<ActionResult<JoinRequestView>> Approve(Guid serverId, Guid requestId, RequestDecisionBody request, CancellationToken ct)
        => FromResult(await requests.ResolveAsync(CommunityHttpActor.Read(this, true), serverId, requestId, request.ExpectedVersion, "approve", ct));
    [HttpPost("{requestId:guid}/reject")]
    [RequestSizeLimit(4096)]
    public async Task<ActionResult<JoinRequestView>> Reject(Guid serverId, Guid requestId, RequestDecisionBody request, CancellationToken ct)
        => FromResult(await requests.ResolveAsync(CommunityHttpActor.Read(this, true), serverId, requestId, request.ExpectedVersion, "reject", ct));
    [HttpDelete("{requestId:guid}")]
    public async Task<ActionResult<JoinRequestView>> Cancel(Guid serverId, Guid requestId, [FromQuery] string? expectedVersion, CancellationToken ct)
        => FromResult(await requests.ResolveAsync(CommunityHttpActor.Read(this), serverId, requestId, expectedVersion, "cancel", ct));
}
