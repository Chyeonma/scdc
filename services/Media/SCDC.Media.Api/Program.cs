using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SCDC.Contracts.Identity;
using SCDC.Media.Api;
using SCDC.Media.Application;
using SCDC.Media.Domain;
using SCDC.Media.Infrastructure;
using SCDC.Media.Infrastructure.Authentication;
using SCDC.Shared.Core.Authentication;

var builder = WebApplication.CreateBuilder(args);
// Request URLs may carry temporary SFU/SignalR credentials. Never emit them in logs.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MediaRegistry>();
builder.Services.AddSingleton<ParticipationMonitor>();
builder.Services.AddSingleton<ProviderGate>();
builder.Services.AddSingleton(_ => {
    var connection = new NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("Media") ?? throw new InvalidOperationException("Media database required."));
    if (builder.Configuration["ConnectionStrings:MediaPasswordFile"] is { Length: > 0 } passwordFile)
        connection.Password = File.ReadAllText(passwordFile).Trim();
    return NpgsqlDataSource.Create(connection.ConnectionString);
});
builder.Services.AddScoped<ICallStore, CallStore>();
builder.Services.AddScoped<CallService>();
TimeSpan ClientTimeout(string section)
{
    var seconds = builder.Configuration.GetValue<int>($"{section}:TimeoutSeconds");
    if (seconds <= 0 || seconds > int.MaxValue / 1000)
        throw new InvalidOperationException($"{section}:TimeoutSeconds must be a positive HTTP timeout.");
    return TimeSpan.FromSeconds(seconds);
}
if (!Uri.TryCreate(builder.Configuration["Messaging:Endpoint"], UriKind.Absolute, out var messagingEndpoint)
    || messagingEndpoint.Scheme is not ("http" or "https") || messagingEndpoint.UserInfo.Length > 0)
    throw new InvalidOperationException("Messaging:Endpoint must be an HTTP or HTTPS endpoint.");
