using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Community.Api.Errors;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Servers.Application;

namespace SCDC.Community.Api.Controllers.Community;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateServerRequest(Guid ClientOperationId, string? Name, string? Description, string? Visibility = "public");
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateServerRequest(string? ExpectedVersion, JsonElement Name, JsonElement Description, JsonElement Visibility);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateJoinModeRequest(string? ExpectedVersion, string? JoinMode);

[Authorize]
[Route("api/v1/servers")]
public sealed class ServersController(IServerService servers) : ApiControllerBase
{
    private AccountActor Actor => CommunityHttpActor.Read(this,false);
    private Guid Claim(string name) => Guid.TryParse(User.FindFirst(name)?.Value, out var id) ? id
        : throw new InvalidOperationException($"Required claim '{name}' is missing.");

    [HttpPost]
    [RequestSizeLimit(16_384)]
    [ProducesResponseType(typeof(ServerDetail), 201)]
    [ProducesResponseType(typeof(ServerDetail), 200)]
    public async Task<ActionResult<ServerDetail>> Create(CreateServerRequest request, CancellationToken ct)
    {
        var result = await servers.CreateAsync(Actor, new(request.ClientOperationId, request.Name, request.Description, request.Visibility), ct);
        if (result.IsFailure)
            return ApiErrorMapper.ToObjectResult(result.Error, HttpContext);
        var location = $"/api/v1/servers/{result.Value.Server.Id}";
        if (result.Value.Created)
            return Created(location, result.Value.Server);
        Response.Headers.Location = location;
        return Ok(result.Value.Server);
    }
    [HttpGet]
    public async Task<ActionResult<MyServerPage>> List([FromQuery] int limit = 20, [FromQuery] string? cursor = null, CancellationToken ct = default)
        => FromResult(await servers.ListAsync(Actor, limit, cursor, ct));
    [HttpGet("search")]
    public async Task<ActionResult<ServerPage>> Search([FromQuery] string? q = null, [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, CancellationToken ct = default)
        => FromResult(await servers.SearchAsync(Actor, q, limit, cursor, ct));
    [HttpGet("{serverId:guid}")]
    [ProducesResponseType(typeof(ServerDetail), 200)]
    public async Task<ActionResult<ServerSummary>> Get(Guid serverId, CancellationToken ct)
        => FromResult(await servers.GetAsync(Actor, serverId, ct));
    [HttpGet("{serverId:guid}/membership/me")]
    public async Task<ActionResult<MembershipView>> Membership(Guid serverId, CancellationToken ct)
        => FromResult(await servers.GetMembershipAsync(Actor, serverId, ct));

    [HttpPatch("{serverId:guid}")]
    [RequestSizeLimit(16_384)]
    public async Task<ActionResult<ServerDetail>> Update(Guid serverId, UpdateServerRequest request, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var hasName = request.Name.ValueKind != JsonValueKind.Undefined;
        var hasDescription = request.Description.ValueKind != JsonValueKind.Undefined;
        var hasVisibility = request.Visibility.ValueKind != JsonValueKind.Undefined;
        if (hasName && request.Name.ValueKind != JsonValueKind.String) errors["name"] = ["Name must be a string."];
        if (hasDescription && request.Description.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) errors["description"] = ["Description must be a string or null."];
        if (hasVisibility && request.Visibility.ValueKind != JsonValueKind.String) errors["visibility"] = ["Visibility must be a string."];
        if (errors.Count != 0) return ApiErrorMapper.ToObjectResult(new SCDC.BuildingBlocks.Application.Results.ValidationError("VALIDATION_FAILED", "Invalid server data.", errors), HttpContext);
        return FromResult(await servers.UpdateAsync(CommunityHttpActor.Read(this, true), serverId,
            new(request.ExpectedVersion, hasName, hasName ? request.Name.GetString() : null,
                hasDescription, hasDescription ? request.Description.GetString() : null,
                hasVisibility, hasVisibility ? request.Visibility.GetString() : null), ct));
    }
    [HttpPatch("{serverId:guid}/join-mode")]
    [RequestSizeLimit(4096)]
    public async Task<ActionResult<ServerDetail>> JoinMode(Guid serverId, UpdateJoinModeRequest request, CancellationToken ct)
        => FromResult(await servers.UpdateJoinModeAsync(CommunityHttpActor.Read(this, true), serverId,
            new(request.ExpectedVersion, request.JoinMode), ct));
}
