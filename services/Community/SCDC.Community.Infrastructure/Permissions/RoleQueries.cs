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

internal sealed class RoleQueries(RelationalWorkScopeFactory scopes, CommunityManagementGuard guard, RoleReader reader, ConfigurationCursorCodec cursors, IUserDirectory users, ILogger<RoleQueries> logger) : IRoleQueries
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
    private Guid? Position(string collection,AccountActor actor,Guid server,int limit,string? cursor)
    {
        if(limit is <1 or >50)throw PermissionFailure.Invalid("limit","Limit must be between 1 and 50.");
        return cursor is null?null:cursors.Decode(collection,cursor,actor.UserId,server,limit);
    }
    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Result.Success(await RoleRequestErrors.RunAsync(action, logger)); }
        catch (PermissionFailure failure) { return Result.Failure<T>(failure.Error); }
    }
}
