using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Messaging.Api.Authentication;
using SCDC.Messaging.Application;

namespace SCDC.Messaging.Api.Controllers.Messaging;

[Authorize]
[Route("api/v1/servers/{serverId:guid}/channels/{channelId:guid}/messages")]
public sealed class ChannelMessagesController(
    IChannelMessageHistory history,
    IChannelMessageSender sender,
    IChannelMessageMutator mutator) : ApiControllerBase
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

    [HttpGet("{messageId:guid}/image")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<MessageMedia>> Image(Guid serverId, Guid channelId, Guid messageId,
        [FromServices] IMessageMedia media, CancellationToken token) =>
        FromResult(await media.AccessChannelAsync(new(User.GetUserId(), User.GetSessionId(),
            Guid.Parse(User.FindFirst("sst")!.Value), User.GetAccessExpiresAt()), serverId, channelId, messageId, null, token));

    [HttpPost("{messageId:guid}/feedback")]
    public async Task<ActionResult<MessageMedia>> Feedback(Guid serverId, Guid channelId, Guid messageId,
        [FromQuery, Required] string version, [FromServices] IMessageMedia media, CancellationToken token) =>
        FromResult(await media.AccessChannelAsync(new(User.GetUserId(), User.GetSessionId(),
            Guid.Parse(User.FindFirst("sst")!.Value), User.GetAccessExpiresAt()), serverId, channelId, messageId, version, token));

    [HttpPost]
    [ProducesResponseType<ChannelMessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChannelMessageResponse>> Send(
        Guid serverId,
        Guid channelId,
        SendChannelMessageRequest request,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.SendAsync(
            new(
                User.GetUserId(),
                User.GetSessionId(),
                Guid.Parse(User.FindFirst("sst")!.Value),
                serverId,
                channelId,
                request.ClientMessageId!.Value,
                request.Content,
                User.GetAccessExpiresAt(),
                request.ReplyToMessageId, request.Image, request.Confirmed),
            cancellationToken));

    [HttpPatch("{messageId:guid}")]
    [ProducesResponseType<ChannelMessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChannelMessageResponse>> Edit(
        Guid serverId,
        Guid channelId,
        Guid messageId,
        EditChannelMessageRequest request,
        CancellationToken cancellationToken = default) =>
        FromResult(await mutator.MutateAsync(
            new(
                User.GetUserId(),
                User.GetSessionId(),
                Guid.Parse(User.FindFirst("sst")!.Value),
                serverId,
                channelId,
                messageId,
                request.ExpectedVersion,
                request.Content,
                Delete: false,
                User.GetAccessExpiresAt(), request.Confirmed),
            cancellationToken));

    [HttpDelete("{messageId:guid}")]
    [ProducesResponseType<ChannelMessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChannelMessageResponse>> Delete(
        Guid serverId,
        Guid channelId,
        Guid messageId,
        [FromQuery] string? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        if (Request.Query.ContainsKey("expectedVersion"))
            expectedVersion = Request.Query["expectedVersion"].ToString();

        return FromResult(await mutator.MutateAsync(
            new(
                User.GetUserId(),
                User.GetSessionId(),
                Guid.Parse(User.FindFirst("sst")!.Value),
                serverId,
                channelId,
                messageId,
                expectedVersion,
                Content: null,
                Delete: true,
                User.GetAccessExpiresAt()),
            cancellationToken));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EditChannelMessageRequest(
    [property: JsonConverter(typeof(DmContentConverter))] string? Content,
    string? ExpectedVersion, bool Confirmed = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SendChannelMessageRequest(
    [Required] Guid? ClientMessageId,
    [property: JsonConverter(typeof(DmContentConverter))] string? Content,
    Guid? ReplyToMessageId = null, byte[]? Image = null, bool Confirmed = false);
