using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Identity.Domain;

namespace SCDC.Modules.Identity.Application;

// Owner models and explicit operations; no IQueryable, DbContext or provider transaction.
internal interface IAuthenticationData : IIdentityDataSession
{
    void Add(AuthSession value);
    void Add(RefreshToken value);
    Task<Guid?> FindLoginOwnerAsync(string normalizedLogin, CancellationToken cancellationToken);
    Task<User?> LoadLoginUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<RefreshToken?> LockRefreshTokenAsync(string tokenHash, CancellationToken cancellationToken);
    Task<AuthSession> LoadRefreshSessionAsync(Guid sessionId, CancellationToken cancellationToken);
    Task<RefreshToken?> LoadLogoutTokenAsync(string tokenHash, CancellationToken cancellationToken);
    Task<List<AuthSession>> LoadActiveSessionsAsync(Guid userId, CancellationToken cancellationToken);
    Task<List<SessionResponse>> ReadSessionsAsync(Guid userId, Guid currentSessionId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<AuthSession?> FindOwnedSessionAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken);
    Task<Guid?> FindRefreshOwnerAsync(string tokenHash, CancellationToken cancellationToken);
}
