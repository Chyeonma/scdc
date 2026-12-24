using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Api.Tests.Infrastructure;
using SCDC.Modules.Identity.Domain;
using SCDC.Modules.Identity.Infrastructure.Email;
using SCDC.Modules.Identity.Infrastructure.Persistence;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityEmailStagingTests
{
    [Fact]
    public async Task Real_Staging_host_restarts_and_rotates_email_keys_with_development_tokens_off_and_no_replay_of_used_or_expired_links()
    {
        var directory=Directory.CreateTempSubdirectory("scdc-staging-email-").FullName;
        const string password="Staging certificate fixture 123";
        const string prefix="Modules:Identity:Email:";
        string Certificate(string name)
        {
            using var key=RSA.Create(2048);var request=new CertificateRequest("CN=SCDC staging email fixture",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(10));
            var path=Path.Combine(directory,name);File.WriteAllBytes(path,certificate.Export(X509ContentType.Pfx,password));return path;
        }
        var old=Certificate("old.pfx");var next=Certificate("new.pfx");var passwordFile=Path.Combine(directory,"certificate.password");
        await File.WriteAllTextAsync(passwordFile,password);
        var settings=new Dictionary<string,string?>
        {
            [prefix+"PublicOrigin"]="https://app.example.test",[prefix+"Enabled"]="false",
            [prefix+"KeyRingPath"]=Path.Combine(directory,"ring"),[prefix+"KeyCertificatePath"]=old,
            [prefix+"KeyCertificatePasswordFile"]=passwordFile,["Modules:Identity:ExposeDevelopmentTokens"]="true"
        };
        var sender=new Sender();
        var fixture=new IdentityNetworkFixture{EmailSender=sender,IdentityEnvironment="Staging",IdentityOverrides=settings};
        async Task<(Guid User,Guid Delivery)> Register(string? name=null)
        {
            var username=name??"stage_"+Guid.NewGuid().ToString("N")[..18];
            using var response=await fixture.Identity.PostAsJsonAsync("/api/v1/auth/register",new {username,displayName="Staging account",email=username+"@example.test",password="StagingAccount123"});
            Assert.Equal(HttpStatusCode.Created,response.StatusCode);
            var body=await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("developmentVerificationToken").ValueKind==JsonValueKind.Null,"Development token must stay off outside Development.");
            var user=body.GetProperty("userId").GetGuid();
            using var scope=fixture.IdentityHost.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            return(user,(await db.EmailDeliveries.SingleAsync(d=>d.UserId==user)).Id);
        }
        async Task<string> Token(Guid delivery)
        {
            using var scope=fixture.IdentityHost.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            return scope.ServiceProvider.GetRequiredService<AccountEmailQueue>().Unprotect(await db.EmailDeliveries.SingleAsync(d=>d.Id==delivery));
        }
        async Task Verify(string token,HttpStatusCode expected)
        {
            using var response=await fixture.Identity.PostAsJsonAsync("/api/v1/auth/verify-email",new {token});Assert.Equal(expected,response.StatusCode);
        }
        async Task Until(Func<Task<bool>> condition)
        {
            var timer=Stopwatch.StartNew();while(!await condition()){Assert.True(timer.Elapsed<TimeSpan.FromSeconds(10),"Staging worker must converge.");await Task.Delay(50);}
        }
        try
        {
            await fixture.InitializeAsync();
            var active=await Register();var expired=await Register();var used=await Register();
            var oldToken=await Token(active.Delivery);await Verify(await Token(used.Delivery),HttpStatusCode.NoContent);
            using(var scope=fixture.IdentityHost.Services.CreateScope())
            {
                var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE identity.account_tokens SET created_at=clock_timestamp()-interval '1 hour',expires_at=clock_timestamp()-interval '1 second' WHERE user_id={expired.User}");
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE identity.email_deliveries SET created_at=clock_timestamp()-interval '1 hour',envelope_expires_at=clock_timestamp()-interval '1 second' WHERE id={expired.Delivery}");
            }
            await fixture.RestartIdentityAsync(new Dictionary<string,string?>());
            Assert.True(oldToken==await Token(active.Delivery),"Pending envelope must survive restart on persistent keys.");
            var rotated=new Dictionary<string,string?>
            {
                [prefix+"KeyCertificatePath"]=next,[prefix+"DecryptionCertificates:0:Path"]=old,
                [prefix+"DecryptionCertificates:0:PasswordFile"]=passwordFile,[prefix+"Enabled"]="true"
            };
            // Actual maintenance command, without database credentials or a running SMTP host.
            var start=new ProcessStartInfo("dotnet"){RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add(Path.Combine(RedisAccessDatabase.Repo(),"services/Identity/SCDC.Identity.Api/bin/Release/net10.0/SCDC.Identity.Api.dll"));start.ArgumentList.Add("--rotate-email-key");
            foreach(var key in start.Environment.Keys.Where(k=>k.StartsWith("Modules__Identity__Email__",StringComparison.Ordinal)).ToArray())start.Environment.Remove(key);
            start.Environment["ASPNETCORE_ENVIRONMENT"]="Staging";start.Environment["DOTNET_ENVIRONMENT"]="Staging";start.Environment["ConnectionStrings__Identity"]="";
            foreach(var pair in settings.Concat(rotated))if(pair.Key.StartsWith(prefix,StringComparison.Ordinal))start.Environment[pair.Key.Replace(":","__")]=pair.Value;
            start.Environment["Modules__Identity__Email__Enabled"]="false";
            using(var process=Process.Start(start)!)
            {
                var output=await process.StandardOutput.ReadToEndAsync();var errors=await process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();
                Assert.Equal(0,process.ExitCode);Assert.False((output+errors).Contains(password,StringComparison.Ordinal),"Rotation logs must not expose a password.");
            }
            await fixture.RestartIdentityAsync(rotated);
            await Until(()=>Task.FromResult(sender.Messages.ContainsKey(active.Delivery)));
            Assert.False(sender.Messages.ContainsKey(expired.Delivery));Assert.False(sender.Messages.ContainsKey(used.Delivery));
            var first=sender.Messages[active.Delivery];
            Assert.True(first.Body.Contains("https://app.example.test/auth/verify#token=",StringComparison.Ordinal),"Email origin and route must match deployment.");
            var linkToken=Regex.Match(first.Body,@"#token=([A-Za-z0-9_-]+)").Groups[1].Value;
            Assert.True(linkToken==oldToken,"Rotation must preserve the old link, not issue a replacement.");
            await Verify(linkToken,HttpStatusCode.NoContent);await Verify(linkToken,HttpStatusCode.BadRequest);

            var name="stage_new_"+Guid.NewGuid().ToString("N")[..15];sender.BlockRecipient=name+"@example.test";
            var fresh=await Register(name);
            await Until(()=>Task.FromResult(sender.Messages.ContainsKey(fresh.Delivery)));
            using(var scope=fixture.IdentityHost.Services.CreateScope())
            {
                var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();var delivery=await db.EmailDeliveries.SingleAsync(d=>d.Id==fresh.Delivery);
                using var certificate=X509CertificateLoader.LoadPkcs12FromFile(next,password,X509KeyStorageFlags.EphemeralKeySet);
                var newOnly=DataProtectionProvider.Create(new DirectoryInfo(settings[prefix+"KeyRingPath"]!),builder=>builder.SetApplicationName("SCDC.Identity.Email").ProtectKeysWithCertificate(certificate));
                var raw=new AccountEmailQueue(db,newOnly).Unprotect(delivery);
                Assert.True(raw==Regex.Match(sender.Messages[fresh.Delivery].Body,@"#token=([A-Za-z0-9_-]+)").Groups[1].Value,"New envelopes must decrypt with only the new certificate.");
            }
            sender.Release.TrySetResult();
            await Until(async()=>
            {
                using var scope=fixture.IdentityHost.Services.CreateScope();return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().EmailDeliveries.AnyAsync(d=>d.Id==fresh.Delivery&&d.Status==EmailDeliveryStatus.ProviderAccepted);
            });
            await Verify(Regex.Match(sender.Messages[fresh.Delivery].Body,@"#token=([A-Za-z0-9_-]+)").Groups[1].Value,HttpStatusCode.NoContent);
            await fixture.RestartIdentityAsync(rotated);await Task.Delay(1200);
            Assert.Equal(2,sender.Messages.Count);Assert.All(sender.Counts.Values,count=>Assert.Equal(1,count));
        }
        finally{sender.Release.TrySetResult();await fixture.DisposeAsync();Directory.Delete(directory,true);}
    }

    private sealed class Sender : IAccountEmailSender
    {
        public ConcurrentDictionary<Guid,AccountEmail> Messages { get; }=new();
        public ConcurrentDictionary<Guid,int> Counts { get; }=new();
        public string? BlockRecipient { get; set; }
        public TaskCompletionSource Release { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<EmailSendResult> SendAsync(AccountEmail email,CancellationToken ct)
        {
            Messages[email.DeliveryId]=email;Counts.AddOrUpdate(email.DeliveryId,1,(_,value)=>value+1);
            if(email.Recipient==BlockRecipient)await Release.Task.WaitAsync(ct);
            return new(true,false);
        }
    }
}
