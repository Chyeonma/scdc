using SCDC.Media.Application;
using SCDC.Media.Domain;
using SCDC.Media.Infrastructure;

namespace SCDC.Media.Api;

public sealed class CallWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CallWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope(); var services = scope.ServiceProvider;
                var store = services.GetRequiredService<ICallStore>(); var calls = services.GetRequiredService<CallService>();
                var registry = services.GetRequiredService<MediaRegistry>();
                var monitor = services.GetRequiredService<ParticipationMonitor>();
                var provider = services.GetRequiredService<IMediaProvider>();
                registry.Prune();
                foreach (var current in await store.PendingAsync(stoppingToken))
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    deadline.CancelAfter(TimeSpan.FromSeconds(8));
                    var call = current;
                    if (call.GroupId != null && call.Status != "ended")
                    {
                        var gate = services.GetRequiredService<ProviderGate>();
                        await gate.Lock.WaitAsync(deadline.Token);
                        try
                        {
                            call = await ReconcileGroup(await store.GetAsync(call.Id, deadline.Token), store, calls,
                                registry, monitor, provider, deadline.Token);
                        }
                        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or MediaProblem)
                        {
                            call = await store.EndAsync(call.Id, "provider_unavailable", stoppingToken);
                        }
                        finally { gate.Lock.Release(); }
                    }
                    else if (call.Status == "ringing" && clock.GetUtcNow() >= call.RingExpiresAt)
                        call = await store.EndAsync(call.Id, "no_answer", deadline.Token);
                    else if (call.Status != "ended")
                    {
                        try
                        {
                            await calls.Check(calls.Caller(call), deadline.Token);
                            if (call.Status == "active")
                            {
                                await calls.CheckCall(call, deadline.Token);
                                var present = await provider.ParticipantsAsync(call, deadline.Token);
                                foreach (var (user, session, instance) in new[] {
                                    (call.CallerId, call.CallerSessionId, call.CallerInstanceId),
                                    (call.PeerId, call.PeerSessionId!.Value, call.PeerInstanceId!.Value) })
                                {
                                    var owner = registry.Owner(user, session, instance);
                                    var lastControl = owner?.DisconnectedAt ?? owner?.LastSeen ?? call.UpdatedAt;
                                    if (lastControl < clock.GetUtcNow().AddSeconds(-30)
                                        || monitor.Expired(call.Id, instance, present.Contains(LiveKitProvider.Identity(call.Id, user, instance)), call.UpdatedAt))
                                        throw new MediaProblem(409, "Media.ConnectionLost", "Reconnect deadline expired.");
                                }
                            }
                        }
                        catch (Exception error) when (error is MediaProblem or OperationCanceledException or HttpRequestException)
                        {
                            var reason = error is MediaProblem { Status: 401 or 403 } ? "session_revoked"
                                : error is MediaProblem { Code: "Media.AccessPending" } ? "access_changed"
                                : error is MediaProblem { Code: "Media.ProviderUnavailable" } ? "provider_unavailable" : "connection_lost";
                            call = await store.EndAsync(call.Id, reason, stoppingToken);
                        }
                    }
                    // Tell clients to stop devices immediately; provider cleanup can be retried later.
                    if (call.Version != current.Version) await calls.Notify(call, stoppingToken);
                    if (call.Status == "ended" && !call.ProviderClosed)
                    {
                        var gate = services.GetRequiredService<ProviderGate>();
                        await gate.Lock.WaitAsync(deadline.Token);
                        try
                        {
                            await provider.DeleteAsync(call, deadline.Token);
                            await store.ClosedAsync(call.Id, deadline.Token);
                            monitor.Forget(call.Id);
                        }
                        finally { gate.Lock.Release(); }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { log.LogWarning("Media reconciliation deferred: {Code}", "MEDIA_RECONCILIATION_UNAVAILABLE"); }
            await Task.Delay(1000, stoppingToken);
        }
    }

    private async Task<CallRecord> ReconcileGroup(CallRecord call, ICallStore store, CallService calls,
        MediaRegistry registry, ParticipationMonitor monitor, IMediaProvider provider, CancellationToken ct)
    {
        if (call.Status == "ended") return call;
        var now = clock.GetUtcNow();
        if (call.Status == "ringing" && now >= call.RingExpiresAt)
            return await store.EndAsync(call.Id, "no_answer", ct);
        var present = call.Status == "active" ? await provider.ParticipantsAsync(call, ct) : null;
        foreach (var member in call.Members!)
        {
            if (call.Status == "ended") break;
            if (member.State == "invited" && now >= call.RingExpiresAt)
                call = await store.UpdateMemberAsync(call.Id, member, false, ct);
            if (member.State == "joined")
            {
                var instance = member.InstanceId!.Value;
                var owner = registry.Owner(member.UserId, member.SessionId!.Value, instance);
                var expired = owner == null || (owner.DisconnectedAt ?? owner.LastSeen) < now.AddSeconds(-30)
                    || present != null && monitor.Expired(call.Id, instance,
                        present.Contains(LiveKitProvider.Identity(call.Id, member.UserId, instance)), member.JoinedAt!.Value);
                if (!expired)
                {
                    try { await calls.Check(owner!.Actor, ct); }
                    catch (MediaProblem) { expired = true; }
                }
                if (expired) call = await store.UpdateMemberAsync(call.Id, member, false, ct);
            }
            if (call.Status == "active" && call.Member(member.UserId) is { State: "leaving" } leaving)
            {
                await provider.RemoveAsync(call, leaving.UserId, leaving.InstanceId!.Value, ct);
                call = await store.UpdateMemberAsync(call.Id, leaving, true, ct);
            }
        }
        return call;
    }
}
