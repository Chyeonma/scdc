using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

public sealed record CreateGroup(AuthenticatedSession Actor, Guid Id, string? Name, IReadOnlyList<Guid>? MemberIds);
public sealed record ListGroups(AuthenticatedSession Actor, int Limit, Guid? After);
public sealed record GroupSummary(Guid Id, string Name, Guid OwnerUserId, int MemberCount,
    DateTimeOffset CreatedAt, string LastSequence, DateTimeOffset? LastActivityAt);
public sealed record CallRoster(Guid Id, string Name, IReadOnlyList<Guid> Members);
public sealed record GroupPage(IReadOnlyList<GroupSummary> Items, Guid? NextCursor);

public sealed class ManageGroupHandler
{
    private readonly IGroupData data;
    private readonly IMessagingAuthority access;
    private readonly PrivateConversationMembership membership;
    private readonly TimeProvider clock;

    internal ManageGroupHandler(IGroupData data, IMessagingAuthority access, PrivateConversationMembership membership, TimeProvider clock)
        => (this.data, this.access, this.membership, this.clock) = (data, access, membership, clock);

    public Task<Result<GroupSummary>> RenameAsync(AuthenticatedSession actor, Guid id, string? name, string? expectedName, CancellationToken token)
    {
        name = name?.Trim();
        if (name is null || name.Length is < 1 or > 100 || name.Any(char.IsControl) || TextContent.Validate(name).Error is not null)
            return Task.FromResult(Result.Failure<GroupSummary>(Error.Validation("Common.ValidationFailed", "Provide a valid group name of 1–100 characters.")));
        var nextName = name;
        return RunAsync(actor, id, async (group, _) =>
        {
            if (group.Name == nextName) return Result.Success(group);
            if (group.Name != expectedName)
                return Result.Failure<GroupSummary>(Error.Conflict("GROUP_CHANGED", "Reload the group before changing its name."));
            await data.RenameAsync(id, nextName, token);
            return Result.Success(group with { Name = nextName });
        }, token);
    }

    public Task<Result<bool>> DeleteAsync(AuthenticatedSession actor, Guid id, CancellationToken token)
        => RunAsync(actor, id, async (_, space) =>
        {
            space.Status = 3;
            space.DeletedAt = clock.GetUtcNow();
            await data.SaveAsync(token);
            return Result.Success(true);
        }, token);

    private async Task<Result<T>> RunAsync<T>(AuthenticatedSession actor, Guid id,
        Func<GroupSummary, ChatSpace, Task<Result<T>>> action, CancellationToken token)
    {
        try
        {
            var permit = await access.AcquireAsync(actor, IdentityPurpose.DmRead, id, token);
            await using var work = await data.BeginAsync([permit], token);
            var active = await membership.LockAsync(actor.UserId, id, ConversationKind.Group, true, token);
            var group = active is null ? null : await data.ReadMemberGroupAsync(actor.UserId, id, token);
            if (active is null || group is null)
                return Result.Failure<T>(Error.NotFound("RESOURCE_NOT_FOUND", "The requested group is not available."));
            if (group.OwnerUserId != actor.UserId)
                return Result.Failure<T>(Error.Forbidden("GROUP_OWNER_REQUIRED", "Only the group owner can make this change."));
            var result = await action(group, active.Space);
            if (result.IsSuccess) await work.CommitAsync(token);
            return result;
        }
        catch (MessagingAccessFailure error) { return Result.Failure<T>(error.Error); }
        catch (MessagingUnavailableException)
        {
            return Result.Failure<T>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request."));
        }
    }
}

public sealed class CreateGroupHandler
{
    private readonly IGroupData data;
    private readonly IMessagingAuthority access;
    private readonly TimeProvider clock;
    internal CreateGroupHandler(IGroupData data, IMessagingAuthority access, TimeProvider clock)
    { this.data = data; this.access = access; this.clock = clock; }

