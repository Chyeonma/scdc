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
        public DateTimeOffset LastTypingAt { get; set; }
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
    private readonly object admissionGate = new();
    public Connection? Find(string id) => connections.GetValueOrDefault(id);
    public Connection[] Snapshot() => connections.Values.ToArray();
    public void Add(Connection entry)
    {
        lock (admissionGate) connections[entry.Id] = entry;
    }
    public bool TryAdd(Connection entry, int maxPerUser)
    {
        if (maxPerUser < 1) maxPerUser = 1;
        lock (admissionGate)
        {
            var existing = 0;
            foreach (var current in connections.Values)
            {
                if (!current.Closed && current.Actor.UserId == entry.Actor.UserId)
                    existing++;
            }
            if (existing >= maxPerUser) return false;
            connections[entry.Id] = entry;
            return true;
        }
    }
    public int CountForUser(Guid userId) => connections.Values.Count(c => !c.Closed && c.Actor.UserId == userId);
    public async Task RemoveAsync(string id)
    {
        if (!connections.TryRemove(id, out var entry)) return;
        await entry.Gate.WaitAsync();
        try { entry.Closed = true; entry.ClearAll(); }
        finally { entry.Gate.Release(); }
    }
}
