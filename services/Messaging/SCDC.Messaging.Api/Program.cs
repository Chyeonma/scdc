using Microsoft.AspNetCore.Mvc;
using SCDC.Messaging.Api.Observability;
using Microsoft.OpenApi;
using SCDC.Messaging.Api.Errors;
using SCDC.Messaging.Api.OpenApi;
using SCDC.Messaging.Api.Authentication;
using SCDC.Messaging.Api.InternalRpc;
using SCDC.Messaging.Infrastructure.Transport;
using SCDC.Messaging;
using SCDC.Messaging.Api.Realtime;
using SCDC.Messaging.Api;
using SCDC.Messaging.Infrastructure.Security;

if (args is ["--encrypt-message-storage"])
{
    var configuration = WebApplication.CreateBuilder().Configuration;
    var counts = await MessageStorageBackfill.RunAsync(configuration, CancellationToken.None);
    Console.WriteLine($"Encrypted {counts.Messages} messages and {counts.Edits} edit records.");
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddScdcTelemetry("scdc-messaging");
// Query credentials in WebSocket handshakes must never reach request-start diagnostics.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddConsumerAuthentication(builder.Configuration);
builder.Services.AddRemoteIdentity(builder.Configuration);
builder.Services.AddGrpc(options => { options.MaxReceiveMessageSize = 128 * 1024; options.Interceptors.Add<RpcPeerGuard>(); });
RpcTransport.ConfigureServer(builder);
if (builder.Configuration.GetValue("Hosting:CommunityEnabled", false))
    throw new InvalidOperationException("This host serves Messaging only. Community rollback requires a verified pre-extraction image.");
builder.Services.AddMessagingModule(builder.Configuration);
builder.Services.AddMessagingRealtime();
builder.Services.AddMessagingRateLimits(builder.Configuration);

var controllers = builder.Services.AddControllers();
builder.Services.AddApiProblemDetails();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        }
    });
});

builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "SCDC Messaging API",
        Version = "v1",
        Description = "SCDC Messaging host. Direct messaging, text history, edit/delete, outbox and authenticated SignalR; Identity and Community are separate services."
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Paste the access token returned by POST /api/v1/auth/login."
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document, null)] = []
    });
    options.OperationFilter<AuthenticationOperationFilter>();
});

var app = builder.Build();
app.UseScdcRequestTelemetry();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "SCDC Messaging API v1");
        options.DocumentTitle = "SCDC Messaging API";
        options.DisplayRequestDuration();
    });

    app.MapGet("/", () => Results.Redirect("/swagger"))
        .ExcludeFromDescription();
}

app.MapControllers();
app.MapGrpcService<MessagingIdentityFenceEndpoint>();
app.MapGrpcService<MessagingControlEndpoint>();
app.MapGrpcService<MessagingCommunityFenceEndpoint>();
app.MapGrpcService<MessagingChannelProvisionEndpoint>();
app.MapHub<ChatHub>("/hubs/chat", options => options.CloseOnAuthenticationExpiration = true);

await app.RunAsync();

public partial class Program;
