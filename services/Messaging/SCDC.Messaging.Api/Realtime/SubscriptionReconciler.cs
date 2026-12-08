using SCDC.Messaging.Application;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Api.Realtime;

internal sealed class SubscriptionReconciler(IServiceScopeFactory scopes, ConversationRegistry registry, IHubContext<ChatHub> hub, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.WhenAll(registry.Snapshot().Select(entry => CheckAsync(entry, token)));
            await Task.Delay(1000, token);
        }
    }
    private async Task CheckAsync(ConversationRegistry.Connection entry, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, entry.Aborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var entered = false;
        try
        {
            await entry.Gate.WaitAsync(deadline.Token); entered = true;
            if (entry.Closed || entry.Aborted.IsCancellationRequested) return;
            if (entry.Actor.AccessExpiresAt <= clock.GetUtcNow())
            {
                // The transport credential expired, not necessarily the refresh session.
                // Close it and let the SDK obtain a fresh credential for REST recovery.
                entry.ClearAll(); entry.Closed = true; entry.Abort(); return;
            }
            await using var scope = scopes.CreateAsyncScope();
            var session = await scope.ServiceProvider.GetRequiredService<IAuthenticatedSessionReader>().ReadAsync(entry.Actor, deadline.Token).WaitAsync(deadline.Token);
            if (!session.Allowed)
            {
                await RevokeConnectionAsync(entry, session.Reason, deadline.Token);
                return;
            }
            foreach (var space in entry.Spaces.ToArray())
            {
                await using var check = scopes.CreateAsyncScope();
                var access = await check.ServiceProvider.GetRequiredService<ConversationAccess>().AuthorizeAsync(entry.Actor, space, deadline.Token).WaitAsync(deadline.Token);
                if (access.IsSuccess) continue;
                if (access.Error.Code == "AUTHORITY_UNAVAILABLE") throw new InvalidOperationException();
                if (access.Error.Code is "Common.Unauthorized" or "ACCOUNT_ACCESS_DENIED")
                {
                    await RevokeConnectionAsync(entry, access.Error.Code == "ACCOUNT_ACCESS_DENIED" ? "account_unavailable" : "session_revoked", deadline.Token);
                    return;
                }
                entry.Spaces.Remove(space);
                await hub.Clients.Client(entry.Id).SendAsync("AccessRevoked", new { scope = "conversation", conversationId = space, reason = "access_removed" }, deadline.Token);
            }
            foreach (var sub in entry.Channels.Values.ToArray())
            {
                await using var check = scopes.CreateAsyncScope();
                var access = await check.ServiceProvider.GetRequiredService<ChannelRealtimeAccess>()
                    .AuthorizeAsync(entry.Actor, sub.ServerId, sub.ChannelId, deadline.Token, sub.MembershipId)
                    .WaitAsync(deadline.Token);
                if (access.IsSuccess)
                {
                    entry.Channels[sub.ChannelId] = new(access.Value.ServerId, access.Value.ChannelId, access.Value.MembershipId, access.Value.ChannelAccessEpoch, 0);
                    continue;
                }
                if (access.Error.Code == "AUTHORITY_UNAVAILABLE") throw new InvalidOperationException();
                if (access.Error.Code == "ACCESS_PENDING")
                {
                    // Allow 1 grace tick (~1s) for an active FENCING operation to commit before failing closed well inside the 5s DEC-083 budget.
                    if (sub.PendingTicks >= 1) throw new InvalidOperationException();
                    entry.Channels[sub.ChannelId] = sub with { PendingTicks = sub.PendingTicks + 1 };
                    continue;
                }
                if (access.Error.Code is "Common.Unauthorized" or "ACCOUNT_ACCESS_DENIED")
                {
                    await RevokeConnectionAsync(entry, access.Error.Code == "ACCOUNT_ACCESS_DENIED" ? "account_unavailable" : "session_revoked", deadline.Token);
                    return;
                }
                var revokeReason = access.Error.Code == "ACCESS_CHANGED" ? "membership_left" : "permission_changed";
                entry.Channels.Remove(sub.ChannelId);
                await hub.Clients.Client(entry.Id).SendAsync("ChannelAccessRevoked", new
                {
                    eventId = Guid.CreateVersion7(),
                    serverId = sub.ServerId,
                    channelId = (Guid?)sub.ChannelId,
                    membershipId = sub.MembershipId,
                    reason = revokeReason
                }, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { if (entered) entry.ClearAll(); entry.Closed = true; entry.Abort(); } // Cannot confirm authority: stop routing.
        finally { if (entered) entry.Gate.Release(); }
    }

    private async Task RevokeConnectionAsync(ConversationRegistry.Connection entry, string? reason, CancellationToken token)
    {
        var channels = entry.Channels.Values.ToArray();
        entry.ClearAll();
        entry.Closed = true;
        var channelReason = reason == "account_unavailable" ? "account_unavailable" : "session_revoked";
        try
        {
            foreach (var sub in channels)
            {
                await hub.Clients.Client(entry.Id).SendAsync("ChannelAccessRevoked", new
                {
                    eventId = Guid.CreateVersion7(),
                    serverId = sub.ServerId,
                    channelId = (Guid?)sub.ChannelId,
                    membershipId = sub.MembershipId,
                    reason = channelReason
                }, token);
            }
            await hub.Clients.Client(entry.Id).SendAsync("AccessRevoked", new
            {
                scope = reason == "account_unavailable" ? "user" : "session",
                conversationId = (Guid?)null,
                reason = reason ?? "session_revoked"
            }, token);
        }
        finally { entry.Abort(); }
    }
}
