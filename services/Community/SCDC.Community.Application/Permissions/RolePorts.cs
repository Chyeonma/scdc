using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Domain;

namespace SCDC.Modules.Community.Features.Permissions.Application;

internal interface IRoleQueries
{
    Task<Result<RolePage>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct);
    Task<Result<MemberPage>> MembersAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct);
    Task<Result<MemberRoles>> MemberRolesAsync(AccountActor actor, Guid server, Guid user, CancellationToken ct);
}
internal sealed record RoleOperation(Guid ResourceId, byte[] Fingerprint, string KeyId, short FingerprintVersion);
internal sealed record RoleFingerprint(string KeyId, byte[] Hash);
internal interface IRoleFingerprints
{
    RoleFingerprint Create(Guid actor, Guid server, CreateRoleCommand command);
    bool Matches(Guid actor, Guid server, CreateRoleCommand command, RoleOperation operation);
}
internal interface IRoleCreationTransactions
{
    Task<IRoleCreationTransaction> OpenAsync(AccountActor actor, Guid server, CancellationToken ct);
}
internal interface IRoleCreationTransaction : IAsyncDisposable
{
    int ServerVersion { get; }
    int AccessVersion { get; }
    Task<RoleOperation?> FindOperationAsync(Guid operation, CancellationToken ct);
    Task<RoleView?> ReadRoleAsync(Guid role, CancellationToken ct);
    Task<long> CountCustomRolesAsync(CancellationToken ct);
    Task InsertAsync(Role role, IReadOnlyList<string> permissions, Guid operation, RoleFingerprint fingerprint, CancellationToken ct);
    Task AppendCreatedAsync(Guid role, CancellationToken ct);
    Task CommitAsync(CancellationToken ct);
}
