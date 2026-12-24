using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Community.Api.Errors;

namespace SCDC.Community.Api.Controllers.Community;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateInviteRequest
{
    public Guid ClientOperationId { get; init; }
    public int? ExpiresInSeconds { get; init; } = 604800;
    public int? MaxUses { get; init; }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InviteTokenRequest(string? Token);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateMemberInvitationRequest(Guid ClientOperationId, Guid RecipientUserId);

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/servers/{serverId:guid}/invites")]
public sealed class ServerInvitesController(ILinkInvitationService invitations) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CommunityPage<InviteView>>> List(Guid serverId, [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, CancellationToken ct = default)
        => FromResult(await invitations.ListAsync(CommunityHttpActor.Read(this), serverId, limit, cursor, ct));
    [HttpPost]
    [RequestSizeLimit(4096)]
    [ProducesResponseType(typeof(InviteCreationResult), 201)]
    [ProducesResponseType(typeof(InviteCreationResult), 200)]
    public async Task<ActionResult<InviteCreationResult>> Create(Guid serverId, CreateInviteRequest request, CancellationToken ct)
    {
        var result = await invitations.CreateAsync(CommunityHttpActor.Read(this, true), serverId,
            new(request.ClientOperationId, request.ExpiresInSeconds, request.MaxUses), ct);
        if (result.IsFailure) return ApiErrorMapper.ToObjectResult(result.Error, HttpContext);
        Response.Headers.Location = $"/api/v1/servers/{serverId}/invites/{result.Value.Result.Invite.Id}/link";
        return result.Value.Created ? StatusCode(201, result.Value.Result) : Ok(result.Value.Result);
    }
    [HttpGet("{inviteId:guid}/link")]
    public async Task<ActionResult<InviteLink>> Copy(Guid serverId, Guid inviteId, CancellationToken ct)
        => FromResult(await invitations.CopyAsync(CommunityHttpActor.Read(this), serverId, inviteId, ct));
    [HttpDelete("{inviteId:guid}")]
    public async Task<IActionResult> Revoke(Guid serverId, Guid inviteId, [FromQuery] string? expectedVersion, CancellationToken ct)
        => FromNoContentResult(await invitations.RevokeAsync(CommunityHttpActor.Read(this, true), serverId, inviteId, expectedVersion, ct));
}

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/invites")]
public sealed class InvitesController(ILinkInvitationService invitations) : ApiControllerBase
{
    [HttpPost("preview")]
    [RequestSizeLimit(4096)]
    public async Task<ActionResult<InvitePreview>> Preview(InviteTokenRequest request, CancellationToken ct)
        => FromResult(await invitations.PreviewAsync(CommunityHttpActor.Read(this), request.Token, ct));
    [HttpPost("join")]
    [RequestSizeLimit(4096)]
    public async Task<ActionResult<MembershipView>> Join(InviteTokenRequest request, CancellationToken ct)
        => FromResult(await invitations.JoinAsync(CommunityHttpActor.Read(this), request.Token, ct));
}

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/servers/{serverId:guid}/member-invitations")]
public sealed class ServerMemberInvitationsController(IMemberInvitationService invitations) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CommunityPage<MemberInvitationView>>> List(Guid serverId, [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, [FromQuery] string? status = null, CancellationToken ct = default)
        => FromResult(await invitations.ListAsync(CommunityHttpActor.Read(this), serverId, limit, cursor, status, ct));
    [HttpPost]
    [RequestSizeLimit(4096)]
    [ProducesResponseType(typeof(MemberInvitationView), 201)]
    [ProducesResponseType(typeof(MemberInvitationView), 200)]
    public async Task<ActionResult<MemberInvitationView>> Create(Guid serverId, CreateMemberInvitationRequest request, CancellationToken ct)
    {
        var result = await invitations.CreateAsync(CommunityHttpActor.Read(this, true), serverId, new(request.ClientOperationId, request.RecipientUserId), ct);
        if (result.IsFailure) return ApiErrorMapper.ToObjectResult(result.Error, HttpContext);
        return result.Value.Created ? StatusCode(201, result.Value.Invitation) : Ok(result.Value.Invitation);
    }
    [HttpDelete("{invitationId:guid}")]
    public async Task<ActionResult<MemberInvitationView>> Cancel(Guid serverId, Guid invitationId, [FromQuery] string? expectedVersion, CancellationToken ct)
        => FromResult(await invitations.CancelAsync(CommunityHttpActor.Read(this, true), serverId, invitationId, expectedVersion, ct));
}

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/member-invitations")]
public sealed class MemberInvitationsController(IMemberInvitationService invitations) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CommunityPage<MemberInvitationView>>> List([FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, [FromQuery] string? status = null, CancellationToken ct = default)
        => FromResult(await invitations.ListAsync(CommunityHttpActor.Read(this), null, limit, cursor, status, ct));
    [HttpPost("{invitationId:guid}/accept")]
    [RequestSizeLimit(1024)]
    public async Task<ActionResult<MembershipView>> Accept(Guid invitationId, CancellationToken ct)
    {
        if (await Request.Body.ReadAsync(new byte[1], ct) != 0)
            return ApiErrorMapper.ToObjectResult(Error.Validation("VALIDATION_FAILED", "Accept does not accept a request body."), HttpContext);
        return FromResult(await invitations.AcceptAsync(CommunityHttpActor.Read(this), invitationId, ct));
    }
    [HttpPost("{invitationId:guid}/reject")]
    [RequestSizeLimit(4096)]
    public async Task<ActionResult<MemberInvitationView>> Reject(Guid invitationId, RequestDecisionBody request, CancellationToken ct)
        => FromResult(await invitations.RejectAsync(CommunityHttpActor.Read(this), invitationId, request.ExpectedVersion, ct));
}
