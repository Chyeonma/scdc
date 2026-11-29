using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Access;
using SCDC.Modules.Community.Features.Permissions.Domain;
using static SCDC.Modules.Community.Features.Permissions.Application.RoleRules;

namespace SCDC.Modules.Community.Features.Permissions.Application;

internal sealed class RoleService(IRoleQueries queries, IRoleCreationTransactions transactions, IRoleFingerprints fingerprints,
    ICommunityPolicyChanges changes, TimeProvider clock) : IRoleService
{
    public Task<Result<RolePage>> ListAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
        => queries.ListAsync(actor, server, limit, cursor, ct);
    public Task<Result<MemberPage>> MembersAsync(AccountActor actor, Guid server, int limit, string? cursor, CancellationToken ct)
        => queries.MembersAsync(actor, server, limit, cursor, ct);
    public Task<Result<MemberRoles>> MemberRolesAsync(AccountActor actor, Guid server, Guid user, CancellationToken ct)
        => queries.MemberRolesAsync(actor, server, user, ct);

    public Task<Result<CreateRoleResult>> CreateAsync(AccountActor actor, Guid server, CreateRoleCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (command.ClientOperationId.Version != 4 || (command.ClientOperationId.ToByteArray(true)[8] & 0xc0) != 0x80)
            throw PermissionFailure.Invalid("clientOperationId", "A UUIDv4 with RFC variant is required.");
        var normalized = command with { Name = Name(command.Name), Permissions = NormalizePermissions(command.Permissions ?? []) };
        await using var transaction = await transactions.OpenAsync(actor, server, ct);
        var existing = await transaction.FindOperationAsync(command.ClientOperationId, ct);
        if (existing is not null)
        {
            if (!fingerprints.Matches(actor.UserId, server, normalized, existing))
                throw PermissionFailure.Conflict("OPERATION_CONFLICT", "Operation key was used with different data.");
            var current = await transaction.ReadRoleAsync(existing.ResourceId, ct)
                ?? throw PermissionFailure.Conflict("OPERATION_RESOURCE_REMOVED", "The role created by this operation was removed.");
            await transaction.CommitAsync(ct);
            return new CreateRoleResult(current, false);
        }
        if (await transaction.CountCustomRolesAsync(ct) >= 20)
            throw PermissionFailure.Conflict("ROLE_LIMIT_REACHED", "A community may have at most 20 custom roles.");
        EnsureCapacity(transaction.ServerVersion, transaction.AccessVersion);
        var now = clock.GetUtcNow();
        var role = new Role
        {
            Id = Guid.CreateVersion7(),
            ServerId = server,
            Name = normalized.Name!,
            NameKey = UnicodeTextPolicy.NormalizeNameKey(normalized.Name!),
            IsDefault = false,
            IsSystem = false,
            CreatedAt = now,
            UpdatedAt = now
        };
        var fingerprint = fingerprints.Create(actor.UserId, server, normalized);
        await transaction.InsertAsync(role, normalized.Permissions!, command.ClientOperationId, fingerprint, ct);
        await transaction.AppendCreatedAsync(role.Id, ct);
        var view = await transaction.ReadRoleAsync(role.Id, ct) ?? throw new InvalidOperationException("Created role missing.");
        await transaction.CommitAsync(ct);
        return new CreateRoleResult(view, true);
    });

    public Task<Result<RoleView>> UpdateAsync(AccountActor actor, Guid server, Guid role, UpdateRoleCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        Version(command.ExpectedVersion);
        var normalized = command with
        {
            Name = command.HasName ? Name(command.Name) : null,
            Permissions = command.HasPermissions ? NormalizePermissions(command.Permissions) : null
        };
        return await changes.ExecuteAsync<RoleView>(actor, server, CommunityPolicyCommand.Create("role_update", role, normalized), ct);
    });
    public async Task<Result> DeleteAsync(AccountActor actor, Guid server, Guid role, string? expectedVersion, CancellationToken ct)
    {
        var result = await ExecuteAsync(async () =>
        {
            Version(expectedVersion);
            return await changes.ExecuteAsync<bool>(actor, server, CommunityPolicyCommand.Create("role_delete", role, expectedVersion), ct);
        });
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error);
    }
    public Task<Result<MemberRoles>> ReplaceAsync(AccountActor actor, Guid server, Guid user, ReplaceMemberRolesCommand command, CancellationToken ct) => ExecuteAsync(async () =>
    {
        Version(command.ExpectedVersion);
        var normalized = command with { RoleIds = command.RoleIds?.OrderBy(id => id.ToString("D"), StringComparer.Ordinal).ToArray() };
        return await changes.ExecuteAsync<MemberRoles>(actor, server, CommunityPolicyCommand.Create("member_roles", user, normalized), ct);
    });
    private static async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Result.Success(await action()); }
        catch (PermissionFailure failure) { return Result.Failure<T>(failure.Error); }
    }
}
