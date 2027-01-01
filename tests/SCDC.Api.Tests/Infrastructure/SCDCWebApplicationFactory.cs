extern alias IdentityApi;
extern alias CommunityApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Net;

namespace SCDC.Api.Tests.Infrastructure;

public sealed class SCDCWebApplicationFactory : WebApplicationFactory<ApiProgram>
{
    internal static readonly string EmailKeyRingPath = Directory.CreateTempSubdirectory("scdc-email-tests-").FullName;
    private static readonly string CommunityKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    internal static readonly string CommunityKeyRingPath = Path.Combine(Path.GetTempPath(), $"scdc-test-keys-{Guid.NewGuid():N}");

    public static async Task WaitForAccessReadyAsync(HttpClient client, string path = "/api/v1/health/access")
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var response = await client.GetAsync(path, deadline.Token);
            if (response.StatusCode == HttpStatusCode.OK) return;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            await Task.Delay(50, deadline.Token);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(TestJwtKeys.Configuration().Concat(new Dictionary<string, string?>
        {
            ["Modules:Identity:Email:KeyRingPath"] = EmailKeyRingPath,
            ["Modules:Community:Operations:ActiveKeyId"] = "test",
            ["Modules:Community:Operations:Keys:test"] = CommunityKey,
            ["Modules:Community:KeyRingPath"] = CommunityKeyRingPath,
            ["Modules:Messaging:Realtime:MaxConnectionsPerUser"] = "128",
            ["Modules:Messaging:RateLimits:ConnectPerMinute"] = "1000",
            ["Modules:Messaging:RateLimits:MessageWritesPerMinute"] = "1000",
            ["Modules:Messaging:RateLimits:MessageReadsPerMinute"] = "2000",
            ["Modules:Messaging:RateLimits:ReactionWritesPerMinute"] = "1000",
            ["Modules:Messaging:RateLimits:ReactionReadsPerMinute"] = "2000"
        })));
        builder.ConfigureServices((context, services) =>
        {
            // Community pending-operation exceptions use its own handler in this test facade.
            var handlerIndex = services.ToList().FindIndex(d => d.ServiceType == typeof(Microsoft.AspNetCore.Diagnostics.IExceptionHandler));
            services.Insert(handlerIndex, ServiceDescriptor.Singleton<Microsoft.AspNetCore.Diagnostics.IExceptionHandler, ComponentOwnerExceptionHandler>());
            services.Configure<Microsoft.AspNetCore.Http.ProblemDetailsOptions>(options =>
            {
                var messaging = options.CustomizeProblemDetails;
                options.CustomizeProblemDetails = context =>
                {
                    var path = context.HttpContext.Request.Path;
                    var segments = path.Value?.Trim('/').Split('/');
                    var isChannelMessages = segments is { Length: >= 7 }
                        && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
                        && segments[1].Equals("v1", StringComparison.OrdinalIgnoreCase)
                        && segments[2].Equals("servers", StringComparison.OrdinalIgnoreCase)
                        && segments[4].Equals("channels", StringComparison.OrdinalIgnoreCase)
                        && segments[6].Equals("messages", StringComparison.OrdinalIgnoreCase);
                    if ((path.StartsWithSegments("/api/v1/servers") && !isChannelMessages)
                        || path.StartsWithSegments("/api/v1/invites")
                        || path.StartsWithSegments("/api/v1/member-invitations"))
                        CommunityApi::SCDC.Community.Api.Errors.ApiProblemDetailsFactory.Enrich(context.ProblemDetails, context.HttpContext);
                    else messaging?.Invoke(context);
                };
            });
            // Component regressions compose owner implementations in TestServer only.
            // Independent-host tests exercise the production gRPC path separately.
            SCDC.Modules.Identity.IdentityModule.AddIdentityModule(services, context.Configuration, configureAuthentication: false);
            SCDC.Modules.Community.CommunityModule.AddCommunityModule(services, context.Configuration, "Development");
            services.AddControllers().AddApplicationPart(typeof(IdentityApi::SCDC.Identity.Api.Controllers.Identity.AuthController).Assembly);
            services.AddControllers().AddApplicationPart(typeof(CommunityApi::SCDC.Community.Api.Controllers.Community.ServersController).Assembly);
            services.Configure<Swashbuckle.AspNetCore.SwaggerGen.SwaggerGenOptions>(options =>
            {
                var original=options.SchemaGeneratorOptions.SchemaIdSelector;
                options.CustomSchemaIds(type=>type.Namespace?.StartsWith("SCDC.Identity.Api",StringComparison.Ordinal)==true
                    ? "Identity"+original(type)
                    : type.Namespace?.StartsWith("SCDC.Community.Api.Errors",StringComparison.Ordinal)==true
                        ? "Community"+original(type) : original(type));
                options.OperationFilter<CommunityApi::SCDC.Community.Api.OpenApi.CommunityServerViewOperationFilter>();
                options.SchemaFilter<CommunityApi::SCDC.Community.Api.OpenApi.CommunityResponseSchemaFilter>();
            });
            // Requests drive provisioning deterministically. Recovery tests explicitly
            // start the worker; unrelated factory instances must not steal fault fixtures.
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                && (d.ImplementationType == typeof(SCDC.Modules.Community.Infrastructure.ChannelProvisionWorker)
                    || d.ImplementationType == typeof(SCDC.Modules.Identity.Infrastructure.Email.IdentityEmailWorker)
                    || d.ImplementationType == typeof(SCDC.Modules.Identity.Infrastructure.Retention.IdentityRetentionWorker)
                    || d.ImplementationType == typeof(SCDC.Modules.Community.Infrastructure.Invitations.InvitationCleanupWorker))).ToArray())
                services.Remove(descriptor);
            services
                .AddControllers()
                .AddApplicationPart(typeof(TestResponseController).Assembly);
        });
    }
}
