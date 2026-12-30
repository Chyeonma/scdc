using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using SCDC.Messaging.Api.Authentication;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Api.Controllers.Messaging;

public abstract class ConversationMessagesController(ITextMessageSender sender, IMessageHistory history, IMessageMutator mutator) : ApiControllerBase
{
    protected abstract ConversationKind Kind { get; }

    [HttpPatch("{conversationId:guid}/messages/{messageId:guid}")]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<MessageResponse>> Edit(Guid conversationId, Guid messageId, EditMessageRequest request,
        CancellationToken token) => FromResult(await mutator.MutateAsync(new(User.GetUserId(), User.GetSessionId(),
            Guid.Parse(User.FindFirst("sst")!.Value), conversationId, messageId, request.ExpectedVersion, request.Content, false, User.GetAccessExpiresAt(), Kind, request.Confirmed), token));

    [HttpDelete("{conversationId:guid}/messages/{messageId:guid}")]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<MessageResponse>> Delete(Guid conversationId, Guid messageId, [FromQuery, Required] string expectedVersion,
        CancellationToken token) => FromResult(await mutator.MutateAsync(new(User.GetUserId(), User.GetSessionId(),
            Guid.Parse(User.FindFirst("sst")!.Value), conversationId, messageId, expectedVersion, null, true, User.GetAccessExpiresAt(), Kind), token));
    [HttpGet("{conversationId:guid}/messages")]
    [ProducesResponseType<MessagePage>(StatusCodes.Status200OK)]
    public async Task<ActionResult<MessagePage>> History(Guid conversationId, [FromQuery, Range(1, 100)] int limit = 50,
        [FromQuery] string? before = null, [FromQuery] string? after = null, [FromQuery] string? through = null,
        CancellationToken cancellationToken = default)
    {
        if (Request.Query.ContainsKey("before")) before = Request.Query["before"].ToString();
        if (Request.Query.ContainsKey("after")) after = Request.Query["after"].ToString();
        if (Request.Query.ContainsKey("through")) through = Request.Query["through"].ToString();
        return FromResult(await history.ReadAsync(new(User.GetUserId(), User.GetSessionId(),
            Guid.Parse(User.FindFirst("sst")!.Value), conversationId, limit, before, after, through, User.GetAccessExpiresAt(), Kind), cancellationToken));
    }
    [HttpGet("{conversationId:guid}/messages/{messageId:guid}/image")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<MessageMedia>> Image(Guid conversationId, Guid messageId,
        [FromServices] IMessageMedia media, CancellationToken token) =>
        FromResult(await media.AccessAsync(new(User.GetUserId(), User.GetSessionId(), Guid.Parse(User.FindFirst("sst")!.Value),
            User.GetAccessExpiresAt()), conversationId, messageId, Kind, null, token));

    [HttpPost("{conversationId:guid}/messages/{messageId:guid}/feedback")]
    public async Task<ActionResult<MessageMedia>> Feedback(Guid conversationId, Guid messageId, [FromQuery, Required] string version,
        [FromServices] IMessageMedia media, CancellationToken token) =>
        FromResult(await media.AccessAsync(new(User.GetUserId(), User.GetSessionId(), Guid.Parse(User.FindFirst("sst")!.Value),
            User.GetAccessExpiresAt()), conversationId, messageId, Kind, version, token));

    [HttpPost("{conversationId:guid}/messages")]
    [RequestSizeLimit(3 * 1024 * 1024)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<MessageResponse>> Send(Guid conversationId, SendMessageRequest request,
        CancellationToken cancellationToken) => FromResult(await sender.SendAsync(new(
            User.GetUserId(), User.GetSessionId(), Guid.Parse(User.FindFirst("sst")!.Value), conversationId,
            request.ClientMessageId!.Value, request.Content, User.GetAccessExpiresAt(), Kind, request.ReplyToMessageId, request.Image, request.Confirmed), cancellationToken));

}

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record EditMessageRequest(
    [property: System.Text.Json.Serialization.JsonConverter(typeof(DmContentConverter))] string? Content,
    [Required] string ExpectedVersion, bool Confirmed = false);

public sealed record SendMessageRequest([Required] Guid? ClientMessageId,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(DmContentConverter))] string? Content,
    Guid? ReplyToMessageId = null, byte[]? Image = null, bool Confirmed = false);

public sealed class DmContentConverter : System.Text.Json.Serialization.JsonConverter<string>
{
    public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options)
    {
        if (reader.TokenType != System.Text.Json.JsonTokenType.String) throw new System.Text.Json.JsonException();
        try { return reader.GetString(); }
        catch (InvalidOperationException) { return "\ud800"; }
    }
    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value);
}
