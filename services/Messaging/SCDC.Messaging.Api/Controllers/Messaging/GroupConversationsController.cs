using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.Messaging.Api.Authentication;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Application;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Api.Controllers.Messaging;

[Authorize]
[Route("api/v1/group-conversations")]
public sealed class GroupConversationsController(CreateGroupHandler create, ListGroupsHandler list,
    ManageGroupHandler manage, ITextMessageSender sender, IMessageHistory history, IMessageMutator mutator)
    : ConversationMessagesController(sender, history, mutator)
{
    protected override ConversationKind Kind => ConversationKind.Group;

    [HttpPost]
    public async Task<ActionResult<GroupSummary>> Create(CreateGroupRequest request, CancellationToken token) =>
        FromResult(await create.HandleAsync(new(Actor(), request.Id, request.Name, request.MemberIds), token));

    [HttpGet("{conversationId:guid}/call-members")]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<CallRoster>> CallMembers(Guid conversationId, CancellationToken token) =>
        FromResult(await list.CallMembersAsync(Actor(), conversationId, token));

    [HttpGet]
    public async Task<ActionResult<GroupPage>> List([FromQuery, Range(1, 50)] int limit = 20, [FromQuery] Guid? cursor = null,
        CancellationToken token = default) =>
        FromResult(await list.HandleAsync(new(Actor(), limit, cursor), token));

    [HttpPatch("{id:guid}")]
    public async Task<ActionResult<GroupSummary>> Rename(Guid id, RenameGroupRequest request, CancellationToken token) =>
        FromResult(await manage.RenameAsync(Actor(), id, request.Name, request.ExpectedName, token));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken token) =>
        FromNoContentResult(await manage.DeleteAsync(Actor(), id, token));

    private AuthenticatedSession Actor() => new(User.GetUserId(), User.GetSessionId(),
        Guid.Parse(User.FindFirst("sst")!.Value), User.GetAccessExpiresAt());
}

public sealed record CreateGroupRequest(Guid Id, string? Name, IReadOnlyList<Guid>? MemberIds);
public sealed record RenameGroupRequest(string? Name, string? ExpectedName);