    public async Task<Result<GroupSummary>> HandleAsync(CreateGroup command, CancellationToken token)
    {
        var members = command.MemberIds;
        var name = command.Name?.Trim();
        if (command.Id.Version != 4 || name is null || name.Length is < 1 or > 100 || name.Any(char.IsControl)
            || TextContent.Validate(name).Error is not null
            || members is null || members.Count < 2 || members.Count >= GroupConversation.MaxMembers
            || members.Any(id => id == Guid.Empty || id == command.Actor.UserId) || members.Distinct().Count() != members.Count)
        {
            return Result.Failure<GroupSummary>(Error.Validation("Common.ValidationFailed",
                "Provide a UUID v4, a group name of 1–100 characters, and 2–9 distinct people other than yourself."));
        }

        try
        {
            var replay = await data.IsOwnedGroupAsync(command.Id, command.Actor.UserId, token);
            // Acquire concurrently so nine recipients share one bounded network round trip.
            var permits = replay
                ? new[] { await access.AcquireAsync(command.Actor, IdentityPurpose.DmRead, command.Id, token, operation: command.Id) }
                : await Task.WhenAll(members.Select(peer => access.AcquireAsync(command.Actor, IdentityPurpose.DmOpenNew,
                    command.Id, token, peer: peer, operation: command.Id)));
            await using var owner = await data.BeginAsync(permits, token);
            var expected = members.Append(command.Actor.UserId).ToHashSet();
            var now = clock.GetUtcNow();
            if (!replay && await data.TryInsertGroupSpaceAsync(command.Id, command.Actor.UserId, now, token))
            {
                data.Add(new GroupConversation { SpaceId = command.Id, Name = name, OwnerUserId = command.Actor.UserId,
                    MaxMemberCount = GroupConversation.MaxMembers, CreatedAt = now });
                data.AddMembers(expected.Select(user => new SpaceMember { SpaceId = command.Id, UserId = user,
                    JoinedAt = now, MemberRole = user == command.Actor.UserId ? (short)3 : (short)1 }).ToArray());
                await data.SaveAsync(token);
            }
            var group = await data.ReadMemberGroupAsync(command.Actor.UserId, command.Id, token);
            if (group is null || group.OwnerUserId != command.Actor.UserId)
                return Result.Failure<GroupSummary>(Error.NotFound("RESOURCE_NOT_FOUND", "The requested conversation is not available."));
            if (group.Name != name || !expected.SetEquals(await data.ReadAllMembersAsync(command.Id, token)))
                return Result.Failure<GroupSummary>(Error.Conflict("OPERATION_CONFLICT", "This ID was used for a different group."));
            await owner.CommitAsync(token);
            return Result.Success(group);
        }
        catch (MessagingAccessFailure e) { return Result.Failure<GroupSummary>(e.Error); }
        catch (MessagingUnavailableException) { return Result.Failure<GroupSummary>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request.")); }
    }
}

public sealed class ListGroupsHandler
{
    private readonly IGroupData data;
    private readonly IMessagingAuthority access;
    internal ListGroupsHandler(IGroupData data, IMessagingAuthority access) { this.data = data; this.access = access; }

    public async Task<Result<CallRoster>> CallMembersAsync(AuthenticatedSession actor, Guid id, CancellationToken token)
    {
        try
        {
            var permit = await access.AcquireAsync(actor, IdentityPurpose.DmRead, id, token);
            await using var owner = await data.BeginAsync([permit], token);
            var group = await data.ReadMemberGroupAsync(actor.UserId, id, token);
            if (group is null)
                return Result.Failure<CallRoster>(Error.NotFound("RESOURCE_NOT_FOUND", "Group unavailable."));
            var ids = await data.ReadActiveMembersAsync(id, token);
            await owner.CommitAsync(token);
            return Result.Success(new CallRoster(id, group.Name, ids));
        }
        catch (MessagingAccessFailure e) { return Result.Failure<CallRoster>(e.Error); }
        catch (MessagingUnavailableException) { return Result.Failure<CallRoster>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "Cannot verify membership.")); }
    }

    public async Task<Result<GroupPage>> HandleAsync(ListGroups query, CancellationToken token)
    {
        if (query.Limit is < 1 or > 50 || query.After == Guid.Empty)
            return Result.Failure<GroupPage>(Error.Validation("Common.ValidationFailed", "Use a limit from 1 to 50 and a valid cursor."));
        try
        {
            var permit = await access.AcquireAsync(query.Actor, IdentityPurpose.DmRead, query.Actor.UserId, token);
            await using var owner = await data.BeginAsync([permit], token);
            var rows = await data.ListMemberGroupsAsync(query.Actor.UserId, query.After, query.Limit + 1, token);
            var items = rows.Take(query.Limit).ToArray();
            await owner.CommitAsync(token);
            return Result.Success(new GroupPage(items, rows.Count > query.Limit ? items[^1].Id : null));
        }
        catch (MessagingAccessFailure e) { return Result.Failure<GroupPage>(e.Error); }
        catch (MessagingUnavailableException) { return Result.Failure<GroupPage>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request.")); }
    }
}
