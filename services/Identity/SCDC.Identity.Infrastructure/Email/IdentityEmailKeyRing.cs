using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace SCDC.Modules.Identity.Infrastructure.Email;

// An isolated Data Protection graph, ring, application name and certificate lifecycle.
// Its private container owns only DP services; it never resolves application/host dependencies.
internal sealed class IdentityEmailKeyRing : IDisposable
{
    private readonly ServiceProvider services;
    private readonly List<X509Certificate2> certificates=[];
    private readonly IdentityEmailOptions options;
    private readonly DirectoryInfo directory;
    private readonly bool requireEncryptedKeys;
    public IDataProtectionProvider Provider=>services.GetRequiredService<IDataProtectionProvider>();
    internal IKeyManager Keys=>services.GetRequiredService<IKeyManager>();

    public IdentityEmailKeyRing(IOptions<IdentityEmailOptions> settings,IHostEnvironment environment)
    {
        options=settings.Value;
        requireEncryptedKeys=!environment.IsDevelopment();
        try
        {
            directory=Directory.CreateDirectory(Path.GetFullPath(options.KeyRingPath,environment.ContentRootPath));
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(directory.FullName,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            var collection=new ServiceCollection();
            var builder=collection.AddDataProtection().PersistKeysToFileSystem(directory).SetApplicationName("SCDC.Identity.Email");
            if(options.KeyCertificatePath.Length>0)
            {
                var active=Load(options.KeyCertificatePath,options.ReadCertificatePassword());certificates.Add(active);
                foreach(var historical in options.DecryptionCertificates)certificates.Add(Load(historical.Path,IdentityEmailOptions.ReadCertificatePasswordFile(historical.PasswordFile)));
                builder.ProtectKeysWithCertificate(active).UnprotectKeysWithAnyCertificate(certificates.ToArray());
            }
            services=collection.BuildServiceProvider();
        }
        catch
        {
            foreach(var certificate in certificates)certificate.Dispose();
            throw new InvalidOperationException("Identity email key ring could not be initialized; check its files and certificate configuration.");
        }
    }

    internal static X509Certificate2 Load(string path,string password)=>X509CertificateLoader.LoadPkcs12FromFile(path,password,X509KeyStorageFlags.EphemeralKeySet);

    public static bool HasValidCertificates(IdentityEmailOptions settings,bool development)
    {
        var loaded=new List<X509Certificate2>();
        try
        {
            if(settings.KeyCertificatePassword.Length>0 && settings.KeyCertificatePasswordFile.Length>0)return false;
            if(settings.KeyCertificatePath.Length==0)return development && settings.DecryptionCertificates.Length==0;
            var active=Load(settings.KeyCertificatePath,settings.ReadCertificatePassword());loaded.Add(active);
            if(active.NotBefore.ToUniversalTime()>DateTime.UtcNow || active.NotAfter.ToUniversalTime()<=DateTime.UtcNow)return false;
            if(settings.DecryptionCertificates.Length>8)return false;
            foreach(var item in settings.DecryptionCertificates)loaded.Add(Load(item.Path,IdentityEmailOptions.ReadCertificatePasswordFile(item.PasswordFile)));
            foreach(var certificate in loaded)
            {
                using var key=certificate.GetRSAPrivateKey();
                if(!certificate.HasPrivateKey || key is null)return false;
            }
            return loaded.Select(c=>c.Thumbprint).Distinct(StringComparer.Ordinal).Count()==loaded.Count;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException){return false;}
        finally{foreach(var certificate in loaded)certificate.Dispose();}
    }

    public void Validate()
    {
        try
        {
            if(requireEncryptedKeys)
                foreach(var file in directory.EnumerateFiles("key-*.xml"))
                    if(!XDocument.Load(file.FullName).Descendants().Any(e=>e.Name.LocalName=="encryptedSecret"))
                        throw new CryptographicException();
            // Includes expired keys: they can still be needed by old envelopes. Missing
            // decrypt certificates must fail startup instead of silently replacing a ring.
            foreach(var key in Keys.GetAllKeys().Where(k=>!k.IsRevoked))_ = key.Descriptor;
            var probe=Provider.CreateProtector("Identity.Email.StartupCheck.v1");
            if(probe.Unprotect(probe.Protect("startup-probe"))!="startup-probe")throw new CryptographicException();
        }
        catch{throw new InvalidOperationException("Identity email key ring is unavailable; retain certificates required by its existing keys.");}
    }

    public Guid Rotate()
    {
        if(options.KeyCertificatePath.Length==0)throw new InvalidOperationException("Email key rotation requires a configured certificate.");
        Validate();
        var now=DateTimeOffset.UtcNow;
        return Keys.CreateNewKey(now,now.AddDays(90)).KeyId;
    }
    public void Dispose(){services.Dispose();foreach(var certificate in certificates)certificate.Dispose();}
}

internal sealed class IdentityEmailKeyRingStartup(IdentityEmailKeyRing keys) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken){keys.Validate();return Task.CompletedTask;}
    public Task StopAsync(CancellationToken cancellationToken)=>Task.CompletedTask;
}
