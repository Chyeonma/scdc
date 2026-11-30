using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SCDC.Modules.Identity.Infrastructure.Email;

internal static class IdentityEmailModule
{
    public static void AddIdentityEmail(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityEmailKeys(configuration);
        services.AddScoped<AccountEmailQueue>();
        services.AddScoped<IdentityEmailProcessor>();
        services.AddSingleton<IAccountEmailSender, GmailSmtpEmailSender>();
        services.AddHostedService<IdentityEmailWorker>();
    }

    public static void AddIdentityEmailKeys(this IServiceCollection services,IConfiguration configuration)
    {
        services.AddOptions<IdentityEmailOptions>().Bind(configuration.GetSection(IdentityEmailOptions.SectionName))
            .Validate<IHostEnvironment>((options, environment) => options.HasValidOrigin(environment.IsDevelopment()),
                "Email PublicOrigin must be an HTTPS origin; HTTP is allowed in Development.")
            .Validate(options => !options.Enabled || options.HasCredentials(),
                "Enabled Gmail email requires SenderAddress and exactly one AppPassword or AppPasswordFile.")
            .Validate(options => options.PollSeconds is >= 1 and <= 30 && options.BatchSize is >= 1 and <= 100
                && options.SendTimeoutSeconds is >= 1 and <= 20 && options.LeaseSeconds > options.SendTimeoutSeconds + 5
                && options.MaxAttempts is >= 1 and <= 5, "Invalid email worker timing or batch settings.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.KeyRingPath), "Email KeyRingPath is required.")
            .Validate<IHostEnvironment>((options, environment) => environment.IsDevelopment() || options.UsesSecretFilesOutsideDevelopment(),
                "Outside Development email secrets require files, an absolute certificate path and a persistent absolute key ring path.")
            .Validate<IHostEnvironment>((options, environment) => IdentityEmailKeyRing.HasValidCertificates(options,environment.IsDevelopment()),
                "Email certificates must be readable RSA private-key files; active certificate must be valid, with a single password source.")
            .ValidateOnStart();
        // Email envelopes and cursor keys have separate rings, application names and purposes.
        services.AddSingleton<IdentityEmailKeyRing>();
        services.AddKeyedSingleton<IDataProtectionProvider>("Identity.Email",(provider,_)=>provider.GetRequiredService<IdentityEmailKeyRing>().Provider);
        services.AddHostedService<IdentityEmailKeyRingStartup>();
    }
}
