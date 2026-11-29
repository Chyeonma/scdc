using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;

namespace SCDC.Modules.Messaging.Application;

internal sealed class GroupMessageLikes(IGroupMessageData data, IMessagingAuthority access) : IGroupMessageLikes
{
    public Task<Result<MessageLikes>> ReadAsync(GroupMessageLikeRequest request, CancellationToken token) => RunAsync(request, null, token);
    public Task<Result<MessageLikes>> SetAsync(GroupMessageLikeRequest request, bool liked, CancellationToken token) => RunAsync(request, liked, token);
    private async Task<Result<MessageLikes>> RunAsync(GroupMessageLikeRequest request, bool? liked, CancellationToken token)
    {
        try
        {
            var permit = await access.AcquireAsync(request.Actor, IdentityPurpose.DmRead, request.ConversationId, token);
            await using var owner = await data.BeginAsync(permit, token);
            if (!await data.LockGroupMemberAsync(request.Actor.UserId, request.ConversationId, liked.HasValue, token)
                || !await data.HasLiveMessageAsync(request.ConversationId, request.MessageId, token))
                return Result.Failure<MessageLikes>(Error.NotFound("RESOURCE_NOT_FOUND", "The requested message is not available."));
            if (liked.HasValue) await data.SetLikeAsync(request.MessageId, request.Actor.UserId, liked.Value, token);
            var counts = await data.ReadLikesAsync([request.MessageId], request.Actor.UserId, token);
            await owner.CommitAsync(token);
            return Result.Success(counts.GetValueOrDefault(request.MessageId, new MessageLikes(0, false)));
        }
        catch (MessagingAccessFailure e) { return Result.Failure<MessageLikes>(e.Error); }
        catch (MessagingUnavailableException) { return Result.Failure<MessageLikes>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request.")); }
    }
}
