using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCDC.BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using SCDC.Messaging.Infrastructure.Access;
using SCDC.Messaging.Infrastructure;
using SCDC.Messaging.Application;
using SCDC.Messaging.Infrastructure.Persistence;
using SCDC.Messaging.Infrastructure.Security;
using SCDC.Messaging.Infrastructure.Realtime;
using SCDC.Contracts.Messaging;
using SCDC.Messaging.Infrastructure.Authentication;
using SCDC.Contracts.Identity;
using SCDC.Contracts.Community;

namespace SCDC.Messaging;

public static class MessagingModule
{
    public static IServiceCollection AddMessagingModule(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton<IIdentityFenceOwner>(new PostgresIdentityFenceOwner(configuration));
        services.AddSingleton<ICommunityFenceOwner>(new PostgresCommunityFenceOwner(configuration));
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("Messaging")))
            throw new InvalidOperationException("ConnectionStrings:Messaging must be configured.");
        services.AddScoped(provider => new MessagingSession(ModuleDatabaseConnection.Get(provider.GetRequiredService<IConfiguration>(), "Messaging")));
        services.AddSingleton<MessageContentEncryption>();
        services.AddDbContext<MessagingDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<MessagingSession>().Connection)
                .ReplaceService<IModelCacheKeyFactory, MessagingModelCacheKeyFactory>());
        services.AddScoped<MessagingIdentityAccess>();
        services.AddScoped<IMessagingAuthority>(p => p.GetRequiredService<MessagingIdentityAccess>());
        services.AddScoped<MessagingChannelAccess>();
        services.AddScoped<IMessagingChannelAuthority>(p => p.GetRequiredService<MessagingChannelAccess>());
        services.AddScoped<MessagingData>();
        services.AddScoped<IMessageData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IDirectConversationData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IHistoryData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IChannelHistoryData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IChannelMessageData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IChannelRealtimeData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IInboxData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IMessagingProfiles>(p => p.GetRequiredService<MessagingProfiles>());
        services.AddSingleton<IMessagingCursorProtection, MessagingCursorProtection>();
        services.AddSingleton<IMessageFingerprints>(p => p.GetRequiredService<MessageFingerprint>());
        services.AddScoped<MessagingProfiles>();
        services.AddScoped<IConversationData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IGroupData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IGroupMessageData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped(p => new CreateGroupHandler(p.GetRequiredService<IGroupData>(), p.GetRequiredService<IMessagingAuthority>(), p.GetRequiredService<TimeProvider>()));
        services.AddScoped(p => new ListGroupsHandler(p.GetRequiredService<IGroupData>(), p.GetRequiredService<IMessagingAuthority>()));
        services.AddScoped(p => new ManageGroupHandler(p.GetRequiredService<IGroupData>(), p.GetRequiredService<IMessagingAuthority>(),
            p.GetRequiredService<PrivateConversationMembership>(), p.GetRequiredService<TimeProvider>()));
        services.AddScoped<IGroupMessageLikes, GroupMessageLikes>();
        services.AddScoped<IMessageReactionData>(p => p.GetRequiredService<MessagingData>());
        services.AddScoped<IMessageReactions, MessageReactions>();
        services.AddScoped<PrivateConversationMembership>();
        services.AddScoped<IDirectConversationService, DirectConversationService>();
        services.AddScoped<IConversationInbox, ConversationInbox>();
        services.AddScoped<ITextMessageSender, TextMessageSender>();
        services.AddScoped<IMessageMedia, MessageMediaService>();
        if (configuration["Moderation:Url"] is { Length: > 0 } url)
        {
            services.AddHttpClient<IContentDetector, ContentDetector>(client =>
            {
                client.BaseAddress = new Uri(url);
                client.Timeout = TimeSpan.FromSeconds(10);
                client.MaxResponseContentBufferSize = 6 * 1024 * 1024;
            }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        }
        services.AddScoped<IMessageHistory, MessageHistory>();
        services.AddScoped<IChannelMessageHistory, ChannelMessageHistory>();
        services.AddScoped<IChannelMessageSender, ChannelMessageSender>();
        services.AddScoped<IChannelMessageMutator, ChannelMessageMutator>();
        services.AddScoped<IMessageMutator, MessageMutator>();
        services.AddSingleton<SCDC.Messaging.Infrastructure.Security.MessageFingerprint>();
        services.AddScoped<OutboxStore>();
        services.AddScoped<IOutboxStore>(p => p.GetRequiredService<OutboxStore>());
        services.AddScoped<ConversationAccess>();
        services.AddScoped<ChannelRealtimeAccess>();
        services.AddKeyedSingleton<IChannelProvisioning, ChannelProvisioning>(AccessOwner.Community);
        services.AddSingleton<IModuleDescriptor, MessagingModuleDescriptor>();
        return services;
    }

    private sealed class MessagingModuleDescriptor : IModuleDescriptor
    {
        public string Name => "Messaging";
        public string DatabaseSchema => "messaging";
        public ModuleStage Stage => ModuleStage.Active;
    }
}
