using SCDC.Messaging.Application;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Messaging.Infrastructure;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Api.Realtime;

public sealed record SubscriptionAcknowledgement(Guid ConversationId, bool Subscribed);
public sealed record ChannelSubscriptionAcknowledgement(Guid ServerId, Guid ChannelId, bool Subscribed);

[Authorize]
public sealed class ChatHub(ConversationRegistry registry, IServiceScopeFactory scopes,
    GroupChatEvents groupEvents, TimeProvider clock, IConfiguration configuration) : Hub
{
    private int MaxSubscriptions => Math.Max(1, configuration.GetValue("Modules:Messaging:Realtime:MaxSubscriptionsPerConnection", 64));
    private int MaxConnectionsPerUser => Math.Max(1, configuration.GetValue("Modules:Messaging:Realtime:MaxConnectionsPerUser", 16));
    public override async Task OnConnectedAsync()
    {
        var p = Context.User;
        if (!Guid.TryParse(p?.FindFirst("sub")?.Value, out var user)
            || !Guid.TryParse(p?.FindFirst("sid")?.Value, out var sid)
            || !Guid.TryParse(p?.FindFirst("sst")?.Value, out var stamp)
            || !long.TryParse(p?.FindFirst("exp")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var exp))
            throw Problem(401, "Common.Unauthorized");
        var actor = new AuthenticatedSession(user, sid, stamp, DateTimeOffset.FromUnixTimeSeconds(exp));
        await CheckSession(actor);
        var context = Context;
        if (!registry.TryAdd(new(context.ConnectionId, actor, context.ConnectionAborted, context.Abort), MaxConnectionsPerUser))
            throw Problem(429, "CONNECTION_LIMIT_EXCEEDED");
        await base.OnConnectedAsync();
    }
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await registry.RemoveAsync(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
    public async Task<SubscriptionAcknowledgement> SubscribeConversation(JsonElement payload)
    {
        var space = Parse(payload); var entry = Entry();
        await entry.Gate.WaitAsync(Context.ConnectionAborted);
        try
        {
            if (entry.Closed) throw Problem(401, "Common.Unauthorized");
            if (!entry.HasSpace(space) && entry.SubscriptionCount >= MaxSubscriptions)
                throw Problem(429, "SUBSCRIPTION_LIMIT_EXCEEDED");
            await CheckSession(entry.Actor);
            await using var scope = scopes.CreateAsyncScope();
            var access = await scope.ServiceProvider.GetRequiredService<ConversationAccess>()
                .AuthorizeAsync(entry.Actor, space, Context.ConnectionAborted);
            if (access.IsFailure) throw Problem(access.Error.Code == "Common.Unauthorized" ? 401 : access.Error.Code == "RESOURCE_NOT_FOUND" ? 404 : 503, access.Error.Code);
            entry.AddSpace(space);
            return new(space, true);
        }
        finally { entry.Gate.Release(); }
    }
    public async Task<SubscriptionAcknowledgement> UnsubscribeConversation(JsonElement payload)
    {
        var space = Parse(payload); var entry = Entry();
        await entry.Gate.WaitAsync(Context.ConnectionAborted);
        try
        {
            if (entry.Closed) throw Problem(401, "Common.Unauthorized");
            await CheckSession(entry.Actor); entry.RemoveSpace(space); return new(space, false);
        }
        finally { entry.Gate.Release(); }
    }

    public async Task<ChannelSubscriptionAcknowledgement> SubscribeChannel(JsonElement payload)
    {
        var (serverId, channelId) = ParseChannel(payload);
        var entry = Entry();
        await entry.Gate.WaitAsync(Context.ConnectionAborted);
        try
        {
            if (entry.Closed) throw Problem(401, "Common.Unauthorized");
            if (!entry.Channels.ContainsKey(channelId) && entry.SubscriptionCount >= MaxSubscriptions)
                throw Problem(429, "SUBSCRIPTION_LIMIT_EXCEEDED");
            await CheckSession(entry.Actor);
            await using var scope = scopes.CreateAsyncScope();
            var access = await scope.ServiceProvider.GetRequiredService<ChannelRealtimeAccess>()
                .AuthorizeAsync(entry.Actor, serverId, channelId, Context.ConnectionAborted);
            if (access.IsFailure)
            {
                var status = access.Error.Code switch
                {
                    "Common.Unauthorized" => 401,
                    "ACCOUNT_ACCESS_DENIED" => 403,
                    "RESOURCE_NOT_FOUND" => 404,
                    "ACCESS_CHANGED" => 409,
                    _ => 503
                };
                throw Problem(status, access.Error.Code);
            }
            var grant = access.Value;
            entry.Channels[channelId] = new(grant.ServerId, grant.ChannelId, grant.MembershipId, grant.ChannelAccessEpoch);
            return new(serverId, channelId, true);
        }
        finally { entry.Gate.Release(); }
    }

    public async Task<ChannelSubscriptionAcknowledgement> UnsubscribeChannel(JsonElement payload)
    {
        var (serverId, channelId) = ParseChannel(payload);
        var entry = Entry();
        await entry.Gate.WaitAsync(Context.ConnectionAborted);
        try
        {
            if (entry.Closed) throw Problem(401, "Common.Unauthorized");
            await CheckSession(entry.Actor);
            if (entry.Channels.TryGetValue(channelId, out var current) && current.ServerId == serverId)
                entry.Channels.TryRemove(channelId, out _);
            return new(serverId, channelId, false);
        }
        finally { entry.Gate.Release(); }
    }

    public Task ReportGroupTyping(JsonElement payload) => ReportConversationTyping(payload, ConversationKind.Group);

    public Task ReportDirectTyping(JsonElement payload) => ReportConversationTyping(payload, ConversationKind.Direct);

    private async Task ReportConversationTyping(JsonElement payload, ConversationKind kind)
    {
        var space = Parse(payload);
        var entry = Entry();
        var token = Context.ConnectionAborted;
        await entry.Gate.WaitAsync(token);
        try
        {
            if (entry.Closed || !entry.HasSpace(space) || !AcceptTyping(entry)) return;
            await CheckSession(entry.Actor);
            await using var scope = scopes.CreateAsyncScope();
            if (!(await scope.ServiceProvider.GetRequiredService<ConversationAccess>()
                .AuthorizeAsync(entry.Actor, space, token, kind)).IsSuccess) return;
        }
        finally { entry.Gate.Release(); }
        await groupEvents.TypingAsync(space, entry.Actor.UserId, kind, token);
    }

    public async Task ReportChannelTyping(JsonElement payload)
    {
        var (serverId, channelId) = ParseChannel(payload);
        var entry = Entry();
        var token = Context.ConnectionAborted;
        await entry.Gate.WaitAsync(token);
        try
        {
            if (entry.Closed || !entry.Channels.TryGetValue(channelId, out var sub)
                || sub.ServerId != serverId || !AcceptTyping(entry)) return;
            await CheckSession(entry.Actor);
            await using var scope = scopes.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<ChannelRealtimeAccess>()
                .WithTypingAccessAsync(entry.Actor, serverId, channelId, sub.MembershipId, null, token)) return;
        }
        finally { entry.Gate.Release(); }
        await groupEvents.ChannelTypingAsync(serverId, channelId, entry.Actor.UserId, token);
    }

    private bool AcceptTyping(ConversationRegistry.Connection entry)
    {
        var now = clock.GetUtcNow();
        if (now - entry.LastTypingAt < TimeSpan.FromSeconds(2)) return false;
        entry.LastTypingAt = now;
        return true;
    }
    private ConversationRegistry.Connection Entry() => registry.Find(Context.ConnectionId) ?? throw Problem(401, "Common.Unauthorized");
    private async Task CheckSession(AuthenticatedSession actor)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (!(await scope.ServiceProvider.GetRequiredService<IAuthenticatedSessionReader>().ReadAsync(actor, Context.ConnectionAborted)).Allowed)
                throw Problem(401, "Common.Unauthorized");
        }
        catch (AccessCheckException e) { throw Problem(503, e.Code); }
        catch (Exception e) when (DatabaseAvailability.IsUnavailable(e)) { throw Problem(503, "AUTHORITY_UNAVAILABLE"); }
    }
    private static Guid Parse(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Count() != 1 || !p.TryGetProperty("conversationId", out var id)
            || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var space) || space == Guid.Empty)
            throw Problem(400, "Common.ValidationFailed");
        return space;
    }
    private static (Guid ServerId, Guid ChannelId) ParseChannel(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object
            || p.EnumerateObject().Count() != 2
            || !p.TryGetProperty("serverId", out var srv) || srv.ValueKind != JsonValueKind.String || !srv.TryGetGuid(out var serverId) || serverId == Guid.Empty
            || !p.TryGetProperty("channelId", out var ch) || ch.ValueKind != JsonValueKind.String || !ch.TryGetGuid(out var channelId) || channelId == Guid.Empty)
            throw Problem(400, "Common.ValidationFailed");
        return (serverId, channelId);
    }
    public static HubException Problem(int status, string code) => new(JsonSerializer.Serialize(new
    {
        type = "about:blank",
        title = status switch
        {
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            409 => "Conflict",
            429 => "Too Many Requests",
            _ => "Service Unavailable"
        },
        status,
        detail = "The requested subscription is not available.",
        errorCode = code
    }));
}
