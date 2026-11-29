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
                    if (call.Status == "ringing" && clock.GetUtcNow() >= call.RingExpiresAt)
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
}
