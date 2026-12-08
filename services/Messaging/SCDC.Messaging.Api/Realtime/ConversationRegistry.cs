using SCDC.Messaging.Application;
using System.Collections.Concurrent;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Api.Realtime;

// MVP single host. A connection gate serializes subscribe/unsubscribe, reconciliation and delivery.
// SignalR groups are not an authorization source.
public sealed class ConversationRegistry
{
    public sealed record ChannelSubscription(Guid ServerId, Guid ChannelId, Guid MembershipId, long ChannelAccessEpoch, int PendingTicks = 0);

    public sealed class Connection(string id, AuthenticatedSession actor, CancellationToken aborted, Action abort)
    {
        public string Id { get; } = id;
        public AuthenticatedSession Actor { get; } = actor;
        public CancellationToken Aborted { get; } = aborted;
        public Action Abort { get; } = abort;
        public SemaphoreSlim Gate { get; } = new(1);
        public ConcurrentDictionary<Guid, byte> Spaces { get; } = new();
        public ConcurrentDictionary<Guid, ChannelSubscription> Channels { get; } = new();
        public DateTimeOffset LastGroupTypingAt { get; set; }
        public bool Closed { get; set; }
        public int SubscriptionCount => Spaces.Count + Channels.Count;
        public bool HasSpace(Guid spaceId) => Spaces.ContainsKey(spaceId);
        public void AddSpace(Guid spaceId) => Spaces.TryAdd(spaceId, 0);
        public void RemoveSpace(Guid spaceId) => Spaces.TryRemove(spaceId, out _);
        public Guid[] SpaceIds() => Spaces.Keys.ToArray();

        public void ClearAll()
        {
            Spaces.Clear();
            Channels.Clear();
        }
    }
    private readonly ConcurrentDictionary<string, Connection> connections = new();
    public Connection? Find(string id) => connections.GetValueOrDefault(id);
    public Connection[] Snapshot() => connections.Values.ToArray();
    public void Add(Connection entry) => connections[entry.Id] = entry;
    public async Task RemoveAsync(string id)
    {
        if (!connections.TryRemove(id, out var entry)) return;
        await entry.Gate.WaitAsync();
        try { entry.Closed = true; entry.ClearAll(); }
        finally { entry.Gate.Release(); }
    }
}
