using Microsoft.Extensions.Configuration;
using SCDC.Media.Infrastructure;

namespace SCDC.Media.Tests;

public sealed class CloudSecretFileTests
{
    [Fact]
    public void Compose_secret_files_supply_the_project_configuration_without_environment_credentials()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scdc-cloud-unit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var url = Path.Combine(directory, "url"); var key = Path.Combine(directory, "key"); var secret = Path.Combine(directory, "secret");
            File.WriteAllText(url, "wss://scdc-test.livekit.cloud\n");
            File.WriteAllText(key, "unit-project-key\n");
            File.WriteAllText(secret, "unit-secret-which-has-at-least-32-characters\n");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["LiveKit:UrlFile"] = url, ["LiveKit:ApiKeyFile"] = key, ["LiveKit:ApiSecretFile"] = secret }).Build();
            var options = new LiveKitCloudOptions(config);
            Assert.Equal("wss://scdc-test.livekit.cloud", options.ServerUrl);
            Assert.Equal("unit-project-key", options.ApiKey);
            Assert.Equal("unit-secret-which-has-at-least-32-characters", options.ApiSecret);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
