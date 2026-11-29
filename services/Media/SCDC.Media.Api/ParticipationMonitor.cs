using System.Collections.Concurrent;

namespace SCDC.Media.Api;

// Observations come from Cloud RoomService, not browser claims or a local signaling socket.
public sealed class ParticipationMonitor(TimeProvider clock)
{
    private readonly ConcurrentDictionary<(Guid Call, Guid Instance), DateTimeOffset> observed = new();
    public bool Expired(Guid call, Guid instance, bool connected, DateTimeOffset started)
    {
        if (connected) observed[(call, instance)] = clock.GetUtcNow();
        return observed.GetValueOrDefault((call, instance), started) < clock.GetUtcNow().AddSeconds(-30);
    }
    public void Forget(Guid call)
    {
        foreach (var key in observed.Keys.Where(k => k.Call == call)) observed.TryRemove(key, out _);
    }
}
