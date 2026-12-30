using Microsoft.Extensions.Configuration;

namespace SCDC.Media.Infrastructure;

public sealed class LiveKitCloudOptions
{
    public string ServerUrl { get; }
    public Uri ApiUrl { get; }
    public string ApiKey { get; }
    public string ApiSecret { get; }

    public LiveKitCloudOptions(IConfiguration configuration)
    {
        var value = configuration["LIVEKIT_URL"] ?? configuration["LiveKit:Url"];
        if (configuration["LiveKit:UrlFile"] is { Length: > 0 } urlFile) value = File.ReadAllText(urlFile).Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != "wss"
            || !url.Host.EndsWith(".livekit.cloud", StringComparison.OrdinalIgnoreCase)
            || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0
            || url.Fragment.Length != 0 || url.AbsolutePath != "/")
            throw new InvalidOperationException("LIVEKIT_URL must be the wss:// project endpoint from LiveKit Cloud.");
        ServerUrl = url.GetLeftPart(UriPartial.Authority);
        ApiUrl = new UriBuilder(url) { Scheme = "https", Port = -1 }.Uri;
        ApiKey = Secret(configuration, "ApiKey");
        ApiSecret = Secret(configuration, "ApiSecret");
        if (ApiKey.Length is < 1 or > 128 || ApiSecret.Length < 32)
            throw new InvalidOperationException("Configure the LiveKit Cloud project API key and secret.");
    }

    private static string Secret(IConfiguration configuration, string name)
    {
        var path = configuration[$"LiveKit:{name}File"];
        return !string.IsNullOrWhiteSpace(path) ? File.ReadAllText(path).Trim()
            : configuration[$"LiveKit:{name}"] ?? "";
    }
}
