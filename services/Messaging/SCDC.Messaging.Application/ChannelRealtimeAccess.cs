using System.Globalization;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IChannelRealtimeData : IChannelHistoryData
{
    Task<Guid?> ReadMessageAuthorAsync(Guid space, Guid message, CancellationToken token);
    Task<TextMessage?> ReadMessageAsync(Guid space, Guid message, CancellationToken token);
    Task EnsureChannelAccessAsync(IdentityPermit identityPermit, ChannelAccessPermit communityPermit, CancellationToken token);
}

internal sealed record ChannelSubscriptionGrant(
    Guid ServerId,
    Guid ChannelId,
    Guid MembershipId,
    long ChannelAccessEpoch);

internal sealed class ChannelRealtimeAccess(
    IChannelRealtimeData data,
    IMessagingChannelAuthority access,
    IMessagingProfiles profiles,
    TimeProvider clock)
{
    public async Task<Result<ChannelSubscriptionGrant>> AuthorizeAsync(
        AuthenticatedSession actor,
        Guid serverId,
        Guid channelId,
        CancellationToken token,
        Guid? expectedMembershipId = null)
    {
        if (actor.AccessExpiresAt <= clock.GetUtcNow()) return Denied<ChannelSubscriptionGrant>();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var (identityPermit, communityPermit) = await access.AcquireAsync(
                    actor,
                    IdentityPurpose.ChannelRead,
                    serverId,
                    channelId,
                    token,
                    expectedMembershipId);

                await using var owner = await data.BeginChannelAsync(identityPermit, communityPermit, token);
                if (await data.LockChannelSpaceAsync(serverId, channelId, writer: false, token) is null)
                    return Missing<ChannelSubscriptionGrant>();

                await owner.CommitAsync(token);

                var membershipId = communityPermit.Scopes.Single(s => s.Kind == 3).MembershipId;
                var channelAccessEpoch = communityPermit.Scopes.Single(s => s.Kind == 4).Epoch;
                return Result.Success(new ChannelSubscriptionGrant(serverId, channelId, membershipId, channelAccessEpoch));
            }
            catch (MessagingAccessFailure e) when (e.Error.Code == "ACCESS_CHANGED" && attempt == 0)
            {
                // A concurrent fence advanced min_epoch while access may still be valid; re-acquire fresh permits once.
            }
            catch (MessagingAccessFailure e) when (e.Error.Code == "ACCESS_CHANGED" && expectedMembershipId is Guid)
            {
                var disambiguated = await DisambiguateAccessChangedAsync(actor, serverId, channelId, expectedMembershipId, token);
                return Result.Failure<ChannelSubscriptionGrant>(disambiguated.Error);
            }
            catch (MessagingAccessFailure e)
            {
                return MapFailure<ChannelSubscriptionGrant>(e.Error);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return Unavailable<ChannelSubscriptionGrant>();
            }
            catch (MessagingUnavailableException)
            {
                return Unavailable<ChannelSubscriptionGrant>();
            }
        }
    }

    public async Task<bool> WithTypingAccessAsync(AuthenticatedSession actor, Guid serverId, Guid channelId,
        Guid membershipId, Func<CancellationToken, Task>? deliver, CancellationToken token)
    {
        if (actor.AccessExpiresAt <= clock.GetUtcNow()) return false;
        try
        {
            var (identity, community) = await access.AcquireAsync(actor,
                deliver is null ? IdentityPurpose.ChannelSend : IdentityPurpose.ChannelRead,
                serverId, channelId, token, membershipId);
            await using var owner = await data.BeginChannelAsync(identity, community, token);
            if (await data.LockChannelSpaceAsync(serverId, channelId, writer: false, token) is null) return false;
            if (deliver is not null)
            {
                await data.EnsureChannelAccessAsync(identity, community, token);
                using var delivery = CancellationTokenSource.CreateLinkedTokenSource(token);
                delivery.CancelAfter(TimeSpan.FromMilliseconds(500));
                await deliver(delivery.Token).WaitAsync(delivery.Token);
            }
            await owner.CommitAsync(token);
            return true;
        }
        catch (MessagingAccessFailure) { return false; }
        catch (MessagingUnavailableException) { return false; }
    }

    public async Task<Result> DeliverAsync(
        AuthenticatedSession actor,
        Guid serverId,
        Guid channelId,
        Guid expectedMembershipId,
        Guid messageId,
        Func<ChannelMessageResponse, CancellationToken, Task> deliver,
        CancellationToken token,
        IReadOnlyDictionary<Guid, UserSummary>? preloadedProfiles = null,
        Func<Guid, CancellationToken, Task<UserSummary?>>? resolveAuthorProfile = null)
    {
        if (actor.AccessExpiresAt <= clock.GetUtcNow()) return Denied();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Guid? author = null;
                UserSummary? person = null;

                if (preloadedProfiles is not null)
                {
                    var (identityPermit, communityPermit) = await access.AcquireAsync(
                        actor,
                        IdentityPurpose.ChannelRead,
                        serverId,
                        channelId,
                        token,
                        expectedMembershipId);

                    await using var owner = await data.BeginChannelAsync(identityPermit, communityPermit, token);
                    if (await data.LockChannelSpaceAsync(serverId, channelId, writer: false, token) is null)
                        return Missing();

                    var message = await data.ReadMessageAsync(channelId, messageId, token);
                    if (message is null || message.ClientMessageId == Guid.Empty)
                    {
                        await owner.CommitAsync(token);
                        return Result.Success();
                    }

                    if (preloadedProfiles.TryGetValue(message.AuthorUserId, out var cachedPerson))
                    {
                        var response = BuildResponse(message, cachedPerson);
                        await data.EnsureChannelAccessAsync(identityPermit, communityPermit, token);
                        using var delivery = CancellationTokenSource.CreateLinkedTokenSource(token);
                        delivery.CancelAfter(TimeSpan.FromMilliseconds(500));
                        await deliver(response, delivery.Token).WaitAsync(delivery.Token);
                        await owner.CommitAsync(token);
                        return Result.Success();
                    }

                    author = message.AuthorUserId;
                    await owner.CommitAsync(token);
                    await owner.DisposeAsync();
                }
                else
                {
                    {
                        var (identityPermit, communityPermit) = await access.AcquireAsync(
                            actor,
                            IdentityPurpose.ChannelRead,
                            serverId,
                            channelId,
                            token,
                            expectedMembershipId);

                        await using var owner = await data.BeginChannelAsync(identityPermit, communityPermit, token);
                        if (await data.LockChannelSpaceAsync(serverId, channelId, writer: false, token) is null)
                            return Missing();

                        author = await data.ReadMessageAuthorAsync(channelId, messageId, token);
                        await owner.CommitAsync(token);
                    }

                    // If the message row itself does not exist in this channel (or is a system row without author), skip cleanly without revoking the channel.
                    if (author is null) return Result.Success();
                }

                // Independent profile lookup outside any local Messaging DB transaction.
                if (resolveAuthorProfile is not null)
                {
                    person = await resolveAuthorProfile(author.Value, token);
                }
                else
                {
                    var people = await profiles.ReadAsync([author.Value], token);
                    people.TryGetValue(author.Value, out person);
                }

                if (person is null)
                    return Unavailable();

                {
                    var (identityPermit, communityPermit) = await access.AcquireAsync(
                        actor,
                        IdentityPurpose.ChannelRead,
                        serverId,
                        channelId,
                        token,
                        expectedMembershipId);

                    await using var owner = await data.BeginChannelAsync(identityPermit, communityPermit, token);
                    if (await data.LockChannelSpaceAsync(serverId, channelId, writer: false, token) is null)
                        return Missing();

                    var message = await data.ReadMessageAsync(channelId, messageId, token);
                    if (message is null || message.ClientMessageId == Guid.Empty)
                    {
                        await owner.CommitAsync(token);
                        return Result.Success();
                    }

                    var response = BuildResponse(message, person);
                    await data.EnsureChannelAccessAsync(identityPermit, communityPermit, token);
                    using var delivery = CancellationTokenSource.CreateLinkedTokenSource(token);
                    delivery.CancelAfter(TimeSpan.FromMilliseconds(500));
                    await deliver(response, delivery.Token).WaitAsync(delivery.Token);
                    await owner.CommitAsync(token);
                    return Result.Success();
                }
            }
            catch (MessagingAccessFailure e) when (e.Error.Code == "ACCESS_CHANGED" && attempt == 0)
            {
                // Re-acquire fresh permits once if a non-revoking fence landed between AcquireAsync and AdmitAsync.
            }
            catch (MessagingAccessFailure e) when (e.Error.Code == "ACCESS_CHANGED")
            {
                return await DisambiguateAccessChangedAsync(actor, serverId, channelId, expectedMembershipId, token);
            }
            catch (MessagingAccessFailure e)
            {
                return MapFailure(e.Error);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return Unavailable();
            }
            catch (MessagingUnavailableException)
            {
                return Unavailable();
            }
        }
    }

    private async Task<Result> DisambiguateAccessChangedAsync(
        AuthenticatedSession actor,
        Guid serverId,
        Guid channelId,
        Guid? expectedMembershipId,
        CancellationToken token)
    {
        if (expectedMembershipId is null) return Unavailable();
        try
        {
            var (_, communityPermit) = await access.AcquireAsync(
                actor,
                IdentityPurpose.ChannelRead,
                serverId,
                channelId,
                token,
                expectedMembershipId: null);
            var currentMembershipId = communityPermit.Scopes.Single(s => s.Kind == 3).MembershipId;
            return currentMembershipId != expectedMembershipId.Value
                ? Result.Failure(Error.Conflict("ACCESS_CHANGED", "Channel access changed."))
                : Unavailable();
        }
        catch (MessagingAccessFailure nested)
        {
            return nested.Error.Code == "ACCESS_CHANGED" ? Unavailable() : MapFailure(nested.Error);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Unavailable();
        }
        catch (MessagingUnavailableException)
        {
            return Unavailable();
        }
    }

    private static ChannelMessageResponse BuildResponse(TextMessage message, UserSummary person) => new(
        message.Id,
        message.SpaceId,
        person,
        message.ClientMessageId,
        message.ConversationSequence.ToString(CultureInfo.InvariantCulture),
        message.Version.ToString(CultureInfo.InvariantCulture),
        message.DeletedAt is null ? message.Content : null,
        message.CreatedAt,
        message.EditedAt,
        message.DeletedAt, message.Action);

    private static Result MapFailure(Error error) => error.Code switch
    {
        "Common.Unauthorized" => Denied(),
        "ACCOUNT_ACCESS_DENIED" => Result.Failure(Error.Forbidden("ACCOUNT_ACCESS_DENIED", "An active account with verified primary email is required.")),
        "RESOURCE_NOT_FOUND" => Missing(),
        "ACCESS_CHANGED" => Result.Failure(Error.Conflict("ACCESS_CHANGED", "Channel access changed.")),
        "ACCESS_PENDING" => Result.Failure(Error.ServiceUnavailable("ACCESS_PENDING", "Access is being updated.")),
        _ => Unavailable()
    };

    private static Result<T> MapFailure<T>(Error error) => Result.Failure<T>(MapFailure(error).Error);
    private static Result Denied() => Result.Failure(Error.Unauthorized("Common.Unauthorized", "The current session is not available."));
    private static Result<T> Denied<T>() => Result.Failure<T>(Error.Unauthorized("Common.Unauthorized", "The current session is not available."));
    private static Result Missing() => Result.Failure(Error.NotFound("RESOURCE_NOT_FOUND", "The requested channel is not available."));
    private static Result<T> Missing<T>() => Result.Failure<T>(Error.NotFound("RESOURCE_NOT_FOUND", "The requested channel is not available."));
    private static Result Unavailable() => Result.Failure(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm access."));
    private static Result<T> Unavailable<T>() => Result.Failure<T>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm access."));
}

