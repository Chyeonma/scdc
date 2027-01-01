using SCDC.Modules.Community.Application.Access;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SCDC.BuildingBlocks.Application;
using SCDC.Modules.Community.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Features.Servers.Application;
using SCDC.Modules.Community.Features.Memberships.Application;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Features.Channels.Application;
using SCDC.Contracts.Community;
using SCDC.Modules.Community.Infrastructure.Paging;
using SCDC.Modules.Community.Infrastructure.Authentication;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Infrastructure.Servers;
using SCDC.Modules.Community.Infrastructure.Channels;
using SCDC.Modules.Community.Infrastructure.Permissions;
using SCDC.Modules.Community.Infrastructure.Memberships;
using SCDC.Modules.Community.Infrastructure.Admission;
using SCDC.Modules.Community.Features.Invitations.Application;
using SCDC.Modules.Community.Infrastructure.Invitations;

namespace SCDC.Modules.Community;

public static class CommunityModule
{
    public static IServiceCollection AddCommunityModule(
        this IServiceCollection services,
        IConfiguration configuration,
        string environmentName,
        bool runWorkers = true)
    {
        _ = ModuleDatabaseConnection.Get(configuration);
        var section = configuration.GetSection(CommunityOptions.SectionName);
        services.AddSingleton<IIdentityFenceOwner>(new PostgresIdentityFenceOwner(configuration));
        services.AddOptions<CommunityOptions>().Bind(section)
            .Validate(value => !string.IsNullOrWhiteSpace(value.KeyRingPath) && Path.IsPathFullyQualified(value.KeyRingPath), "Modules:Community:KeyRingPath must be an absolute persistent directory.")
            .Validate(value => value.Operations.IsValid(), "Community HMAC keys must be base64 secrets containing at least 32 bytes; configure an active key.")
            .Validate(value => value.Invitations.IsValid(), "Community invitation public origin must be HTTPS or loopback HTTP, with no path/query/user info.")
            .ValidateOnStart();
        services.AddDataProtection().SetApplicationName($"SCDC.Community.{environmentName}");
        services.AddOptions<KeyManagementOptions>().Configure<IOptions<CommunityOptions>, ILoggerFactory>((keys, settings, logging) =>
            keys.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(settings.Value.KeyRingPath), logging));
        services.AddSingleton(provider => NpgsqlDataSource.Create(
            ModuleDatabaseConnection.Get(provider.GetRequiredService<IConfiguration>())));
        services.AddSingleton<RelationalWorkScopeFactory>();
        services.AddSingleton(new TransactionalOutbox());
        services.AddSingleton<ServerReader>();
        services.AddSingleton<ServerCursorCodec>();
        services.AddSingleton<SearchCursorCodec>();
        services.AddSingleton<ConfigurationCursorCodec>();
        services.AddSingleton<RoleReader>();
        services.AddSingleton<ChannelReader>();
        services.AddScoped<AdmissionSessions>();
        services.AddSingleton<MembershipPersistence>();
        services.AddSingleton<MemberInvitationPersistence>();
        services.AddSingleton<JoinRequestPersistence>();
        services.AddSingleton<IInvitationFingerprints, InvitationFingerprints>();
        services.AddSingleton<IInviteSecrets, InviteSecrets>();
        services.AddScoped<IInvitationTransactions, InvitationTransactions>();
        services.AddScoped<IInvitationQueries, InvitationQueries>();
        services.AddScoped<ILinkInvitationService, LinkInvitationService>();
        services.AddScoped<IMemberInvitationService, MemberInvitationService>();
        if (runWorkers) services.AddHostedService<InvitationCleanupWorker>();
        services.AddScoped<IServerUpdateTransactions, ServerUpdateTransactions>();
        services.AddScoped<ServerUpdateUseCase>();
        services.AddScoped<IJoinRequestQueries, JoinRequestQueries>();
        services.AddScoped<IJoinRequestTransactions, JoinRequestTransactions>();
        services.AddScoped<IJoinRequestService, JoinRequestService>();
        services.AddScoped<CommunityChannelGuard>();
        services.AddScoped<IChannelQueries, ChannelQueries>();
        services.AddScoped<IChannelUpdateTransactions, ChannelUpdateTransactions>();
        services.AddScoped<IChannelProvisioningOperations, ChannelProvisioningOperations>();
        services.AddScoped<IChannelService, ChannelService>();
        services.AddScoped<CommunityManagementGuard>();
        services.AddScoped<CommunityIdentityAccess>();
        services.AddSingleton<ICommunityFenceOwner>(new PostgresCommunityFenceOwner(configuration));
        services.AddSingleton<RolePersistence>();
        services.AddSingleton<ChannelPersistence>();
        services.AddScoped<RolePolicyWriter>();
        services.AddScoped<ChannelPolicyWriter>();
        services.AddScoped<CommunityPolicyMutations>();
        services.AddSingleton<CommunityPolicyExecutionScopes>();
        services.AddSingleton<CommunityPolicyCoordinator>();
        services.AddSingleton<ICommunityPolicyChanges, CommunityPolicyChanges>();
        services.AddSingleton<ICommunityChangeStatusReader>(p => p.GetRequiredService<CommunityPolicyCoordinator>());
        if (runWorkers) services.AddHostedService<CommunityAccessWorker>();
        services.AddSingleton<ChannelProvisionCoordinator>();
        services.AddScoped<IChannelReadyPermitIssuer, ChannelReadyPermitIssuer>();
        services.AddKeyedScoped<IChannelAccessPermitIssuer, ChannelAccessPermitIssuer>(AccessOwner.Messaging);
        if (runWorkers) services.AddHostedService<ChannelProvisionWorker>();
        services.AddScoped<IRoleQueries, RoleQueries>();
        services.AddScoped<IRoleCreationTransactions, RoleCreationTransactions>();
        services.AddSingleton<IRoleFingerprints, RoleFingerprints>();
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IServerCreationAccess, ServerCreationAccess>();
        services.AddScoped<IServerCreationTransactions, ServerCreationTransactions>();
        services.AddSingleton<IServerCreationFingerprints, ServerCreationFingerprints>();
        services.AddScoped<CreateServerUseCase>();
        services.AddScoped<IServerQueries, ServerQueries>();
        services.AddScoped<IServerService, ServerService>();
        services.AddScoped<IMembershipJoinTransactions, MembershipJoinTransactions>();
        services.AddScoped<IMembershipService, MembershipService>();
        services.AddSingleton<IModuleDescriptor, CommunityModuleDescriptor>();
        return services;
    }

    private sealed class CommunityModuleDescriptor : IModuleDescriptor
    {
        public string Name => "Community";
        public string DatabaseSchema => "community";
        public ModuleStage Stage => ModuleStage.Active;
    }
}
