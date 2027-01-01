using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Contracts.Community;
using SCDC.Contracts.Identity;
using C = SCDC.Community.Grpc.V1;
using W = SCDC.Identity.Grpc.V1;

namespace SCDC.Messaging.Infrastructure.Transport;

public static class RemoteIdentityRegistration
{
    public static IServiceCollection AddRemoteIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<RpcTransport>();
        foreach (var owner in new[] { AccessOwner.Messaging })
        {
            services.AddKeyedScoped<IIdentityPermitIssuer>(owner, (provider, _) =>
                new GrpcIdentityPermits(provider.GetRequiredService<RpcTransport>(), configuration, owner));
            services.AddKeyedScoped<IChannelAccessPermitIssuer>(owner, (provider, _) =>
                new GrpcCommunityPermits(provider.GetRequiredService<RpcTransport>(), configuration, owner));
        }
        services.AddScoped<IUserDirectory, GrpcIdentityDirectory>();
        services.AddScoped<IHistoricalUserSummaryReader, GrpcIdentityDirectory>();
        var ring = configuration["Modules:Messaging:CursorKeyRingPath"]
            ?? configuration["Modules:Identity:UserSearch:CursorKeyRingPath"] ?? Path.Combine(AppContext.BaseDirectory, ".dm-keys", "user-search");
        var application = configuration["Modules:Messaging:CursorApplicationName"]
            ?? configuration["Modules:Identity:UserSearch:ApplicationName"] ?? "SCDC.UserSearch";
        services.AddKeyedSingleton<IDataProtectionProvider>("Messaging.Cursors", (_, _) => DataProtectionProvider.Create(new DirectoryInfo(ring), builder => builder.SetApplicationName(application)));
        return services;
    }
}

internal static class IdentityRpc
{
    public static W.IdentityAccess.IdentityAccessClient Access(RpcTransport transport, IConfiguration configuration) => new(Channel(transport, configuration));
    public static global::Grpc.Net.Client.GrpcChannel Channel(RpcTransport transport, IConfiguration configuration) => transport.Channel(
        configuration["InternalRpc:Identity:Endpoint"] ?? throw new InvalidOperationException("Identity RPC endpoint is required."), "identity-service");
    public static async Task<T> Run<T>(AsyncUnaryCall<T> call, CancellationToken ct)
    {
        using (call)
        {
            try { return await call.ResponseAsync.WaitAsync(ct); }
            catch (RpcException error)
            {
                var code = error.StatusCode == StatusCode.FailedPrecondition
                    ? RpcPeerGuard.PublicCode(error.Trailers.FirstOrDefault(item => item.Key == "scdc-error-code")?.Value) : "ACCESS_CHECK_UNAVAILABLE";
                throw new AccessCheckException(code);
            }
        }
    }
}

public sealed class GrpcIdentityPermits(RpcTransport transport, IConfiguration configuration, AccessOwner owner) : IIdentityPermitIssuer
{
    public async Task<IdentityPermit> AcquireAsync(PermitRequest request, CancellationToken ct)
    {
        var reply = await IdentityRpc.Run(IdentityRpc.Access(transport, configuration).AcquirePermitAsync(IdentityWire.Write(request, owner),
            deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: ct), ct);
        try
        {
            if (reply.Permit is null) throw new AccessCheckException();
            var permit = IdentityWire.Read(reply.Permit);
            if (permit.Owner != owner || permit.Request != request) throw new AccessCheckException();
            return permit;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or OverflowException) { throw new AccessCheckException(); }
    }
}

public sealed class GrpcIdentityDirectory(RpcTransport transport, IConfiguration configuration) : IUserDirectory, IHistoricalUserSummaryReader
{
    private async Task<IReadOnlyDictionary<Guid,UserSummary>> Lookup(IReadOnlyCollection<Guid> ids, string username, bool historical, CancellationToken ct)
    {
        if (ids.Count == 0 && username.Length == 0) return new Dictionary<Guid,UserSummary>();
        var query = new W.ProfileQuery { Username = username }; query.UserIds.AddRange(ids.Select(id => id.ToString("D")));
        var client = new W.IdentityDirectory.IdentityDirectoryClient(IdentityRpc.Channel(transport, configuration));
        var reply = await IdentityRpc.Run(historical
            ? client.LookupHistoricalAsync(query, deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: ct)
            : client.LookupProfilesAsync(query, deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: ct), ct);
        try
        {
            return reply.Items.ToDictionary(item => Guid.Parse(item.UserId), item =>
                new UserSummary(Guid.Parse(item.UserId), item.Username, item.DisplayName, item.Availability.Length == 0 ? null : item.Availability));
        }
        catch (Exception error) when (error is FormatException or ArgumentException) { throw new AccessCheckException(); }
    }
    public async Task<UserSummary?> FindByIdAsync(Guid userId, CancellationToken ct) => (await Lookup([userId], "", false, ct)).GetValueOrDefault(userId);
    public async Task<UserSummary?> FindByUsernameAsync(string username, CancellationToken ct) => (await Lookup([], username, false, ct)).Values.SingleOrDefault();
    public Task<IReadOnlyDictionary<Guid,UserSummary>> FindByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => Lookup(ids, "", false, ct);
    public Task<IReadOnlyDictionary<Guid,UserSummary>> ReadAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => Lookup(ids, "", true, ct);
}

public sealed class GrpcCommunityPermits(RpcTransport transport, IConfiguration configuration, AccessOwner owner) : IChannelAccessPermitIssuer
{
    public async Task<ChannelAccessPermit> AcquireAsync(ChannelAccessRequest request, CancellationToken cancellationToken)
    {
        var endpoint = configuration["InternalRpc:Community:Endpoint"] ?? throw new AccessCheckException();
        var peer = configuration["InternalRpc:Community:Peer"] ?? "community-service";
        var client = new C.CommunityAccess.CommunityAccessClient(transport.Channel(endpoint, peer));
        var reply = await ServiceRpc.ReadAsync(
            client.AcquirePermitAsync(CommunityWire.Write(request, owner), deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: cancellationToken),
            cancellationToken);
        return ServiceRpc.Decode(() =>
        {
            if (reply.Permit is null) throw new FormatException();
            var permit = CommunityWire.ReadChannelAccessPermit(reply.Permit);
            if (permit.Owner != owner || permit.Request != request) throw new FormatException();
            return permit;
        });
    }
}
