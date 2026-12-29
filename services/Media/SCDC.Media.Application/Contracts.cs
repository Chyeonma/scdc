using SCDC.Media.Domain;

namespace SCDC.Media.Application;

public interface IIdentityAuthority
{
    Task CheckAsync(MediaActor actor, CancellationToken ct);
    Task<PublicUser> ProfileAsync(Guid userId, CancellationToken ct);
    Task<bool> ReadyAsync(CancellationToken ct);
}
public interface ICallStore
{
    Task<CallRecord?> CurrentAsync(Guid user, CancellationToken ct);
    Task<CallRecord> GetAsync(Guid id, CancellationToken ct);
    Task<CallRecord> CreateAsync(MediaActor caller, MediaActor peer, Guid operation, CancellationToken ct);
    Task<CallRecord> StartGroupAsync(MediaActor actor, Guid group, string name, IReadOnlyList<MediaActor> peers, Guid operation, CancellationToken ct);
    Task<CallRecord> UpdateMemberAsync(Guid id, GroupMember member, bool removed, CancellationToken ct);
    Task<CallRecord> ActAsync(Guid id, MediaActor actor, string action, string version, Guid operation, CancellationToken ct);
    Task<IReadOnlyList<CallRecord>> PendingAsync(CancellationToken ct);
    Task<CallRecord> EndAsync(Guid id, string reason, CancellationToken ct);
    Task ClosedAsync(Guid id, CancellationToken ct);
    Task RecoverAsync(CancellationToken ct);
}
public interface IMediaProvider
{
    Task CreateAsync(CallRecord call, CancellationToken ct);
    Task RemoveAsync(CallRecord call, Guid user, Guid instance, CancellationToken ct);
    Task DeleteAsync(CallRecord call, CancellationToken ct);
    Task<IReadOnlySet<string>> ParticipantsAsync(CallRecord call, CancellationToken ct);
    Task<bool> ReadyAsync(CancellationToken ct);
    string Token(CallRecord call, MediaActor actor);
    bool Validate(string token, out Guid callId, out Guid userId, out Guid sessionId, out Guid instanceId);
}
