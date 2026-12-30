using SCDC.Messaging.Application;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Api.Realtime;

public sealed class GroupChatEvents(ConversationRegistry registry, IServiceScopeFactory scopes,
    IHubContext<ChatHub> hub, ILogger<GroupChatEvents> logger)
{
    internal Task TypingAsync(Guid conversationId, Guid userId, ConversationKind kind, CancellationToken token) =>
        PublishAsync(conversationId, kind == ConversationKind.Group ? "GroupTyping" : "DirectTyping",
            new { conversationId, userId }, userId, token, kind);

    internal Task ChannelTypingAsync(Guid serverId, Guid channelId, Guid userId, CancellationToken token) =>
        PublishAsync(channelId, "ChannelTyping", new { serverId, channelId, userId }, userId, token, serverId: serverId);

    public Task LikesChangedAsync(Guid conversationId, Guid messageId, CancellationToken token) =>
        PublishAsync(conversationId, "GroupLikesChanged", new { conversationId, messageId }, null, token);

    public Task ReactionsChangedAsync(Guid spaceId, Guid messageId, ConversationKind kind, Guid? serverId, CancellationToken token) =>
        PublishAsync(
            spaceId,
            "MessageReactionsChanged",
            new
            {
                conversationId = serverId is null ? spaceId : (Guid?)null,
                serverId,
                channelId = serverId is not null ? spaceId : (Guid?)null,
                messageId
            },
            null,
            token,
            kind,
            serverId);

    private async Task PublishAsync(Guid conversationId, string method, object payload, Guid? exceptUser, CancellationToken token,
        ConversationKind kind = ConversationKind.Group, Guid? serverId = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        foreach (var entry in registry.Snapshot())
        {
            if (budget.IsCancellationRequested) return;
            if (entry.Actor.UserId == exceptUser || entry.Aborted.IsCancellationRequested) continue;
            try
            {
                await entry.Gate.WaitAsync(budget.Token);
                try
                {
                    if (entry.Closed) continue;
                    ConversationRegistry.ChannelSubscription? channel = null;
                    if (serverId is Guid server)
                    {
                        if (!entry.Channels.TryGetValue(conversationId, out channel) || channel.ServerId != server) continue;
                    }
                    else if (!entry.HasSpace(conversationId)) continue;
                    using var recipient = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, entry.Aborted);
                    await using var scope = scopes.CreateAsyncScope();
                    if (!(await scope.ServiceProvider.GetRequiredService<IAuthenticatedSessionReader>()
                        .ReadAsync(entry.Actor, recipient.Token)).Allowed) continue;
                    if (channel is not null)
                    {
                        await scope.ServiceProvider.GetRequiredService<ChannelRealtimeAccess>().WithTypingAccessAsync(
                            entry.Actor, channel.ServerId, channel.ChannelId, channel.MembershipId,
                            ct => hub.Clients.Client(entry.Id).SendAsync(method, payload, ct), recipient.Token);
                    }
                    else
                    {
                        await scope.ServiceProvider.GetRequiredService<ConversationAccess>().DeliverAsync(entry.Actor, conversationId, null,
                            (_, ct) => hub.Clients.Client(entry.Id).SendAsync(method, payload, ct), recipient.Token, kind);
                    }
                }
                finally { entry.Gate.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { logger.LogDebug("Chat notification was skipped for {EventType}.", method); }
        }
    }
}
