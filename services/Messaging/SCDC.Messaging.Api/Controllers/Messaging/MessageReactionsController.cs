using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Messaging.Api.Authentication;
using SCDC.Messaging.Application;
using SCDC.Messaging.Api.Realtime;
using SCDC.Messaging.Domain;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Api.Controllers.Messaging;

[Authorize]
[Route("api/v1/{kind:regex(^(direct|group)$)}-conversations/{spaceId:guid}/messages")]
[Route("api/v1/servers/{serverId:guid}/channels/{spaceId:guid}/messages")]
public sealed class MessageReactionsController(IMessageReactions reactions, GroupChatEvents events) : ApiControllerBase
{
    [HttpGet("reactions")]
    public async Task<ActionResult<Dictionary<Guid, MessageReaction[]>>> Read([FromRoute] Guid spaceId, [FromRoute] Guid? serverId,
        [FromRoute] string? kind, [FromQuery] Guid[] ids, CancellationToken token) =>
        FromResult(await reactions.ReadAsync(Actor(), Scope(spaceId, serverId, kind), ids, token));

    [HttpPut("{id:guid}/reactions")]
    [HttpDelete("{id:guid}/reactions")]
    public async Task<ActionResult<MessageReaction[]>> Set([FromRoute] Guid spaceId, [FromRoute] Guid? serverId, [FromRoute] string? kind,
        [FromRoute] Guid id, [FromQuery] string emoji, CancellationToken token)
    {
        var scope = Scope(spaceId, serverId, kind);
        var result = await reactions.SetAsync(Actor(), scope, id, emoji, HttpMethods.IsPut(Request.Method), token);
        if (result.IsSuccess)
        {
            if (scope.ServerId is null && scope.Kind == ConversationKind.Group)
                await events.LikesChangedAsync(spaceId, id, token);
            await events.ReactionsChangedAsync(spaceId, id, scope.Kind ?? ConversationKind.Direct, scope.ServerId, token);
        }
        return FromResult(result);
    }

    private AuthenticatedSession Actor() =>
        new(User.GetUserId(), User.GetSessionId(), Guid.Parse(User.FindFirst("sst")!.Value), User.GetAccessExpiresAt());

    private static ReactionScope Scope(Guid spaceId, Guid? serverId, string? kind) =>
        new(spaceId, string.Equals(kind, "group", StringComparison.OrdinalIgnoreCase) ? ConversationKind.Group : ConversationKind.Direct, serverId);
}
