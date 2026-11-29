using SCDC.Contracts.Identity;
using SCDC.Media.Application;
using SCDC.Media.Domain;

namespace SCDC.Media.Infrastructure;

public sealed class IdentityAuthority(IAuthenticatedSessionReader sessions, IdentityDirectoryClient directory) : IIdentityAuthority
{
    public async Task CheckAsync(MediaActor actor, CancellationToken ct)
    {
        try
        {
            var access = await sessions.ReadAsync(new(actor.UserId, actor.SessionId, actor.SecurityStamp, actor.ExpiresAt), ct);
            if (!access.Allowed) throw new MediaProblem(401, "Media.SessionInvalid", "The call session is no longer active.");
        }
        catch (AccessCheckException error) when (error.Code == "ACCESS_PENDING")
        { throw new MediaProblem(409, "Media.AccessPending", "Access is being changed. Reload before calling again."); }
        catch (AccessCheckException)
        { throw new MediaProblem(503, "Media.AuthorityUnavailable", "Cannot confirm the call session."); }
    }

    public Task<PublicUser> ProfileAsync(Guid userId, CancellationToken ct) => directory.ProfileAsync(userId, ct);
    public Task<bool> ReadyAsync(CancellationToken ct) => directory.ReadyAsync(ct);
}
