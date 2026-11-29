using SCDC.Messaging.Application;
namespace SCDC.Messaging.Api.Realtime;

internal static class MessagingRealtime
{
    public static IServiceCollection AddMessagingRealtime(this IServiceCollection services)
    {
        services.AddSignalR(options => options.EnableDetailedErrors = false);
        services.AddSingleton<ConversationRegistry>();
        services.AddSingleton<GroupChatEvents>();
        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(p => p.GetRequiredService<OutboxDispatcher>());
        services.AddHostedService<SubscriptionReconciler>();
        return services;
    }
}
