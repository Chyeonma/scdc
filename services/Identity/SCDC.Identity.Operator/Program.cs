using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using W = SCDC.Identity.Grpc.V1;

// One request per invocation. All credentials and decisions come from restricted files;
// neither passwords nor reason text appear in the process command line.
if (args.Length != 3 || args[0] is not ("inspect" or "execute" or "status"))
{
    Console.Error.WriteLine("Usage: SCDC.Identity.Operator inspect|execute|status <connection.json> <request.json>");
    return 2;
}
try
{
    var settings = JsonSerializer.Deserialize<Connection>(ReadPrivateFile(args[1]), JsonOptions()) ?? throw new FormatException();
    var command = JsonSerializer.Deserialize<Request>(ReadPrivateFile(args[2]), JsonOptions()) ?? throw new FormatException();
    if (!Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme != "https"
        || endpoint.AbsolutePath != "/" || endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0)
        throw new FormatException();
    using var ca = X509CertificateLoader.LoadCertificateFromFile(settings.CaPath);
    ReadPrivateFile(settings.PrivateKeyPath);
    using var own = X509Certificate2.CreateFromPemFile(settings.CertificatePath, settings.PrivateKeyPath);
    if (!own.GetNameInfo(X509NameType.DnsName, false).StartsWith("identity-operator-", StringComparison.Ordinal)) throw new FormatException();
    using var handler = new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(3),
        SslOptions = new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificates = new X509CertificateCollection { own },
            RemoteCertificateValidationCallback = (_, certificate, _, errors) => certificate is X509Certificate2 peer
                && (errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) == 0
                && peer.GetNameInfo(X509NameType.DnsName, false) == "identity-service" && Trusted(peer, ca)
        }
    };
    using var channel = GrpcChannel.ForAddress(endpoint, new GrpcChannelOptions
        { HttpHandler = handler, MaxRetryAttempts = 1, MaxReceiveMessageSize = 128 * 1024 });
    var client = new W.IdentityOperator.IdentityOperatorClient(channel);
    var target = new W.OperatorTarget { Environment = command.Environment, UserId = command.UserId };
    var deadline = DateTime.UtcNow.AddSeconds(12);
    object result = args[0] switch
    {
        "inspect" => await client.InspectAsync(target, deadline: deadline),
        "status" => await client.GetOperationAsync(new W.OperatorStatusQuery { Target = target, OperationId = command.OperationId }, deadline: deadline),
        _ => await client.ExecuteAsync(new W.OperatorCommand
        {
            Target = target, OperationId = command.OperationId, Action = command.Action,
            ExpectedStatus = command.ExpectedStatus, ExpectedVersion = command.ExpectedVersion,
            Decision = command.Decision, Reason = command.Reason
        }, deadline: deadline)
    };
    Console.WriteLine(JsonSerializer.Serialize(result));
    return result is W.OperatorResult { Phase: "fencing" } ? 3 : 0;
}
catch (RpcException error)
{
    var code = error.Trailers.GetValue("operator-error-code");
    Console.Error.WriteLine(code is "Operator.Denied" or "Operator.Invalid" or "Operator.Conflict" or "Operator.NotFound" or "Identity.UserNotFound"
        ? code : "Operation unconfirmed. Use status with the same operation ID; do not create a replacement request.");
    return 1;
}
catch (Exception)
{
    Console.Error.WriteLine("Operator configuration or request failed. Inspect status before retrying an unconfirmed operation.");
    return 1;
}

static JsonSerializerOptions JsonOptions() => new() { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
static string ReadPrivateFile(string path)
{
    if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
        throw new FormatException();
    return File.ReadAllText(path);
}
static bool Trusted(X509Certificate2 peer, X509Certificate2 ca)
{
    using var chain = new X509Chain();
    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
    chain.ChainPolicy.CustomTrustStore.Add(ca); chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
    chain.ChainPolicy.ApplicationPolicy.Add(new("1.3.6.1.5.5.7.3.1"));
    return chain.Build(peer);
}
sealed record Connection(string Endpoint, string CaPath, string CertificatePath, string PrivateKeyPath);
sealed record Request(string Environment, string UserId, string OperationId = "", string Action = "",
    int ExpectedVersion = 0, string ExpectedStatus = "", string Decision = "", string Reason = "");
