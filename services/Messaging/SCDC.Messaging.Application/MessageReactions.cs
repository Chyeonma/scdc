using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

public sealed record MessageReaction(string Emoji, int Count, bool ReactedByMe);
public sealed record ReactionScope(Guid SpaceId, ConversationKind? Kind, Guid? ServerId = null);

public interface IMessageReactions
{
    Task<Result<Dictionary<Guid, MessageReaction[]>>> ReadAsync(AuthenticatedSession actor, ReactionScope scope, Guid[] ids, CancellationToken token);
    Task<Result<MessageReaction[]>> SetAsync(AuthenticatedSession actor, ReactionScope scope, Guid id, string emoji, bool added, CancellationToken token);
}

internal interface IMessageReactionData : IMessagingTransactions, IChannelHistoryData
{
    Task<Guid?> ReadLiveAuthorAsync(Guid space, Guid id, CancellationToken token);
    Task SetReactionAsync(Guid id, Guid actor, string emoji, bool added, CancellationToken token);
    Task<Dictionary<Guid, MessageReaction[]>> ReadReactionsAsync(Guid space, Guid[] ids, Guid actor, CancellationToken token);
}

internal sealed class MessageReactions(IMessageReactionData data, IMessagingAuthority access,
    IMessagingChannelAuthority channelAccess, PrivateConversationMembership membership) : IMessageReactions
{
    private static readonly HashSet<string> Options = ["👍", "❤️", "😂", "😮", "😢", "😡", "🔥", "🎉", "🙌", "👀"];

    public Task<Result<Dictionary<Guid, MessageReaction[]>>> ReadAsync(AuthenticatedSession actor, ReactionScope scope, Guid[] ids, CancellationToken token)
        => ids.Length is < 1 or > 100
            ? Task.FromResult(Result.Failure<Dictionary<Guid, MessageReaction[]>>(Error.Validation("Common.ValidationFailed", "Provide 1–100 message IDs.")))
            : RunAsync(actor, scope, false, async () => Result.Success(await data.ReadReactionsAsync(scope.SpaceId, ids, actor.UserId, token)), token);

    public Task<Result<MessageReaction[]>> SetAsync(AuthenticatedSession actor, ReactionScope scope, Guid id, string emoji, bool added, CancellationToken token)
        => !Options.Contains(emoji)
            ? Task.FromResult(Result.Failure<MessageReaction[]>(Error.Validation("Common.ValidationFailed", "Unknown reaction.")))
            : RunAsync(actor, scope, true, async () =>
            {
                var author = await data.ReadLiveAuthorAsync(scope.SpaceId, id, token);
                if (author is null) return Result.Failure<MessageReaction[]>(Missing());
                if (added && author == actor.UserId)
                    return Result.Failure<MessageReaction[]>(Error.Forbidden("SELF_REACTION", "You can only react to other people's messages."));
                await data.SetReactionAsync(id, actor.UserId, emoji, added, token);
                var reactions = await data.ReadReactionsAsync(scope.SpaceId, [id], actor.UserId, token);
                return Result.Success(reactions.GetValueOrDefault(id, []));
            }, token);

    private async Task<Result<T>> RunAsync<T>(AuthenticatedSession actor, ReactionScope scope, bool write,
        Func<Task<Result<T>>> run, CancellationToken token)
    {
        try
        {
            if (scope.ServerId is Guid server)
            {
                var (identity, community) = await channelAccess.AcquireAsync(actor,
                    write ? IdentityPurpose.ChannelSend : IdentityPurpose.ChannelRead, server, scope.SpaceId, token);
                await using var work = await data.BeginChannelAsync(identity, community, token);
                if (await data.LockChannelSpaceAsync(server, scope.SpaceId, write, token) is null)
                    return Result.Failure<T>(Missing());
                var result = await run();
                if (result.IsSuccess) await work.CommitAsync(token);
                return result;
            }

            var permit = await access.AcquireAsync(actor, IdentityPurpose.DmRead, scope.SpaceId, token);
            await using var owner = await data.BeginAsync(permit, token);
            if (await membership.LockAsync(actor.UserId, scope.SpaceId, scope.Kind, write, token) is null)
                return Result.Failure<T>(Missing());
            var response = await run();
            if (response.IsSuccess) await owner.CommitAsync(token);
            return response;
        }
        catch (MessagingAccessFailure error) { return Result.Failure<T>(error.Error); }
        catch (MessagingUnavailableException)
        {
            return Result.Failure<T>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request."));
        }
    }

    private static Error Missing() => Error.NotFound("RESOURCE_NOT_FOUND", "The requested message is not available.");
}