var messagingTimeout = ClientTimeout("Messaging");
var liveKitTimeout = ClientTimeout("LiveKit");
builder.Services.AddHttpClient<GroupDirectory>(client => {
    client.BaseAddress = messagingEndpoint;
    client.Timeout = messagingTimeout;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddSingleton(_ => new RedisSessionConnection(builder.Configuration, "Reader"));
builder.Services.AddSingleton<RedisSessionReader>();
builder.Services.AddSingleton<IAuthenticatedSessionReader>(services => services.GetRequiredService<RedisSessionReader>());
builder.Services.AddSingleton<ISessionStoreReadiness>(services => services.GetRequiredService<RedisSessionReader>());
builder.Services.AddSingleton<IdentityDirectoryClient>();
builder.Services.AddScoped<IIdentityAuthority, IdentityAuthority>();
builder.Services.AddSingleton(new LiveKitCloudOptions(builder.Configuration));
builder.Services.AddHttpClient<IMediaProvider, LiveKitProvider>(client => {
    client.Timeout = liveKitTimeout;
});
var trust = builder.Configuration.GetSection(JwtTrustOptions.SectionName).Get<JwtTrustOptions>() ?? new();
var keys = trust.LoadPublicKeys().Select(k => new RsaSecurityKey(k.Parameters) { KeyId = k.KeyId }).ToArray();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options => {
    options.MapInboundClaims = false; options.IncludeErrorDetails = false;
    options.TokenValidationParameters = new() {
        ValidateIssuer = true, ValidIssuer = trust.Issuer, ValidateAudience = true, ValidAudience = trust.Audience,
        ValidateIssuerSigningKey = true, IssuerSigningKeys = keys, ValidAlgorithms = [JwtTrustOptions.Algorithm],
        TryAllIssuerSigningKeys = false, ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
        ClockSkew = TimeSpan.FromSeconds(trust.ClockSkewSeconds)
    };
    options.Events = new() {
        OnMessageReceived = context => {
            if (context.Request.Method == "GET" && context.Request.Path == "/hubs/media")
                context.Token = context.Request.Query["access_token"];
            return Task.CompletedTask;
        },
        OnTokenValidated = async context => {
            if (!Guid.TryParse(context.Principal?.FindFirst("sub")?.Value, out var user)
                || !Guid.TryParse(context.Principal?.FindFirst("sid")?.Value, out var session)
                || !Guid.TryParse(context.Principal?.FindFirst("sst")?.Value, out var stamp)
                || !long.TryParse(context.Principal?.FindFirst("exp")?.Value, out var expiry))
            { context.Fail("Invalid identity claims."); return; }
            var access = await context.HttpContext.RequestServices.GetRequiredService<IAuthenticatedSessionReader>()
                .ReadAsync(new(user, session, stamp, DateTimeOffset.FromUnixTimeSeconds(expiry)), context.HttpContext.RequestAborted);
            if (!access.Allowed) context.Fail("The call session is no longer active.");
        }
    };
});
builder.Services.AddAuthorization(); builder.Services.AddSignalR(options => options.EnableDetailedErrors = false);
builder.Services.AddSingleton<IUserIdProvider, MediaUserIdProvider>(); builder.Services.AddHostedService<CallWorker>();
var app = builder.Build();
app.Use(async (context, next) => {
    try { await next(); }
    catch (Exception e) when (!context.Response.HasStarted) {
        var problem = e as MediaProblem;
        context.Response.StatusCode = problem?.Status ?? (e is NpgsqlException or AccessCheckException or HttpRequestException or OperationCanceledException ? 503 : 500);
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsJsonAsync(new { code = problem?.Code ?? "Media.Unavailable", detail = problem?.Message ?? "The call service is temporarily unavailable." });
    }
});
app.UseWebSockets(); app.UseAuthentication(); app.UseAuthorization();
app.MapGet("/api/v1/media/health", () => Results.Ok(new { status = "healthy" }));
app.MapGet("/api/v1/media/health/ready", async (NpgsqlDataSource data, ISessionStoreReadiness sessions,
    IIdentityAuthority identity, IMediaProvider provider, CancellationToken ct) => {
    await using var command = data.CreateCommand("SELECT 1 FROM media.calls LIMIT 1");
    await command.ExecuteScalarAsync(ct);
    return await sessions.IsReadyAsync(ct) && await identity.ReadyAsync(ct) && await provider.ReadyAsync(ct)
        ? Results.Ok(new { status = "ready", provider = "livekit-cloud" })
        : Results.Json(new { status = "unavailable" }, statusCode: 503);
});
app.MapHub<MediaHub>("/hubs/media", options => options.CloseOnAuthenticationExpiration = true);
var api = app.MapGroup("/api/v1/media").RequireAuthorization();
static MediaActor Actor(HttpContext http, Guid instance, MediaRegistry registry) => registry.Require(
    Guid.Parse(http.User.FindFirstValue("sub")!), Guid.Parse(http.User.FindFirstValue("sid")!), instance);
api.MapGet("/state", async (Guid clientInstanceId, HttpContext http, MediaRegistry registry, CallService service, ICallStore store, CancellationToken ct) => {
    http.Response.Headers.CacheControl = "no-store";
    var actor = Actor(http, clientInstanceId, registry); await service.Check(actor, ct);
    return Results.Ok(new { call = (await store.CurrentAsync(actor.UserId, ct))?.Snapshot(actor) });
});
api.MapGet("/calls/{id:guid}", async (Guid id, Guid clientInstanceId, HttpContext http, MediaRegistry registry, CallService service, ICallStore store, CancellationToken ct) => {
    http.Response.Headers.CacheControl = "no-store";
    var actor = Actor(http, clientInstanceId, registry); await service.Check(actor, ct); var call = await store.GetAsync(id, ct);
    if (!call.Contains(actor.UserId)) throw new MediaProblem(404, "Media.NotFound", "Call unavailable.");
    return Results.Ok(new { call = call.Snapshot(actor) });
});
api.MapPost("/group-calls", async (CreateGroupCall body, HttpContext http, MediaRegistry registry,
    CallService service, GroupDirectory directory, CancellationToken ct) => {
    var actor = Actor(http, body.ClientInstanceId, registry);
    var group = await directory.Read(body.GroupId, actor.UserId, http, ct);
    var call = await service.StartGroup(actor, group, body.ClientOperationId, ct);
    return Results.Ok(new { call = call.Snapshot(actor) });
});
api.MapPost("/calls", async (CreateCall body, HttpContext http, MediaRegistry registry, CallService service, CancellationToken ct) => {
    var actor = Actor(http, body.ClientInstanceId, registry);
    return Results.Ok(new { call = (await service.Create(actor, body.PeerUserId, body.ClientOperationId, ct)).Snapshot(actor) });
});
api.MapPost("/calls/{id:guid}/connection", async (Guid id, CallConnection body, HttpContext http, MediaRegistry registry, CallService service, ICallStore store, IMediaProvider provider, LiveKitCloudOptions cloud, GroupDirectory directory, ProviderGate gate, CancellationToken ct) => {
    http.Response.Headers.CacheControl = "no-store";
    await gate.Lock.WaitAsync(ct);
    try {
    var actor = Actor(http, body.ClientInstanceId, registry); var call = await store.GetAsync(id, ct);
    if (!call.Contains(actor.UserId)) throw new MediaProblem(404, "Media.NotFound", "Call unavailable.");
    if (!call.Owns(actor)) throw new MediaProblem(409, "Media.NotOwner", "This tab does not own the call.");
    if (call.GroupId is Guid group)
    {
        await service.Check(actor, ct);
        await directory.Read(group, actor.UserId, http, ct);
    }
    await service.CheckCall(call, ct);
    return Results.Ok(new { callId = call.Id, serverUrl = cloud.ServerUrl, token = provider.Token(call, actor) });
    } finally { gate.Lock.Release(); }
});
api.MapPost("/calls/{id:guid}/{action}", async (Guid id, string action, CallAction body, HttpContext http, ICallStore store, GroupDirectory directory, MediaRegistry registry, CallService service, CancellationToken ct) => {
    if (action is not ("accept" or "reject" or "cancel" or "end")) throw new MediaProblem(404, "Media.NotFound", "Unknown call action.");
    var actor = Actor(http, body.ClientInstanceId, registry);
    if (action == "accept" && (await store.GetAsync(id, ct)).GroupId is Guid group)
        await directory.Read(group, actor.UserId, http, ct);
    return Results.Ok(new { call = (await service.Act(id, actor, action, body.ExpectedVersion, body.ClientOperationId, ct)).Snapshot(actor) });
});
using (var scope = app.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<ICallStore>().RecoverAsync(CancellationToken.None);
app.Run();
public sealed record CreateGroupCall(Guid GroupId, Guid ClientInstanceId, Guid ClientOperationId);
public sealed record CreateCall(Guid PeerUserId, Guid ClientInstanceId, Guid ClientOperationId);
public sealed record CallAction(string ExpectedVersion, Guid ClientInstanceId, Guid ClientOperationId);
public sealed record CallConnection(Guid ClientInstanceId);
// Serializes room creation against cleanup after an end/revocation race.
public sealed class ProviderGate { public SemaphoreSlim Lock { get; } = new(1, 1); }
public partial class Program;
