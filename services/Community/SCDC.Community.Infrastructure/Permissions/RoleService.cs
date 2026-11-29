using static SCDC.Modules.Community.Infrastructure.Permissions.RolePersistence;
using static SCDC.Modules.Community.Features.Permissions.Application.RoleRules;
using System.Globalization;
using System.Text.Json;
using SCDC.Modules.Community.Infrastructure.Access;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Idempotency;
using SCDC.Modules.Community.Infrastructure.Paging;

namespace SCDC.Modules.Community.Infrastructure.Permissions;

using SCDC.Modules.Community.Features.Permissions.Application;

internal sealed class RoleService(RelationalWorkScopeFactory scopes, CommunityManagementGuard guard, CommunityPolicyCoordinator coordinator, RoleReader reader,
    ConfigurationCursorCodec cursors, IUserDirectory users, IOptionsMonitor<CommunityOptions> options,
    RolePersistence writes, TimeProvider clock, ILogger<RoleService> logger) : IRoleService
{
    public Task<Result<RolePage>> ListAsync(AccountActor actor,Guid server,int limit,string? cursor,CancellationToken ct)=>ExecuteAsync(async()=>
    {
        var last=Position("Roles",actor,server,limit,cursor);
        var permit=await guard.PrepareAsync(actor,server,false,ct);
        await using var scope=await scopes.OpenAsync(ct);
        var lease=await guard.AcquireAsync(scope,actor,server,false,false,ct,permit);
        var items=await reader.ListAsync(scope,server,limit,last,ct);
        string? next=null;
        if(items.Count>limit){items.RemoveAt(items.Count-1);next=cursors.Encode("Roles",actor.UserId,server,limit,items[^1].Id);}
        await guard.EnsureAsync(scope,lease.Account,ct);await scope.CommitAsync(ct);
        return new RolePage(items,next);
    });
    public Task<Result<MemberPage>> MembersAsync(AccountActor actor,Guid server,int limit,string? cursor,CancellationToken ct)=>ExecuteAsync(async()=>
    {
        var last=Position("Members",actor,server,limit,cursor);
        var permit=await guard.PrepareAsync(actor,server,false,ct);
        await using var scope=await scopes.OpenAsync(ct);
        var lease=await guard.AcquireAsync(scope,actor,server,false,false,ct,permit);
        var items=await reader.MembersAsync(scope,server,limit,last,ct);
        string? next=null;
        if(items.Count>limit){items.RemoveAt(items.Count-1);next=cursors.Encode("Members",actor.UserId,server,limit,items[^1].UserId);}
        await guard.EnsureAsync(scope,lease.Account,ct);await scope.CommitAsync(ct);
        await scope.DisposeAsync();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(2));
        IReadOnlyDictionary<Guid,UserSummary> summaries;
        try { summaries=await users.FindByIdsAsync(items.Select(item=>item.UserId).ToArray(),deadline.Token).WaitAsync(deadline.Token); }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) { throw new AccessCheckException(); }
        return new MemberPage(items.Select(item=>new MemberView(item,summaries.GetValueOrDefault(item.UserId))).ToArray(),next);
    });
    public Task<Result<MemberRoles>> MemberRolesAsync(AccountActor actor,Guid server,Guid user,CancellationToken ct)=>ExecuteAsync(async()=>
    {
        var permit=await guard.PrepareAsync(actor,server,false,ct);
        await using var scope=await scopes.OpenAsync(ct);
        var lease=await guard.AcquireAsync(scope,actor,server,false,true,ct,permit);
        var result=await reader.MemberRolesAsync(scope,server,user,ct)??throw PermissionFailure.Missing();
        await guard.EnsureAsync(scope,lease.Account,ct);await scope.CommitAsync(ct);
        return result;
    });
    public Task<Result<CreateRoleResult>> CreateAsync(AccountActor actor,Guid server,CreateRoleCommand command,CancellationToken ct)=>ExecuteAsync(async()=>
    {
        if(command.ClientOperationId.Version!=4 || (command.ClientOperationId.ToByteArray(true)[8]&0xc0)!=0x80)
            throw PermissionFailure.Invalid("clientOperationId","A UUIDv4 with RFC variant is required.");
        var name=Name(command.Name);var permissions=NormalizePermissions(command.Permissions??[]);
        var permit=await guard.PrepareAsync(actor,server,true,ct);
        await using var scope=await scopes.OpenAsync(ct);
        var lease=await guard.AcquireAsync(scope,actor,server,true,true,ct,permit);
        await using(var lookup=scope.CreateCommand("SELECT resource_id,fingerprint,key_id,fingerprint_version FROM community.operations WHERE actor_user_id=@actor AND kind='create_role' AND scope_id=@server AND client_operation_id=@op"))
        {
            lookup.Parameters.AddWithValue("actor",actor.UserId);lookup.Parameters.AddWithValue("server",server);lookup.Parameters.AddWithValue("op",command.ClientOperationId);
            Guid? resource=null;byte[]? fingerprint=null;string? keyId=null;short fingerprintVersion=1;
            await using(var rows=await lookup.ExecuteReaderAsync(ct))
                if(await rows.ReadAsync(ct)){resource=rows.GetGuid(0);fingerprint=rows.GetFieldValue<byte[]>(1);keyId=rows.GetString(2);fingerprintVersion=rows.GetInt16(3);}
            if(resource is Guid existing)
            {
                var hash=OperationFingerprint.ComputeRole(options.CurrentValue.Operations.GetKey(keyId!),actor.UserId,server,command.ClientOperationId,name,permissions,fingerprintVersion);
                if(!CryptographicOperations.FixedTimeEquals(hash,fingerprint!))throw PermissionFailure.Conflict("OPERATION_CONFLICT","Operation key was used with different data.");
                var current=await reader.GetAsync(scope,server,existing,ct)??throw PermissionFailure.Conflict("OPERATION_RESOURCE_REMOVED","The role created by this operation was removed.");
                await guard.EnsureAsync(scope,lease.Account,ct);await scope.CommitAsync(ct);
                return new CreateRoleResult(current,false);
            }
        }
        if((long)(await Scalar(scope,"SELECT count(*) FROM community.roles WHERE server_id=@server AND NOT is_system",ct,("server",server)))!>=20)
            throw PermissionFailure.Conflict("ROLE_LIMIT_REACHED","A community may have at most 20 custom roles.");
        Capacity(lease);
        var id=Guid.CreateVersion7();var keys=options.CurrentValue.Operations;var activeKey=keys.ActiveKeyId;
        var fingerprintNew=OperationFingerprint.ComputeRole(keys.GetKey(activeKey),actor.UserId,server,command.ClientOperationId,name,permissions);
        await Write(scope,"INSERT INTO community.roles(id,server_id,name,name_key,created_at,updated_at) VALUES(@id,@server,@name,@key,@now,@now)",ct,
            ("id",id),("server",server),("name",name),("key",UnicodeTextPolicy.NormalizeNameKey(name)),("now",clock.GetUtcNow()));
        await SetPermissions(scope,id,permissions,ct);
        await Write(scope,"INSERT INTO community.operations(actor_user_id,kind,scope_id,client_operation_id,fingerprint_version,key_id,fingerprint,resource_id) VALUES(@actor,'create_role',@server,@op,1,@key,@hash,@id)",ct,
            ("actor",actor.UserId),("server",server),("op",command.ClientOperationId),("key",activeKey),("hash",fingerprintNew),("id",id));
        await writes.ChangedAsync(scope,server,lease,"role_created",id,null,null,ct);
        var role=await reader.GetAsync(scope,server,id,ct)??throw new InvalidOperationException("Created role missing.");
        await guard.EnsureAsync(scope,lease.Account,ct);await scope.CommitAsync(ct);
        return new CreateRoleResult(role,true);
    });
    public Task<Result<RoleView>> UpdateAsync(AccountActor actor,Guid server,Guid role,UpdateRoleCommand command,CancellationToken ct)=>ExecuteAsync(async()=>
    {
        Version(command.ExpectedVersion);
        var normalized=command with {Name=command.HasName?Name(command.Name):null,Permissions=command.HasPermissions?NormalizePermissions(command.Permissions):null};
        return await coordinator.ExecuteAsync<RoleView>(actor,server,CommunityPolicyCommand.Create("role_update",role,normalized),ct);
    });
    public async Task<Result> DeleteAsync(AccountActor actor,Guid server,Guid role,string? expectedVersion,CancellationToken ct)
    {
        var response=await ExecuteAsync(async()=>
        {
            Version(expectedVersion);
            return await coordinator.ExecuteAsync<bool>(actor,server,CommunityPolicyCommand.Create("role_delete",role,expectedVersion),ct);
        });
        return response.IsSuccess?Result.Success():Result.Failure(response.Error);
    }
    public Task<Result<MemberRoles>> ReplaceAsync(AccountActor actor,Guid server,Guid user,ReplaceMemberRolesCommand command,CancellationToken ct)=>ExecuteAsync(async()=>
    {
        Version(command.ExpectedVersion);
        return await coordinator.ExecuteAsync<MemberRoles>(actor,server,CommunityPolicyCommand.Create("member_roles",user,command with {RoleIds=command.RoleIds?.OrderBy(id=>id.ToString("D"),StringComparer.Ordinal).ToArray()}),ct);
    });
    private Guid? Position(string collection,AccountActor actor,Guid server,int limit,string? cursor)
    {
        if(limit is <1 or >50)throw PermissionFailure.Invalid("limit","Limit must be between 1 and 50.");
        return cursor is null?null:cursors.Decode(collection,cursor,actor.UserId,server,limit);
    }
    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try{return Result.Success(await action());}
        catch(PermissionFailure ex){return Result.Failure<T>(ex.Error);}
        catch(FingerprintKeyUnavailableException){return Result.Failure<T>(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE","The operation key is unavailable."));}
        catch(InvalidCursorException){return Result.Failure<T>(Error.Validation("CURSOR_INVALID","Cursor is invalid or expired."));}
        catch(CursorKeyUnavailableException){return Result.Failure<T>(Error.ServiceUnavailable("CURSOR_KEY_UNAVAILABLE","Cursor keys are unavailable."));}
        catch(PostgresException ex)when(ex is {SqlState:"23505",ConstraintName:"ux_role_name_key"})
        {return Result.Failure<T>(Error.Conflict("NAME_CONFLICT","A role with this name already exists."));}
        catch(Exception ex)when(Temporary(ex))
        {logger.LogWarning("Community role operation was interrupted ({FailureType}).",ex.GetType().Name);return Result.Failure<T>(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE","Community is temporarily unavailable. Reload current state before retrying."));}
    }
    private static bool Temporary(Exception error)
    {
        for(Exception? cause=error;cause is not null;cause=cause.InnerException)
            if(cause is NpgsqlException{IsTransient:true}||cause is PostgresException{SqlState:"55P03" or "40P01" or "40001" or "57014" or "25P04"})return true;
        return false;
    }
}
