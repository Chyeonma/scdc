using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace SCDC.Messaging.Api;

public static class MessagingRateLimits
{
    public static IServiceCollection AddMessagingRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        _ = configuration;
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IConfiguration>((options, cfg) =>
        {
            var section = cfg.GetSection("Modules:Messaging:RateLimits");
            var connectLimit = Math.Max(1, section.GetValue("ConnectPerMinute", 40));
            var writeLimit = Math.Max(1, section.GetValue("MessageWritesPerMinute", 120));
            var readLimit = Math.Max(1, section.GetValue("MessageReadsPerMinute", 240));
            var reactionsWriteLimit = Math.Max(1, section.GetValue("ReactionWritesPerMinute", 60));
            var reactionsReadLimit = Math.Max(1, section.GetValue("ReactionReadsPerMinute", 120));

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (context, token) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    status = 429,
                    errorCode = "RATE_LIMITED",
                    detail = "Too many messaging requests. Try again shortly."
                }, token));
            };
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, (string Subject, string Bucket)>(
                context => Partition(context, connectLimit, writeLimit, readLimit, reactionsWriteLimit, reactionsReadLimit));
        });
        return services;
    }

    private static RateLimitPartition<(string Subject, string Bucket)> Partition(
        HttpContext context,
        int connectLimit,
        int writeLimit,
        int readLimit,
        int reactionsWriteLimit,
        int reactionsReadLimit)
    {
        var path = context.Request.Path;
        var topic = path.Value ?? "";
        string bucket;
        int limit;

        if (path.StartsWithSegments("/hubs/chat") && (HttpMethods.IsPost(context.Request.Method) && topic.EndsWith("/negotiate", StringComparison.OrdinalIgnoreCase)
            || string.Equals(context.Request.Headers.Upgrade, "websocket", StringComparison.OrdinalIgnoreCase)))
            (bucket, limit) = ("connect", connectLimit);
        else if (topic.Contains("/reactions", StringComparison.OrdinalIgnoreCase))
            (bucket, limit) = HttpMethods.IsGet(context.Request.Method)
                ? ("reactions-read", reactionsReadLimit)
                : ("reactions-write", reactionsWriteLimit);
        else if (topic.Contains("/messages", StringComparison.OrdinalIgnoreCase) && !HttpMethods.IsGet(context.Request.Method))
            (bucket, limit) = ("write", writeLimit);
        else if (path.StartsWithSegments("/api/v1/direct-conversations") || path.StartsWithSegments("/api/v1/group-conversations")
            || path.StartsWithSegments("/api/v1/servers") && topic.Contains("/messages", StringComparison.OrdinalIgnoreCase))
            (bucket, limit) = ("read", readLimit);
        else
            return RateLimitPartition.GetNoLimiter(("", ""));

        var subject = context.User.FindFirst("sub")?.Value ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetSlidingWindowLimiter((subject, bucket), _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = 0,
        });
    }
}
