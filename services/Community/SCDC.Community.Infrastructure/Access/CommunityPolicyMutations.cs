using SCDC.Modules.Community.Application.Access;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Channels.Application;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Infrastructure.Channels;
using SCDC.Modules.Community.Infrastructure.Permissions;
using SCDC.Modules.Community.Infrastructure.Persistence;

namespace SCDC.Modules.Community.Infrastructure.Access;

internal sealed class CommunityPolicyMutations(RolePolicyWriter roles, ChannelPolicyWriter channels)
{
    public Task<object?> ApplyAsync(RelationalWorkScope local, AccountActor actor, Guid server,
        CommunityPolicyCommand command, IdentityPermit permit, Guid? operation, CancellationToken ct) => command.Kind switch
        {
            "channel_access" => channels.ReplacePolicyAsync(local, actor, server, command.ResourceId, command.Read<ReplaceChannelAccessCommand>(), permit, operation, ct),
            "channel_delete" => channels.DeleteAsync(local, actor, server, command.ResourceId, command.Read<string>(), permit, operation, ct),
            "role_update" => roles.UpdatePolicyAsync(local, actor, server, command.ResourceId, command.Read<UpdateRoleCommand>(), permit, operation, ct),
            "role_delete" => roles.DeletePolicyAsync(local, actor, server, command.ResourceId, command.Read<string>(), permit, operation, ct),
            "member_roles" => roles.ReplacePolicyAsync(local, actor, server, command.ResourceId, command.Read<ReplaceMemberRolesCommand>(), permit, operation, ct),
            _ => throw new AccessCheckException("INVALID_POLICY_COMMAND")
        };
}

// Resolve scoped adapters only at this lifetime boundary, outside orchestration.
internal sealed class CommunityPolicyExecutionScopes(IServiceScopeFactory services)
{
    public ExecutionScope Open()
    {
        var scope = services.CreateAsyncScope();
        try { return new(scope, scope.ServiceProvider.GetRequiredService<CommunityIdentityAccess>(), scope.ServiceProvider.GetRequiredService<CommunityPolicyMutations>()); }
        catch { scope.Dispose(); throw; }
    }
    internal sealed class ExecutionScope(AsyncServiceScope scope, CommunityIdentityAccess identity, CommunityPolicyMutations mutations) : IAsyncDisposable
    {
        public CommunityIdentityAccess Identity { get; } = identity;
        public CommunityPolicyMutations Mutations { get; } = mutations;
        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}
