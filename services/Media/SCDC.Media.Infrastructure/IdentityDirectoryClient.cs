using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using SCDC.Media.Domain;
using W = SCDC.Identity.Grpc.V1;

namespace SCDC.Media.Infrastructure;

// Uses only the public Identity contract, never another owner's implementation or database.
public sealed class IdentityDirectoryClient : IDisposable
{
    private readonly X509Certificate2 ca;
    private readonly X509Certificate2 own;
    private readonly GrpcChannel channel;

    public IdentityDirectoryClient(IConfiguration configuration)
    {
        if (!Uri.TryCreate(configuration["InternalRpc:Identity:Endpoint"], UriKind.Absolute, out var address) || address.Scheme != "https")
            throw new InvalidOperationException("An HTTPS Identity RPC endpoint is required.");
        ca = X509CertificateLoader.LoadCertificateFromFile(configuration["InternalRpc:CaPath"]!);
        own = X509Certificate2.CreateFromPemFile(configuration["InternalRpc:CertificatePath"]!, configuration["InternalRpc:PrivateKeyPath"]!);
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromMilliseconds(500),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = new X509CertificateCollection { own },
                RemoteCertificateValidationCallback = (_, certificate, _, errors) => certificate is X509Certificate2 peer
                    && (errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) == 0
                    && peer.GetNameInfo(X509NameType.DnsName, false) == "identity-service" && Trusted(peer)
            }
        };
        channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        { HttpHandler = handler, DisposeHttpClient = true, MaxRetryAttempts = 1, MaxReceiveMessageSize = 128 * 1024 });
    }

    private bool Trusted(X509Certificate2 peer)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new("1.3.6.1.5.5.7.3.1"));
        return chain.Build(peer);
    }

    public async Task<PublicUser> ProfileAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            var query = new W.ProfileQuery(); query.UserIds.Add(userId.ToString("D"));
            using var call = new W.IdentityDirectory.IdentityDirectoryClient(channel)
                .LookupProfilesAsync(query, deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: ct);
            var reply = await call.ResponseAsync;
            if (reply.Items.Count == 0) throw new MediaProblem(404, "Media.PeerUnavailable", "The call participant is unavailable.");
            if (reply.Items.Count != 1 || reply.Items[0].UserId != userId.ToString("D"))
                throw new MediaProblem(503, "Media.AuthorityUnavailable", "Invalid Identity response.");
            var user = reply.Items[0]; return new(userId, user.Username, user.DisplayName);
        }
        catch (RpcException) { throw new MediaProblem(503, "Media.AuthorityUnavailable", "Identity RPC is unavailable."); }
    }

    public async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try
        {
            using var call = new W.IdentityAccess.IdentityAccessClient(channel)
                .ProbeAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: ct);
            return (await call.ResponseAsync).Ready;
        }
        catch (RpcException) { return false; }
    }

    public void Dispose() { channel.Dispose(); own.Dispose(); ca.Dispose(); }
}
