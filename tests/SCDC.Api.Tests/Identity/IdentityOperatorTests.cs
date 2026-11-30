using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SCDC.Api.Tests.Infrastructure;
using SCDC.Modules.Identity.Infrastructure.Persistence;
using SCDC.Modules.Identity.Infrastructure.Transport;
using SCDC.Modules.Identity.Application;
using W = SCDC.Identity.Grpc.V1;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityOperatorTests(IdentityNetworkFixture fixture) : IClassFixture<IdentityNetworkFixture>
{
    private IConfiguration Config => fixture.IdentityHost.Services.GetRequiredService<IConfiguration>();
    private RpcTransport Transport(string peer = "identity-operator-test") => new(fixture.ClientSettings(peer));
    private W.IdentityOperator.IdentityOperatorClient Client(RpcTransport transport) => new(transport.Channel(fixture.IdentityRpc, "identity-service"));
    private static W.OperatorTarget Target(Guid id, string environment = "operator-test") => new() { Environment = environment, UserId = id.ToString("D") };
    private void Grant(Guid userId)
    {
        using var cert = X509CertificateLoader.LoadCertificateFromFile(fixture.ClientSettings("identity-operator-test")["InternalRpc:CertificatePath"]!);
        var root = "Modules:Identity:Operator";
        Config[root + ":Enabled"] = "true"; Config[root + ":Environment"] = "operator-test";
        var grant = root + ":Grants:" + cert.GetCertHashString(HashAlgorithmName.SHA256);
        Config[grant + ":OperatorId"] = "test-operator";
        Config[grant + ":Actions:0"] = "inspect"; Config[grant + ":Actions:1"] = "lock"; Config[grant + ":Actions:2"] = "unlock";
        Config[grant + ":UserIds:0"] = userId.ToString("D");
    }
    private static W.OperatorCommand Command(W.OperatorAccount state, string action) => new()
    {
        Target = Target(Guid.Parse(state.UserId)), OperationId = Guid.NewGuid().ToString("D"), Action = action,
        ExpectedStatus = state.Status, ExpectedVersion = state.Version, Decision = "TEST-DECISION-1", Reason = "Isolated account-state verification"
    };
    private async Task<W.OperatorResult> Complete(W.IdentityOperator.IdentityOperatorClient client, W.OperatorCommand command)
    {
        var result = await client.ExecuteAsync(command, deadline: DateTime.UtcNow.AddSeconds(12));
        var until = Stopwatch.StartNew();
        while (result.Phase == "fencing" && until.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(100);
            result = await client.GetOperationAsync(new() { Target = command.Target, OperationId = command.OperationId });
        }
        Assert.Equal("committed", result.Phase); return result;
    }

    [Fact]
    public async Task Dedicated_certificate_scope_environment_decision_and_version_are_required_before_any_write()
    {
        var a = await fixture.Actor(); var b = await fixture.Actor(); Grant(a.UserId);
        using var transport = Transport(); var client = Client(transport);
        var initial = await client.InspectAsync(Target(a.UserId));
        var request = Command(initial, "lock");
        async Task Denied(W.OperatorCommand body, StatusCode status)
        {
            var error = await Assert.ThrowsAsync<RpcException>(async () => await client.ExecuteAsync(body));
            Assert.Equal(status, error.StatusCode);
        }
        var wrongEnvironment = request.Clone(); wrongEnvironment.Target.Environment = "production";
        await Denied(wrongEnvironment, StatusCode.PermissionDenied);
        var wrongUser = request.Clone(); wrongUser.Target.UserId = b.UserId.ToString("D");
        await Denied(wrongUser, StatusCode.PermissionDenied);
        var noReason = request.Clone(); noReason.Reason = ""; await Denied(noReason, StatusCode.InvalidArgument);
        var noDecision = request.Clone(); noDecision.Decision = ""; await Denied(noDecision, StatusCode.InvalidArgument);
        var stale = request.Clone(); stale.ExpectedVersion++; await Denied(stale, StatusCode.FailedPrecondition);
        var wrongStatus = request.Clone(); wrongStatus.ExpectedStatus = "Suspended"; await Denied(wrongStatus, StatusCode.FailedPrecondition);
        using var deniedTransport = Transport("identity-operator-denied");
        Assert.Equal(StatusCode.PermissionDenied, (await Assert.ThrowsAsync<RpcException>(async () => await Client(deniedTransport).InspectAsync(Target(a.UserId)))).StatusCode);
        using var serviceTransport = Transport("chat-service");
        Assert.Equal(StatusCode.PermissionDenied, (await Assert.ThrowsAsync<RpcException>(async () => await Client(serviceTransport).InspectAsync(Target(a.UserId)))).StatusCode);
        var directory = new W.IdentityDirectory.IdentityDirectoryClient(transport.Channel(fixture.IdentityRpc,"identity-service"));
        Assert.Equal(StatusCode.PermissionDenied, (await Assert.ThrowsAsync<RpcException>(async () => await directory.LookupProfilesAsync(new()))).StatusCode);
        Config["Modules:Identity:Operator:Enabled"] = "false";
        await Denied(request, StatusCode.PermissionDenied);
        Config["Modules:Identity:Operator:Enabled"] = "true";
        Assert.Equal(initial, await client.InspectAsync(Target(a.UserId)));
        using var scope = fixture.IdentityHost.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM identity.operator_requests WHERE user_id={a.UserId}").SingleAsync());
    }

    [Fact]
    public async Task Lock_disconnects_DM_revokes_all_sessions_and_tokens_preserves_Community_and_history_and_unlock_requires_new_login()
    {
        var a = await fixture.Actor(); var b = await fixture.Actor(); Grant(a.UserId);
        var server = await fixture.Post(fixture.Community,"/api/v1/servers",new { clientOperationId=Guid.NewGuid(), name="Retained owner", visibility="public" },a.Token,201);
        var conversation = await fixture.Post(fixture.Chat,"/api/v1/direct-conversations",new { peerUserId=b.UserId },a.Token,200);
        var space = conversation!["id"]!.GetValue<string>();
        await fixture.Post(fixture.Chat,$"/api/v1/direct-conversations/{space}/messages",new {clientMessageId=Guid.NewGuid(),content="Retained history"},a.Token,200);
        await fixture.Post(fixture.Identity,"/api/v1/auth/forgot-password",new {email=a.Username+"@example.test"},null,202);
        await fixture.Post(fixture.Identity,"/api/v1/auth/login",new {login=a.Username,password="NetworkIdentity!2026"},null,200);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var hub = new HubConnectionBuilder().WithUrl(fixture.Chat.BaseAddress+"hubs/chat", options => options.AccessTokenProvider=()=>Task.FromResult<string?>(a.Token)).Build();
        hub.Closed += _ => { disconnected.TrySetResult(); return Task.CompletedTask; };
        await hub.StartAsync(); await hub.InvokeAsync("SubscribeConversation",new {conversationId=space});
        using var transport = Transport(); var client = Client(transport);
        var initial = await client.InspectAsync(Target(a.UserId));
        Guid stamp;
        using (var scope = fixture.IdentityHost.Services.CreateScope()) stamp = (await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().UserSecurityStates.SingleAsync(s=>s.UserId==a.UserId)).SecurityStamp;
        var operation = Command(initial,"lock"); var timer=Stopwatch.StartNew();
        var result=await Complete(client,operation);
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(timer.Elapsed<TimeSpan.FromSeconds(5),"DM must disconnect within 5 seconds from accepted lock (stronger than commit boundary).");
        var locked=await client.InspectAsync(Target(a.UserId)); Assert.Equal("Suspended",locked.Status);
        Assert.Equal(result,await client.ExecuteAsync(operation));
        var modified=operation.Clone();modified.Reason="Different request";
        Assert.Equal(StatusCode.FailedPrecondition,(await Assert.ThrowsAsync<RpcException>(async()=>await client.ExecuteAsync(modified))).StatusCode);
        await fixture.Post(fixture.Identity,"/api/v1/auth/login",new {login=a.Username,password="NetworkIdentity!2026"},null,403);
        await fixture.Post(fixture.Identity,"/api/v1/auth/refresh",new {refreshToken=a.Refresh},null,401);
        using (var scope=fixture.IdentityHost.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.NotEqual(stamp,(await db.UserSecurityStates.SingleAsync(s=>s.UserId==a.UserId)).SecurityStamp);
            Assert.False(await db.AuthSessions.AnyAsync(s=>s.UserId==a.UserId && s.RevokedAt==null));
            Assert.False(await db.AccountTokens.AnyAsync(t=>t.UserId==a.UserId && t.ConsumedAt==null));
            Assert.Contains("test-operator",(await db.SecurityEvents.SingleAsync(e=>e.UserId==a.UserId&&e.EventType=="account_locked")).Metadata);
        }
        await Complete(client,Command(locked,"unlock"));
        Assert.Equal("Active",(await client.InspectAsync(Target(a.UserId))).Status);
        await fixture.Post(fixture.Identity,"/api/v1/auth/refresh",new {refreshToken=a.Refresh},null,401);
        var login=await fixture.Post(fixture.Identity,"/api/v1/auth/login",new {login=a.Username,password="NetworkIdentity!2026"},null,200);
        using var request=new HttpRequestMessage(HttpMethod.Get,"/api/v1/servers/"+server!["id"]!.GetValue<string>());
        request.Headers.Authorization=new("Bearer",login!["accessToken"]!.GetValue<string>());
        var retained=await fixture.Community.SendAsync(request);Assert.Equal(HttpStatusCode.OK,retained.StatusCode);
        Assert.Contains(a.UserId.ToString(),await retained.Content.ReadAsStringAsync());
        using var history=new HttpRequestMessage(HttpMethod.Get,$"/api/v1/direct-conversations/{space}/messages");
        history.Headers.Authorization=new("Bearer",b.Token);
        var messages=await fixture.Chat.SendAsync(history);Assert.Equal(HttpStatusCode.OK,messages.StatusCode);Assert.Contains("Retained history",await messages.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unlock_of_unverified_account_does_not_verify_or_revive_email_links()
    {
        var username="op_"+Guid.NewGuid().ToString("N")[..16];
        var created=await fixture.Post(fixture.Identity,"/api/v1/auth/register",new {username,displayName="Pending",email=username+"@example.test",password="NetworkIdentity!2026"},null,201);
        var id=Guid.Parse(created!["userId"]!.GetValue<string>());Grant(id);
        using var transport=Transport();var client=Client(transport);
        await Complete(client,Command(await client.InspectAsync(Target(id)),"lock"));
        await Complete(client,Command(await client.InspectAsync(Target(id)),"unlock"));
        var state=await client.InspectAsync(Target(id));Assert.Equal("PendingVerification",state.Status);Assert.False(state.EmailVerified);
        await fixture.Post(fixture.Identity,"/api/v1/auth/verify-email",new {token=created["developmentVerificationToken"]!.GetValue<string>()},null,400);
        await fixture.Post(fixture.Identity,"/api/v1/auth/login",new {login=username,password="NetworkIdentity!2026"},null,403);
    }

    [Fact]
    public async Task Lost_remote_ack_and_concurrent_duplicate_lock_converge_to_one_operation_and_audit()
    {
        var actor=await fixture.Actor();Grant(actor.UserId);
        using var transport=Transport();var client=Client(transport);
        var command=Command(await client.InspectAsync(Target(actor.UserId)),"lock");
        fixture.OwnerFaults.DropNextAck=1;
        var results=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Complete(client,command)));
        Assert.All(results,r=>Assert.Equal(command.OperationId,r.OperationId));
        Assert.Equal(1,fixture.OwnerFaults.Dropped);
        using var scope=fixture.IdentityHost.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(1,await db.SecurityEvents.CountAsync(e=>e.UserId==actor.UserId&&e.EventType=="account_locked"));
        Assert.Equal(1,await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM identity.operator_requests WHERE user_id={actor.UserId}").SingleAsync());
    }

    [Fact]
    public async Task Concurrent_login_refresh_and_DM_send_cannot_leave_an_accessible_session_after_lock()
    {
        var actor=await fixture.Actor();var peer=await fixture.Actor();Grant(actor.UserId);
        var conversation=await fixture.Post(fixture.Chat,"/api/v1/direct-conversations",new {peerUserId=peer.UserId},actor.Token,200);
        var space=conversation!["id"]!.GetValue<string>();
        using var transport=Transport();var client=Client(transport);
        var command=Command(await client.InspectAsync(Target(actor.UserId)),"lock");
        var locking=Complete(client,command);
        var login=fixture.Identity.PostAsJsonAsync("/api/v1/auth/login",new {login=actor.Username,password="NetworkIdentity!2026"});
        var refresh=fixture.Identity.PostAsJsonAsync("/api/v1/auth/refresh",new {refreshToken=actor.Refresh});
        using var send=new HttpRequestMessage(HttpMethod.Post,$"/api/v1/direct-conversations/{space}/messages")
            {Content=JsonContent.Create(new {clientMessageId=Guid.NewGuid(),content="Concurrent with lock"})};
        send.Headers.Authorization=new("Bearer",actor.Token);
        var sending=fixture.Chat.SendAsync(send);
        await locking;
        foreach(var response in await Task.WhenAll(login,refresh))
        {
            using(response)
            {
                Assert.Contains(response.StatusCode,new[]{HttpStatusCode.OK,HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,HttpStatusCode.ServiceUnavailable});
                if(response.StatusCode!=HttpStatusCode.OK)continue;
                var auth=await response.Content.ReadFromJsonAsync<JsonElement>();
                using var request=new HttpRequestMessage(HttpMethod.Get,"/api/v1/users/me");
                request.Headers.Authorization=new("Bearer",auth.GetProperty("accessToken").GetString());
                Assert.Equal(HttpStatusCode.Unauthorized,(await fixture.Identity.SendAsync(request)).StatusCode);
            }
        }
        using var sent=await sending;
        Assert.Contains(sent.StatusCode,new[]{HttpStatusCode.OK,HttpStatusCode.Unauthorized,HttpStatusCode.Forbidden,HttpStatusCode.ServiceUnavailable});
        using var after=new HttpRequestMessage(HttpMethod.Post,$"/api/v1/direct-conversations/{space}/messages")
            {Content=JsonContent.Create(new {clientMessageId=Guid.NewGuid(),content="After lock"})};
        after.Headers.Authorization=new("Bearer",actor.Token);
        Assert.Equal(HttpStatusCode.Unauthorized,(await fixture.Chat.SendAsync(after)).StatusCode);
    }

    [Fact]
    public async Task Retention_keeps_operator_status_and_idempotent_replay_after_terminal_command_payload_is_gone()
    {
        var actor=await fixture.Actor();Grant(actor.UserId);
        using var transport=Transport();var client=Client(transport);
        var state=await client.InspectAsync(Target(actor.UserId));var wire=Command(state,"lock");
        var command=new AccountOperation(Guid.Parse(wire.OperationId),wire.Target.Environment,actor.UserId,wire.Action,
            wire.ExpectedVersion,wire.ExpectedStatus,wire.Decision,wire.Reason);
        var fingerprint=Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {operatorId="test-operator",command}))));
        using(var scope=fixture.IdentityHost.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<IdentityDbContext>();var ended=DateTimeOffset.UtcNow.AddDays(-8);
            // Historical terminal fixture, rather than altering the timestamp of an immutable accepted command.
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO identity.access_changes(operation_id,user_id,routing_generation,owners,phase,payload,command_fingerprint,created_at,committed_at,terminal_at) VALUES({command.OperationId},{actor.UserId},1,ARRAY['Community','Messaging'],1,'{{\"fixture\":true}}',{fingerprint},{ended},{ended},{ended})");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO identity.operator_requests(operation_id,user_id,fingerprint) VALUES({command.OperationId},{actor.UserId},{fingerprint})");
            await db.Database.ExecuteSqlRawAsync("SELECT identity.purge_technical_data()");
            Assert.Equal("{}",await db.Database.SqlQuery<string>($"SELECT payload::text AS \"Value\" FROM identity.access_changes WHERE operation_id={command.OperationId}").SingleAsync());
        }
        var status=await client.GetOperationAsync(new(){Target=wire.Target,OperationId=wire.OperationId});
        Assert.Equal("committed",status.Phase);Assert.Equal(status,await client.ExecuteAsync(wire));
        Assert.Equal("Active",(await client.InspectAsync(wire.Target)).Status); // Replay cannot perform a new lock.
    }

    [Fact]
    public async Task Command_line_tool_reads_private_files_and_inspects_executes_then_queries_same_operation_without_database_credentials()
    {
        var actor=await fixture.Actor();Grant(actor.UserId);
        using var transport=Transport();var state=await Client(transport).InspectAsync(Target(actor.UserId));var command=Command(state,"lock");
        var directory=Directory.CreateTempSubdirectory("scdc-operator-cli-").FullName;
        try
        {
            var settings=fixture.ClientSettings("identity-operator-test");
            var config=Path.Combine(directory,"connection.json");var request=Path.Combine(directory,"request.json");
            await File.WriteAllTextAsync(config,JsonSerializer.Serialize(new { endpoint=fixture.IdentityRpc,caPath=settings["InternalRpc:CaPath"],certificatePath=settings["InternalRpc:CertificatePath"],privateKeyPath=settings["InternalRpc:PrivateKeyPath"] }));
            await File.WriteAllTextAsync(request,JsonSerializer.Serialize(new { environment=command.Target.Environment,userId=command.Target.UserId,operationId=command.OperationId,action=command.Action,expectedVersion=command.ExpectedVersion,expectedStatus=command.ExpectedStatus,decision=command.Decision,reason=command.Reason }));
            if(!OperatingSystem.IsWindows()){File.SetUnixFileMode(config,UnixFileMode.UserRead|UnixFileMode.UserWrite);File.SetUnixFileMode(request,UnixFileMode.UserRead|UnixFileMode.UserWrite);}
            async Task<string> Run(string action)
            {
                var start=new ProcessStartInfo("dotnet"){RedirectStandardOutput=true,RedirectStandardError=true};
                start.ArgumentList.Add(Path.Combine(SCDC.Api.Tests.Community.CommunityMigrationTests.RepoRoot,"services/Identity/SCDC.Identity.Operator/bin/Release/net10.0/SCDC.Identity.Operator.dll"));
                foreach(var arg in new[]{action,config,request})start.ArgumentList.Add(arg);
                using var process=Process.Start(start)!;
                var output=await process.StandardOutput.ReadToEndAsync();var error=await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();Assert.True(process.ExitCode is 0 or 3,error);return output;
            }
            Assert.Contains("Active",await Run("inspect"));
            Assert.Contains(command.OperationId,await Run("execute"));
            await Complete(Client(transport),command);
            Assert.Contains("committed",await Run("status"));
        }
        finally{Directory.Delete(directory,true);}
    }
}
