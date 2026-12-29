using System.Collections.Concurrent;
using SCDC.Messaging.Application;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Api.Realtime;

public sealed class OutboxDispatcher(IServiceScopeFactory scopes, ConversationRegistry registry,
    IHubContext<ChatHub> hub, IConfiguration configuration, IHostEnvironment environment, ILogger<OutboxDispatcher> logger, TimeProvider clock) : BackgroundService
{
    private const int MaxDispatchConcurrency = 8;
    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(5);
    private string? ControlDirectory => environment.IsDevelopment() ? configuration["Modules:Messaging:Dispatcher:DevelopmentControlDirectory"] : null;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (!configuration.GetValue("Modules:Messaging:Dispatcher:Enabled", true)) return;
        var nextPruneAt = DateTimeOffset.MinValue;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (ControlDirectory is { } directory && File.Exists(Path.Combine(directory, "pause")))
                {
                    var nonce = await File.ReadAllTextAsync(Path.Combine(directory, "pause"), token);
                    var temporary = Path.Combine(directory, "pause-ack.tmp");
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { nonce, acknowledgedAt = DateTimeOffset.UtcNow }), token);
                    File.Move(temporary, Path.Combine(directory, "pause-ack.json"), true);
                    await Task.Delay(100, token);
                }
                else
                {
                    var worked = await DispatchOnceAsync(token);
                    var now = clock.GetUtcNow();
                    if (now >= nextPruneAt)
                    {
                        nextPruneAt = now.Add(PruneInterval);
                        await TryPrunePublishedAsync(token);
                    }
                    if (!worked) await Task.Delay(100, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Provider/transport exceptions can include private data. Record only fixed codes and exception type.
                logger.LogWarning("Outbox loop deferred {ErrorCode} {ExceptionType}", "DISPATCH_UNAVAILABLE", ex.GetType().Name);
                await Task.Delay(1000, token);
            }
        }
    }

    private async Task TryPrunePublishedAsync(CancellationToken token)
    {
        var retentionDays = configuration.GetValue("Modules:Messaging:Dispatcher:RetentionDays", 7);
        var batchSize = Math.Clamp(configuration.GetValue("Modules:Messaging:Dispatcher:PruneBatchSize", 500), 1, 5000);
        if (retentionDays <= 0) return;

        try
        {
            var retentionSeconds = (int)Math.Min(int.MaxValue, TimeSpan.FromDays(retentionDays).TotalSeconds);
            await using var scope = scopes.CreateAsyncScope();
            var deleted = await scope.ServiceProvider.GetRequiredService<IOutboxStore>().PrunePublishedAsync(retentionSeconds, batchSize, token);
            if (deleted > 0)
                logger.LogInformation("Outbox retention pruned {DeletedCount} events", deleted);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning("Outbox prune skipped {ErrorCode} {ExceptionType}", "DISPATCH_UNAVAILABLE", ex.GetType().Name);
        }
    }

    public async Task<bool> DispatchOnceAsync(CancellationToken token = default, Guid? conversationId = null)
    {
        OutboxClaim? claim;
        await using (var scope = scopes.CreateAsyncScope())
            claim = await scope.ServiceProvider.GetRequiredService<IOutboxStore>().ClaimAsync(
                Math.Clamp(configuration.GetValue("Modules:Messaging:Dispatcher:LeaseSeconds", 15), 1, 60), conversationId, token);
        if (claim is null) return false;
        try
        {
            // Optional Development-only process barrier, outside the API/product flow. Used to
            // kill a real worker after its committed claim and prove expired-lease recovery.
            if (ControlDirectory is { } directory && File.Exists(Path.Combine(directory, "hold-" + claim.Id)))
            {
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, "claimed-" + claim.Id + ".json"),
                    JsonSerializer.Serialize(new { eventId = claim.Id, claim.SpaceId, claim.MessageId, claim.LeaseToken, claim.LeaseExpiresAt }), token);
                while (File.Exists(Path.Combine(directory, "hold-" + claim.Id))) await Task.Delay(50, token);
            }

            var isChannelEvent = claim.EventType == "Messaging.ChannelMessageChanged";
            var candidates = registry.Snapshot().Where(entry =>
                !entry.Closed
                && !entry.Aborted.IsCancellationRequested
                && (isChannelEvent
                    ? entry.Channels.TryGetValue(claim.SpaceId, out var sub) && (claim.ServerId is not Guid srv || sub.ServerId == srv)
                    : entry.HasSpace(claim.SpaceId)))
                .ToArray();

            var profileCache = new ConcurrentDictionary<Guid, UserSummary>();
            using var profileGate = new SemaphoreSlim(1, 1);

            async Task<UserSummary?> ResolveAuthorAsync(Guid authorId, CancellationToken ct)
            {
                if (profileCache.TryGetValue(authorId, out var existing))
                    return existing;
                await profileGate.WaitAsync(ct);
                try
                {
                    if (profileCache.TryGetValue(authorId, out existing))
                        return existing;
                    await using var profileScope = scopes.CreateAsyncScope();
                    var people = await profileScope.ServiceProvider.GetRequiredService<IMessagingProfiles>()
                        .ReadAsync([authorId], ct);
                    if (people.TryGetValue(authorId, out var loaded))
                    {
                        profileCache[authorId] = loaded;
                        return loaded;
                    }
                    return null;
                }
                finally
                {
                    profileGate.Release();
                }
            }

            await Parallel.ForEachAsync(
                candidates,
                new ParallelOptions { MaxDegreeOfParallelism = MaxDispatchConcurrency, CancellationToken = token },
                async (entry, dispatchToken) =>
                {
                    await entry.Gate.WaitAsync(dispatchToken);
                    try
                    {
                        ConversationRegistry.ChannelSubscription? channelSub = null;
                        if (entry.Closed || entry.Aborted.IsCancellationRequested) return;
                        if (isChannelEvent)
                        {
                            if (!entry.Channels.TryGetValue(claim.SpaceId, out channelSub)) return;
                            if (claim.ServerId is Guid eventServerId && channelSub.ServerId != eventServerId) return;
                        }
                        else if (!entry.HasSpace(claim.SpaceId)) return;

                        if (entry.Actor.AccessExpiresAt <= clock.GetUtcNow().AddMilliseconds(1500))
                        {
                            entry.ClearAll(); entry.Closed = true; entry.Abort(); return;
                        }
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(dispatchToken, entry.Aborted);
                        deadline.CancelAfter(TimeSpan.FromSeconds(2));
                        await using var scope = scopes.CreateAsyncScope();
                        // Redis admission and the recipient's local permit/fence are both mandatory.
                        var currentSession = await scope.ServiceProvider.GetRequiredService<IAuthenticatedSessionReader>().ReadAsync(entry.Actor, deadline.Token);
                        if (!currentSession.Allowed)
                        {
                            await RevokeConnectionAsync(entry, currentSession.Reason, deadline.Token);
                            return;
                        }

                        if (isChannelEvent)
                        {
                            var sub = channelSub!;
                            var channelAccess = await scope.ServiceProvider.GetRequiredService<ChannelRealtimeAccess>().DeliverAsync(
                                entry.Actor,
                                sub.ServerId,
                                sub.ChannelId,
                                sub.MembershipId,
                                claim.MessageId,
                                (message, deliveryToken) => hub.Clients.Client(entry.Id).SendAsync(
                                    "ChannelMessageChanged",
                                    new { eventId = claim.Id, serverId = sub.ServerId, channelId = sub.ChannelId, message },
                                    deliveryToken),
                                deadline.Token,
                                profileCache,
                                ResolveAuthorAsync);
                            if (channelAccess.IsFailure)
                            {
                                if (channelAccess.Error.Code is "AUTHORITY_UNAVAILABLE" or "ACCESS_PENDING")
                                    throw new InvalidOperationException("DISPATCH_UNAVAILABLE");
                                if (channelAccess.Error.Code is "Common.Unauthorized" or "ACCOUNT_ACCESS_DENIED")
                                {
                                    var session = await scope.ServiceProvider.GetRequiredService<IAuthenticatedSessionReader>().ReadAsync(entry.Actor, deadline.Token);
                                    var reason = channelAccess.Error.Code == "ACCOUNT_ACCESS_DENIED" ? "account_unavailable" : session.Reason;
                                    await RevokeConnectionAsync(entry, reason, deadline.Token);
                                    return;
                                }
                                var revokeReason = channelAccess.Error.Code == "ACCESS_CHANGED" ? "membership_left" : "permission_changed";
                                entry.Channels.TryRemove(sub.ChannelId, out _);
                                await hub.Clients.Client(entry.Id).SendAsync("ChannelAccessRevoked", new
                                {
                                    eventId = Guid.CreateVersion7(),
                                    serverId = sub.ServerId,
                                    channelId = (Guid?)sub.ChannelId,
                                    membershipId = sub.MembershipId,
                                    reason = revokeReason
                                }, deadline.Token);
                            }
                            return;
                        }

                        var access = await scope.ServiceProvider.GetRequiredService<ConversationAccess>().DeliverAsync(
                            entry.Actor, claim.SpaceId, claim.MessageId, (message, deliveryToken) => hub.Clients.Client(entry.Id).SendAsync("MessageChanged",
                                new { eventId = claim.Id, conversationId = claim.SpaceId, message }, deliveryToken), deadline.Token);
                        if (access.IsFailure)
                        {
                            if (access.Error.Code == "AUTHORITY_UNAVAILABLE") throw new InvalidOperationException("DISPATCH_UNAVAILABLE");
                            if (access.Error.Code is "Common.Unauthorized" or "ACCOUNT_ACCESS_DENIED")
                            {
                                var session = await scope.ServiceProvider.GetRequiredService<IAuthenticatedSessionReader>().ReadAsync(entry.Actor, deadline.Token);
                                var reason = access.Error.Code == "ACCOUNT_ACCESS_DENIED" ? "account_unavailable" : session.Reason;
                                await RevokeConnectionAsync(entry, reason, deadline.Token);
                                return;
                            }
                            entry.RemoveSpace(claim.SpaceId);
                            await hub.Clients.Client(entry.Id).SendAsync("AccessRevoked", new { scope = "conversation", conversationId = claim.SpaceId, reason = "access_removed" }, deadline.Token);
                        }
                    }
                    catch (OperationCanceledException) when (!dispatchToken.IsCancellationRequested && entry.Aborted.IsCancellationRequested) { }
                    finally { entry.Gate.Release(); }
                });

            await using var finish = scopes.CreateAsyncScope();
            await finish.ServiceProvider.GetRequiredService<IOutboxStore>().CompleteAsync(claim, null, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; } // Leave lease for crash/restart recovery.
        catch (Exception ex)
        {
            logger.LogWarning("Outbox delivery deferred {EventId} {ErrorCode} {ExceptionType}", claim.Id, "DISPATCH_UNAVAILABLE", ex.GetType().Name);
            await using var retry = scopes.CreateAsyncScope();
            await retry.ServiceProvider.GetRequiredService<IOutboxStore>().CompleteAsync(claim, "DISPATCH_UNAVAILABLE", token);
        }
        return true;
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
