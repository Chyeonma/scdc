using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SCDC.Modules.Identity.Infrastructure.Email;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityEmailConfigurationTests : IDisposable
{
    private readonly string directory=Directory.CreateTempSubdirectory("scdc-email-certificate-test-").FullName;
    private const string Password=" certificate fixture 123 ";
    private string FilePath(string name)=>Path.Combine(directory,name);
    private string Secret(string name,string content)
    {
        var path=FilePath(name);File.WriteAllText(path,content);
        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite);
        return path;
    }
    private string Certificate(string name,bool expired=false,bool publicOnly=false)
    {
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=SCDC email fixture",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10),DateTimeOffset.UtcNow.AddDays(expired?-1:10));
        var path=FilePath(name);
        File.WriteAllBytes(path,certificate.Export(publicOnly?X509ContentType.Cert:X509ContentType.Pfx,Password));
        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite);
        return path;
    }
    private Dictionary<string,string?> Settings=>new()
    {
        [Prefix+"PublicOrigin"]="https://app.example.test",[Prefix+"Enabled"]="false",
        [Prefix+"KeyRingPath"]=FilePath("email-ring"),[Prefix+"KeyCertificatePath"]=Certificate("active.pfx"),
        [Prefix+"KeyCertificatePasswordFile"]=Secret("certificate.password",Password+"\n")
    };
    private const string Prefix="Modules:Identity:Email:";
    private IHost Host(Dictionary<string,string?> settings)
    {
        var builder=Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{EnvironmentName="Staging",ContentRootPath=directory});
        builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddIdentityEmail(builder.Configuration);
        foreach(var entry in builder.Services.Where(s=>s.ServiceType==typeof(IHostedService)&&s.ImplementationType==typeof(IdentityEmailWorker)).ToArray())builder.Services.Remove(entry);
        return builder.Build();
    }

    [Theory]
    [InlineData("http_origin")]
    [InlineData("origin_path")]
    [InlineData("missing_certificate")]
    [InlineData("corrupt_certificate")]
    [InlineData("wrong_certificate_password")]
    [InlineData("certificate_without_private_key")]
    [InlineData("expired_active_certificate")]
    [InlineData("inline_smtp_secret")]
    [InlineData("inline_certificate_secret")]
    [InlineData("empty_smtp_file")]
    [InlineData("relative_ring")]
    [InlineData("missing_historical_certificate")]
    [InlineData("conflicting_password_sources")]
    public async Task Staging_rejects_invalid_or_inline_secret_configuration_at_startup_without_exposing_credentials(string scenario)
    {
        var settings=Settings;
        switch(scenario)
        {
            case "http_origin":settings[Prefix+"PublicOrigin"]="http://app.example.test";break;
            case "origin_path":settings[Prefix+"PublicOrigin"]="https://app.example.test/path";break;
            case "missing_certificate":settings[Prefix+"KeyCertificatePath"]=FilePath("missing.pfx");break;
            case "corrupt_certificate":settings[Prefix+"KeyCertificatePath"]=Secret("corrupt.pfx","not a certificate");break;
            case "wrong_certificate_password":settings[Prefix+"KeyCertificatePasswordFile"]=Secret("wrong.password","incorrect");break;
            case "certificate_without_private_key":settings[Prefix+"KeyCertificatePath"]=Certificate("public.cer",publicOnly:true);break;
            case "expired_active_certificate":settings[Prefix+"KeyCertificatePath"]=Certificate("expired.pfx",expired:true);break;
            case "inline_smtp_secret":settings[Prefix+"Enabled"]="true";settings[Prefix+"SenderAddress"]="sender@example.test";settings[Prefix+"AppPassword"]=Password;break;
            case "inline_certificate_secret":settings[Prefix+"KeyCertificatePasswordFile"]="";settings[Prefix+"KeyCertificatePassword"]=Password;break;
            case "empty_smtp_file":settings[Prefix+"Enabled"]="true";settings[Prefix+"SenderAddress"]="sender@example.test";settings[Prefix+"AppPasswordFile"]=Secret("smtp.password","");break;
            case "relative_ring":settings[Prefix+"KeyRingPath"]="relative-ring";break;
            case "missing_historical_certificate":settings[Prefix+"DecryptionCertificates:0:Path"]=FilePath("missing-history.pfx");break;
            case "conflicting_password_sources":settings[Prefix+"KeyCertificatePassword"]=Password;break;
        }
        using var host=Host(settings);
        var error=await Assert.ThrowsAsync<OptionsValidationException>(()=>host.StartAsync());
        Assert.False(error.ToString().Contains(Password,StringComparison.Ordinal),"Validation must not expose a secret.");
    }

    [Fact]
    public async Task Persistent_ring_is_encrypted_survives_restart_and_is_separate_from_cursor_keys()
    {
        var settings=Settings;string encrypted;
        using(var first=Host(settings))
        {
            await first.StartAsync();var ring=first.Services.GetRequiredService<IdentityEmailKeyRing>();
            encrypted=ring.Provider.CreateProtector("fixture").Protect("synthetic-envelope");
            await first.StopAsync();
        }
        var files=Directory.GetFiles(settings[Prefix+"KeyRingPath"]!,"key-*.xml");Assert.NotEmpty(files);
        Assert.All(files,path=>Assert.True(XDocument.Load(path).Descendants().Any(e=>e.Name.LocalName=="encryptedSecret"),"Key XML must be encrypted at rest."));
        using var second=Host(settings);await second.StartAsync();
        var provider=second.Services.GetRequiredService<IdentityEmailKeyRing>().Provider;
        Assert.True(provider.CreateProtector("fixture").Unprotect(encrypted)=="synthetic-envelope");
        var cursor=DataProtectionProvider.Create(new DirectoryInfo(FilePath("cursor-ring")),builder=>builder.SetApplicationName("SCDC.UserSearch"));
        Assert.Throws<CryptographicException>(()=>cursor.CreateProtector("fixture").Unprotect(encrypted));
        await second.StopAsync();
    }

    [Fact]
    public async Task Staging_refuses_a_plaintext_Development_ring_without_replacing_or_deleting_it()
    {
        var settings=Settings;
        var legacy=DataProtectionProvider.Create(new DirectoryInfo(settings[Prefix+"KeyRingPath"]!),builder=>builder.SetApplicationName("SCDC.Identity.Email"));
        _=legacy.CreateProtector("fixture").Protect("development-only");
        var files=Directory.GetFiles(settings[Prefix+"KeyRingPath"]!,"key-*.xml");
        using var staging=Host(settings);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>staging.StartAsync());
        Assert.Equal(files.Order(),Directory.GetFiles(settings[Prefix+"KeyRingPath"]!,"key-*.xml").Order());
    }

    [Fact]
    public async Task New_certificate_requires_old_decrypt_material_until_historical_keys_are_retired()
    {
        var settings=Settings;
        using(var first=Host(settings)){await first.StartAsync();await first.StopAsync();}
        var files=Directory.GetFiles(settings[Prefix+"KeyRingPath"]!,"key-*.xml");
        settings[Prefix+"KeyCertificatePath"]=Certificate("next.pfx");
        using var missing=Host(settings);
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>missing.StartAsync());
        Assert.False(error.ToString().Contains(Password,StringComparison.Ordinal));
        Assert.Equal(files.Order(),Directory.GetFiles(settings[Prefix+"KeyRingPath"]!,"key-*.xml").Order());
    }

    [Fact]
    public async Task Historical_expired_certificate_can_decrypt_and_explicit_rotation_writes_with_the_new_active_certificate()
    {
        var settings=Settings;var expired=Certificate("historical.pfx",expired:true);
        using var old=X509CertificateLoader.LoadPkcs12FromFile(expired,Password,X509KeyStorageFlags.EphemeralKeySet);
        var legacy=DataProtectionProvider.Create(new DirectoryInfo(settings[Prefix+"KeyRingPath"]!),builder=>builder.SetApplicationName("SCDC.Identity.Email").ProtectKeysWithCertificate(old));
        var protectedValue=legacy.CreateProtector("fixture").Protect("historical-envelope");
        settings[Prefix+"DecryptionCertificates:0:Path"]=expired;
        settings[Prefix+"DecryptionCertificates:0:PasswordFile"]=settings[Prefix+"KeyCertificatePasswordFile"];
        using(var overlap=Host(settings))
        {
            await overlap.StartAsync();var ring=overlap.Services.GetRequiredService<IdentityEmailKeyRing>();
            Assert.True(ring.Provider.CreateProtector("fixture").Unprotect(protectedValue)=="historical-envelope");
            var previous=ring.Keys.GetAllKeys().Select(k=>k.KeyId).ToArray();var next=ring.Rotate();
            Assert.DoesNotContain(next,previous);await overlap.StopAsync();
        }
        using var restarted=Host(settings);await restarted.StartAsync();
        var owner=restarted.Services.GetRequiredService<IdentityEmailKeyRing>();var fresh=owner.Provider.CreateProtector("fixture").Protect("new-envelope");
        using var active=X509CertificateLoader.LoadPkcs12FromFile(settings[Prefix+"KeyCertificatePath"]!,Password,X509KeyStorageFlags.EphemeralKeySet);
        var newOnly=DataProtectionProvider.Create(new DirectoryInfo(settings[Prefix+"KeyRingPath"]!),builder=>builder.SetApplicationName("SCDC.Identity.Email").ProtectKeysWithCertificate(active));
        Assert.True(newOnly.CreateProtector("fixture").Unprotect(fresh)=="new-envelope");
        Assert.Throws<CryptographicException>(()=>newOnly.CreateProtector("fixture").Unprotect(protectedValue));
        await restarted.StopAsync();
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Development")]
    public async Task Rotation_command_uses_only_email_files_without_database_or_network_credentials(string environment)
    {
        var settings=Settings;
        async Task<(int Exit,string Output,string Error)> Rotate()
        {
            var start=new ProcessStartInfo("dotnet"){RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add(Path.Combine(RedisAccessDatabase.Repo(),"services/Identity/SCDC.Identity.Api/bin/Release/net10.0/SCDC.Identity.Api.dll"));
            start.ArgumentList.Add("--rotate-email-key");
            foreach(var key in start.Environment.Keys.Where(k=>k.StartsWith("Modules__Identity__Email__",StringComparison.Ordinal)).ToArray())start.Environment.Remove(key);
            start.Environment["ASPNETCORE_ENVIRONMENT"]=environment;start.Environment["DOTNET_ENVIRONMENT"]=environment;
            start.Environment["ConnectionStrings__Identity"]="";
            foreach(var (key,value) in settings)start.Environment[key.Replace(":","__")]=value;
            using var process=Process.Start(start)!;
            var output=await process.StandardOutput.ReadToEndAsync();var error=await process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();
            return(process.ExitCode,output,error);
        }
        var result=await Rotate();Assert.Equal(0,result.Exit);Assert.True(result.Output.Contains("activated",StringComparison.Ordinal));
        settings[Prefix+"KeyCertificatePasswordFile"]=Secret("wrong.password","incorrect");
        var failure=await Rotate();Assert.Equal(1,failure.Exit);
        Assert.False((failure.Output+failure.Error).Contains(Password,StringComparison.Ordinal),"CLI must not print secrets.");
    }
    public void Dispose()=>Directory.Delete(directory,true);
}
