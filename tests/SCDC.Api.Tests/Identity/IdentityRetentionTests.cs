using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SCDC.Modules.Identity.Infrastructure.Retention;

namespace SCDC.Api.Tests.Identity;

public sealed class IdentityRetentionTests : IAsyncLifetime
{
    private readonly RedisAccessDatabase database=new();
    public Task InitializeAsync()=>database.InitializeAsync();
    public Task DisposeAsync()=>database.DisposeAsync();
    private readonly DateTimeOffset moment=new(DateTimeOffset.UtcNow.AddDays(-1).Ticks/10*10,TimeSpan.Zero);
    private string Runtime=>database.Configuration["ConnectionStrings:Identity"]!;
    private async Task<object?> Sql(string sql,params object[] values)=>await Run(database.Admin,sql,values);
    private static async Task<object?> Run(string connection,string sql,params object[] values)
    {
        await using var db=new NpgsqlConnection(connection);await db.OpenAsync();
        await using var command=new NpgsqlCommand(sql,db);
        for(var i=0;i<values.Length;i++)command.Parameters.AddWithValue("p"+i,values[i]);
        return await command.ExecuteScalarAsync();
    }
    private async Task<JsonElement> Purge(int batch=25)=>JsonDocument.Parse((string)(await Run(Runtime,"SELECT identity.purge_technical_data(@p0,@p1)::text",moment,batch))!).RootElement;
    private async Task<Guid> User()
    {
        var id=Guid.NewGuid();
        await Sql("INSERT INTO identity.users(id,username,status,created_at,updated_at) VALUES(@p0,@p1,1,@p2,@p2); INSERT INTO identity.user_profiles(user_id,display_name) VALUES(@p0,'Retained profile'); INSERT INTO identity.user_security_states(user_id,security_stamp) VALUES(@p0,@p3)",id,"ret_"+id.ToString("N")[..20],moment.AddDays(-100),Guid.NewGuid());
        return id;
    }
    private async Task<Guid> Session(Guid user,DateTimeOffset expiry)
    {
        var id=Guid.NewGuid();
        await Sql("INSERT INTO identity.auth_sessions(id,user_id,created_at,last_seen_at,expires_at,device_name,user_agent,created_by_ip,last_seen_ip) VALUES(@p0,@p1,@p2,@p2,@p3,'device','agent','127.0.0.1','127.0.0.1')",id,user,moment.AddDays(-40),expiry);
        return id;
    }
    private static string Hash(Guid id)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString())));
    private async Task<Guid[]> Chain(Guid session,int length)
    {
        var ids=Enumerable.Range(0,length).Select(_=>Guid.NewGuid()).ToArray();
        foreach(var id in ids)await Sql("INSERT INTO identity.refresh_tokens(id,session_id,token_hash,created_at,expires_at,used_at) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",id,session,Hash(id),moment.AddDays(-30),moment.AddDays(2),moment.AddDays(-10));
        for(var i=1;i<ids.Length;i++)await Sql("UPDATE identity.refresh_tokens SET parent_token_id=@p0 WHERE id=@p1; UPDATE identity.refresh_tokens SET replaced_by_token_id=@p1 WHERE id=@p0",ids[i-1],ids[i]);
        return ids;
    }

    [Fact]
    public async Task Session_boundary_and_active_refresh_ancestry_survive_while_ended_details_are_purged_in_bounded_FK_safe_batches()
    {
        var user=await User();var active=await Session(user,moment.AddDays(20));var activeChain=await Chain(active,3);
        var before=await Session(user,moment.AddDays(-7).AddTicks(10));
        var at=await Session(user,moment.AddDays(-7));await Chain(at,4);
        var after=await Session(user,moment.AddDays(-8));await Chain(after,2);
        await Sql("INSERT INTO identity.access_scopes(scope_kind,user_id,session_id,current_epoch,retired) VALUES(2,@p0,@p1,9,true)",user,at);
        var stamp=await Sql("SELECT security_stamp FROM identity.user_security_states WHERE user_id=@p0",user);
        for(var i=0;i<10;i++)await Purge(1);
        Assert.Equal(3L,await Sql("SELECT count(*) FROM identity.refresh_tokens WHERE session_id=@p0",active));
        Assert.Equal(activeChain[1],await Sql("SELECT replaced_by_token_id FROM identity.refresh_tokens WHERE id=@p0",activeChain[0]));
        Assert.Equal(activeChain[0],await Sql("SELECT parent_token_id FROM identity.refresh_tokens WHERE id=@p0",activeChain[1]));
        Assert.Equal(0L,await Sql("SELECT count(*) FROM identity.refresh_tokens WHERE session_id IN(@p0,@p1)",at,after));
        Assert.Equal("device",await Sql("SELECT device_name FROM identity.auth_sessions WHERE id=@p0",before));
        Assert.Equal(DBNull.Value,await Sql("SELECT device_name FROM identity.auth_sessions WHERE id=@p0",at));
        Assert.Equal(9L,await Sql("SELECT current_epoch FROM identity.access_scopes WHERE session_id=@p0",at));
        Assert.Equal(stamp,await Sql("SELECT security_stamp FROM identity.user_security_states WHERE user_id=@p0",user));
        Assert.Equal("Retained profile",await Sql("SELECT display_name FROM identity.user_profiles WHERE user_id=@p0",user));
        Assert.Equal(0,(await Purge()).EnumerateObject().Where(p=>p.Name!="acquired").Sum(p=>p.Value.GetInt32()));
    }

    [Fact]
    public async Task Audit_masks_at_read_time_and_purges_at_exact_7_and_90_day_boundaries()
    {
        var user=await User();var ids=Enumerable.Range(0,6).Select(_=>Guid.NewGuid()).ToArray();
        var offsets=new[]{TimeSpan.FromDays(7)-TimeSpan.FromTicks(10),TimeSpan.FromDays(7),TimeSpan.FromDays(7)+TimeSpan.FromTicks(10),TimeSpan.FromDays(90)-TimeSpan.FromTicks(10),TimeSpan.FromDays(90),TimeSpan.FromDays(90)+TimeSpan.FromTicks(10)};
        for(var i=0;i<ids.Length;i++)await Sql("INSERT INTO identity.security_events(id,user_id,event_type,ip_address,user_agent,occurred_at) VALUES(@p0,@p1,'retention_test','127.0.0.1','private-agent',@p2)",ids[i],user,moment-offsets[i]);
        Assert.Equal(DBNull.Value,await Run(Runtime,"SELECT ip_address FROM identity.current_security_events WHERE id=@p0",ids[1]));
        Assert.Equal(0L,await Run(Runtime,"SELECT count(*) FROM identity.current_security_events WHERE id=@p0",ids[4]));
        await Purge();
        Assert.Equal("private-agent",await Sql("SELECT user_agent FROM identity.security_events WHERE id=@p0",ids[0]));
        foreach(var id in ids.Skip(1).Take(3))Assert.Equal(DBNull.Value,await Sql("SELECT user_agent FROM identity.security_events WHERE id=@p0",id));
        Assert.Equal(0L,await Sql("SELECT count(*) FROM identity.security_events WHERE id IN(@p0,@p1)",ids[4],ids[5]));
        await Sql("CREATE SCHEMA scdc_migrations"); // Extracted-owner grant script also protects its migration schema.
        await Run(database.Admin,await File.ReadAllTextAsync(Path.Combine(RedisAccessDatabase.Repo(),"database/postgres/identity/runtime-grants.sql")));
        await Assert.ThrowsAsync<PostgresException>(()=>Run(Runtime,"DELETE FROM identity.security_events WHERE user_id=@p0",user));
        await Assert.ThrowsAsync<PostgresException>(()=>Run(Runtime,"DELETE FROM identity.current_security_events WHERE user_id=@p0",user));
    }

    [Fact]
    public async Task Delivery_token_and_policy_FKs_keep_cooldown_and_never_remove_pending_or_newly_terminal_delivery()
    {
        var user=await User();var tokens=Enumerable.Range(0,3).Select(_=>Guid.NewGuid()).ToArray();var deliveries=Enumerable.Range(0,3).Select(_=>Guid.NewGuid()).ToArray();
        for(var i=0;i<tokens.Length;i++)
        {
            await Sql("INSERT INTO identity.account_tokens(id,user_id,purpose,token_hash,target_value,created_at,expires_at) VALUES(@p0,@p1,1,@p2,'fixture@example.test',@p3,@p4)",tokens[i],user,Hash(tokens[i]),moment.AddDays(-10),moment.AddDays(-7));
            await Sql("INSERT INTO identity.email_deliveries(id,user_id,account_token_id,outbox_event_id,purpose,recipient,protected_envelope,envelope_expires_at,status,next_attempt_at,created_at,terminal_at) VALUES(@p0,@p1,@p2,@p0,1,'fixture@example.test',CASE WHEN @p3=0 THEN 'protected' ELSE NULL END,@p4,@p3,@p5,@p5,CASE WHEN @p3=0 THEN NULL ELSE @p6 END)",deliveries[i],user,tokens[i],(short)(i==2?0:3),moment.AddDays(-7),moment.AddDays(-10),i==0?moment.AddDays(-7):moment.AddDays(-7).AddTicks(10));
        }
        var last=moment.AddSeconds(-30);
        await Sql("INSERT INTO identity.account_token_policies(user_id,purpose,last_issued_at,active_token_id) VALUES(@p0,1,@p1,@p2)",user,last,tokens[0]);
        await Purge();
        Assert.Equal(0L,await Sql("SELECT count(*) FROM identity.account_tokens WHERE id=@p0",tokens[0]));
        Assert.Equal(2L,await Sql("SELECT count(*) FROM identity.email_deliveries WHERE user_id=@p0",user));
        Assert.Equal("protected",await Sql("SELECT protected_envelope FROM identity.email_deliveries WHERE id=@p0",deliveries[2]));
        Assert.Equal(last.UtcDateTime,await Sql("SELECT last_issued_at FROM identity.account_token_policies WHERE user_id=@p0",user));
        Assert.Equal(DBNull.Value,await Sql("SELECT active_token_id FROM identity.account_token_policies WHERE user_id=@p0",user));
    }

    [Fact]
    public async Task Completed_payloads_are_compacted_but_receipts_fingerprints_pending_work_and_leases_remain()
    {
        var user=await User();var operations=Enumerable.Range(0,4).Select(_=>Guid.NewGuid()).ToArray();
        for(var i=0;i<operations.Length;i++)
            await Sql("INSERT INTO identity.access_changes(operation_id,user_id,routing_generation,owners,phase,payload,command_fingerprint,created_at,committed_at,terminal_at,lease_token,lease_until) VALUES(@p0,@p1,1,ARRAY['Community','Messaging'],@p2,'{\"Change\":{\"PasswordHash\":\"fixture\"}}',@p3,@p4,CASE WHEN @p2=1 THEN @p5 END,CASE WHEN @p2<>0 THEN @p5 END,CASE WHEN @p6 THEN @p0 END,CASE WHEN @p6 THEN @p7 END)",operations[i],user,(short)(i==1?0:i==2?2:1),Hash(operations[i]),moment.AddDays(-10),moment.AddDays(-7),i==3,moment.AddMinutes(1));
        await Sql("INSERT INTO identity.operator_requests(operation_id,user_id,fingerprint) VALUES(@p0,@p1,@p2)",operations[0],user,Hash(operations[0]));
        var published=Guid.NewGuid();var pending=Guid.NewGuid();
        foreach(var id in new[]{published,pending})await Sql("INSERT INTO identity.outbox_events(id,event_type,aggregate_type,aggregate_id,payload,occurred_at,available_at,published_at) VALUES(@p0,'fixture','User',@p1,'{\"fixture\":true}',@p2,@p2,CASE WHEN @p3 THEN @p4 END)",id,user,moment.AddDays(-10),id==published,moment.AddDays(-7));
        await Assert.ThrowsAsync<PostgresException>(()=>Run(Runtime,"UPDATE identity.access_changes SET payload='{}',payload_purged_at=@p0,version=version+1 WHERE operation_id=@p1",moment,operations[0]));
        await Purge();
        Assert.Equal("{}",await Sql("SELECT payload::text FROM identity.access_changes WHERE operation_id=@p0",operations[0]));
        Assert.Equal("{}",await Sql("SELECT payload::text FROM identity.access_changes WHERE operation_id=@p0",operations[2]));
        Assert.Contains("PasswordHash",(string)(await Sql("SELECT payload::text FROM identity.access_changes WHERE operation_id=@p0",operations[1]))!);
        Assert.Contains("PasswordHash",(string)(await Sql("SELECT payload::text FROM identity.access_changes WHERE operation_id=@p0",operations[3]))!);
        Assert.Equal(Hash(operations[0]),await Sql("SELECT fingerprint FROM identity.operator_requests WHERE operation_id=@p0",operations[0]));
        Assert.Equal("{}",await Sql("SELECT payload::text FROM identity.outbox_events WHERE id=@p0",published));
        Assert.NotEqual("{}",await Sql("SELECT payload::text FROM identity.outbox_events WHERE id=@p0",pending));
        Assert.Equal(0,(await Purge()).GetProperty("journal").GetInt32());
    }

    [Fact]
    public async Task Two_workers_rollback_and_retry_are_atomic_and_future_cutoffs_cannot_fast_forward_retention()
    {
        var user=await User();var session=await Session(user,moment.AddDays(-8));await Chain(session,2);
        await using(var first=new NpgsqlConnection(Runtime))
        {
            await first.OpenAsync();await using var tx=await first.BeginTransactionAsync();
            await using var command=new NpgsqlCommand("SELECT identity.purge_technical_data(@now,1)::text",first,tx);
            command.Parameters.AddWithValue("now",moment);
            Assert.True(JsonDocument.Parse((string)(await command.ExecuteScalarAsync())!).RootElement.GetProperty("acquired").GetBoolean());
            Assert.False((await Purge()).GetProperty("acquired").GetBoolean());
            await tx.RollbackAsync();
        }
        Assert.Equal(2L,await Sql("SELECT count(*) FROM identity.refresh_tokens WHERE session_id=@p0",session));
        Assert.Equal("device",await Sql("SELECT device_name FROM identity.auth_sessions WHERE id=@p0",session));
        await Purge();Assert.Equal(0L,await Sql("SELECT count(*) FROM identity.refresh_tokens WHERE session_id=@p0",session));
        await Assert.ThrowsAsync<PostgresException>(()=>Run(Runtime,"SELECT identity.purge_technical_data(@p0,25)",DateTimeOffset.UtcNow.AddDays(365)));
        await Assert.ThrowsAsync<PostgresException>(()=>Run(Runtime,"SELECT identity.purge_technical_data(@p0,101)",moment));
    }

    [Fact]
    public async Task Busy_users_and_pending_security_operations_are_skipped_instead_of_waiting_or_destroying_recovery_data()
    {
        var user=await User();var session=await Session(user,moment.AddDays(-8));await Chain(session,2);
        await using(var lockConnection=new NpgsqlConnection(database.Admin))
        {
            await lockConnection.OpenAsync();await using var tx=await lockConnection.BeginTransactionAsync();
            await using var command=new NpgsqlCommand("SELECT id FROM identity.users WHERE id=@id FOR NO KEY UPDATE",lockConnection,tx);
            command.Parameters.AddWithValue("id",user);await command.ExecuteScalarAsync();
            Assert.Equal(0,(await Purge()).GetProperty("sessions").GetInt32());
        }
        var operation=Guid.NewGuid();
        await Sql("INSERT INTO identity.access_changes(operation_id,user_id,routing_generation,owners,payload,command_fingerprint) VALUES(@p0,@p1,1,ARRAY['Community','Messaging'],'{}',@p2)",operation,user,Hash(operation));
        Assert.Equal(0,(await Purge()).GetProperty("sessions").GetInt32());
        Assert.Equal(2L,await Sql("SELECT count(*) FROM identity.refresh_tokens WHERE session_id=@p0",session));
        Assert.Equal("device",await Sql("SELECT device_name FROM identity.auth_sessions WHERE id=@p0",session));
    }

    [Fact]
    public async Task Hosted_worker_purges_through_the_runtime_credential_and_stops_cleanly()
    {
        var user=await User();var session=await Session(user,moment.AddDays(-8));await Chain(session,2);
        var config=new ConfigurationBuilder().AddInMemoryCollection(database.Configuration).Build();
        using var worker=new IdentityRetentionWorker(config,Options.Create(new IdentityRetentionOptions{PollSeconds=1,MaxBatches=1}),TimeProvider.System,NullLogger<IdentityRetentionWorker>.Instance);
        await worker.StartAsync(default);
        try
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while((long)(await Sql("SELECT count(*) FROM identity.refresh_tokens WHERE session_id=@p0",session))!>0)
            {Assert.True(timer.Elapsed<TimeSpan.FromSeconds(8));await Task.Delay(50);}
        }
        finally{await worker.StopAsync(default);}
        Assert.Equal(DBNull.Value,await Sql("SELECT device_name FROM identity.auth_sessions WHERE id=@p0",session));
    }

    [Fact]
    public async Task Seven_days_is_168_UTC_hours_even_when_the_database_session_crosses_a_DST_transition()
    {
        var asOf=new DateTimeOffset(2026,11,5,17,0,0,TimeSpan.Zero);var user=await User();var session=Guid.NewGuid();
        await Sql("UPDATE identity.users SET created_at=@p0 WHERE id=@p1",asOf.AddDays(-100),user);
        await Sql("INSERT INTO identity.auth_sessions(id,user_id,created_at,last_seen_at,expires_at,device_name) VALUES(@p0,@p1,@p2,@p2,@p3,'DST fixture')",session,user,asOf.AddDays(-40),asOf.AddDays(-7));
        await Run(Runtime,"SET TIME ZONE 'America/New_York'; SELECT identity.purge_technical_data(@p0,25)",asOf);
        Assert.Equal(DBNull.Value,await Sql("SELECT device_name FROM identity.auth_sessions WHERE id=@p0",session));
    }
}
