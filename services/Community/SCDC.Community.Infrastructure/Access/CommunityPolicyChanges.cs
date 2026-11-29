using Microsoft.Extensions.Logging;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Application.Access;
using SCDC.Modules.Community.Infrastructure.Channels;
using SCDC.Modules.Community.Infrastructure.Permissions;

namespace SCDC.Modules.Community.Infrastructure.Access;

internal sealed class CommunityPolicyChanges(CommunityPolicyCoordinator coordinator, ILogger<CommunityPolicyChanges> logger) : ICommunityPolicyChanges
{
    public Task<T> ExecuteAsync<T>(AccountActor actor, Guid server, CommunityPolicyCommand command, CancellationToken ct)
        => command.Kind == "channel_access"
            ? ChannelRequestErrors.RunAsync(() => coordinator.ExecuteAsync<T>(actor, server, command, ct), logger)
            : RoleRequestErrors.RunAsync(() => coordinator.ExecuteAsync<T>(actor, server, command, ct), logger);
}
