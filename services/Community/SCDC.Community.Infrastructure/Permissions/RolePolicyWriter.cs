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

using SCDC.Modules.Community.Features.Permissions.Application;

namespace SCDC.Modules.Community.Infrastructure.Permissions;

internal sealed class RolePolicyWriter(CommunityManagementGuard guard, RoleReader reader, RolePersistence writes)
{
    internal async Task<object?> UpdatePolicyAsync(RelationalWorkScope scope,AccountActor actor,Guid server,Guid role,UpdateRoleCommand command,IdentityPermit permit,Guid? acceptedOperation,CancellationToken ct)
    {
        var expected=Version(command.ExpectedVersion);
        if(!command.HasName&&!command.HasPermissions)throw PermissionFailure.Invalid("name","Specify a name or permissions to update.");
        var name=command.HasName?Name(command.Name):null;
        var permissions=command.HasPermissions?NormalizePermissions(command.Permissions):null;
        var lease=await guard.AcquireAsync(scope,actor,server,true,true,ct,permit,acceptedOperation:acceptedOperation);
        var current=await CustomRole(scope,server,role,expected,ct);
        name??=current.Name;permissions??=current.Permissions;
        if(name==current.Name&&permissions.ToHashSet(StringComparer.Ordinal).SetEquals(current.Permissions))
        {return current;}
        Capacity(lease,expected);
        await Write(scope,"UPDATE community.roles SET name=@name,name_key=@key WHERE id=@role AND server_id=@server",ct,
            ("name",name),("key",UnicodeTextPolicy.NormalizeNameKey(name)),("role",role),("server",server));
        await SetPermissions(scope,role,permissions,ct);
        await writes.ChangedAsync(scope,server,lease,"role_updated",role,null,null,ct);
        var result=await reader.GetAsync(scope,server,role,ct)??throw new InvalidOperationException("Updated role missing.");

        return result;
    }
    internal async Task<object?> DeletePolicyAsync(RelationalWorkScope scope,AccountActor actor,Guid server,Guid role,string? expectedVersion,IdentityPermit permit,Guid? acceptedOperation,CancellationToken ct)
    {
            var expected=Version(expectedVersion);
            var lease=await guard.AcquireAsync(scope,actor,server,true,true,ct,permit,acceptedOperation:acceptedOperation);
            await CustomRole(scope,server,role,expected,ct);
            Capacity(lease,expected);
            if(await Scalar(scope,"SELECT EXISTS(SELECT 1 FROM community.server_members m JOIN community.member_roles mr ON mr.server_id=m.server_id AND mr.user_id=m.user_id AND mr.membership_id=m.membership_id WHERE mr.role_id=@role AND m.version=2147483647)",ct,("role",role)) is true)
                throw PermissionFailure.Conflict("VERSION_LIMIT_REACHED","A membership version limit has been reached.");
            if(await Scalar(scope,"SELECT EXISTS(SELECT 1 FROM community.invites WHERE server_id=@server AND default_role_id=@role)",ct,("server",server),("role",role)) is true)
                throw PermissionFailure.Conflict("ROLE_IN_USE","A legacy invitation still references this role.");
            if(!await ChannelAccessMaintenance.BumpAsync(scope,server,role,true,ct))
                throw PermissionFailure.Conflict("VERSION_LIMIT_REACHED","A channel access version limit has been reached.");
            await Write(scope,"UPDATE community.server_members m SET version=version+1 WHERE m.server_id=@server AND EXISTS(SELECT 1 FROM community.member_roles mr WHERE mr.server_id=m.server_id AND mr.user_id=m.user_id AND mr.membership_id=m.membership_id AND mr.role_id=@role)",ct,("server",server),("role",role));
            await Write(scope,"DELETE FROM community.roles WHERE id=@role AND server_id=@server",ct,("role",role),("server",server));
            await writes.ChangedAsync(scope,server,lease,"role_deleted",role,null,null,ct);

            return true;
    }
    internal async Task<object?> ReplacePolicyAsync(RelationalWorkScope scope,AccountActor actor,Guid server,Guid user,ReplaceMemberRolesCommand command,IdentityPermit permit,Guid? acceptedOperation,CancellationToken ct)
    {
        var expected=Version(command.ExpectedVersion);var roles=command.RoleIds;
        if(command.MembershipId==Guid.Empty)throw PermissionFailure.Invalid("membershipId","An active membership ID is required.");
        if(roles is null || roles.Count>20 || roles.Any(id=>id==Guid.Empty) || roles.Distinct().Count()!=roles.Count)
            throw PermissionFailure.Invalid("roleIds","Specify at most 20 distinct custom role IDs.");
        var lease=await guard.AcquireAsync(scope,actor,server,true,true,ct,permit,acceptedOperation:acceptedOperation);
        var current=await reader.MemberRolesAsync(scope,server,user,ct)??throw PermissionFailure.Missing();
        if(current.MembershipId!=command.MembershipId)throw PermissionFailure.Conflict("MEMBERSHIP_CHANGED","The member has a different membership epoch.");
        if(current.Version!=expected.ToString(CultureInfo.InvariantCulture))throw PermissionFailure.Conflict("VERSION_CONFLICT","The membership has changed. Reload before saving.");
        await using(var query=scope.CreateCommand("SELECT id,is_system FROM community.roles WHERE server_id=@server AND id=ANY(@roles)"))
        {
            query.Parameters.AddWithValue("server",server);query.Parameters.AddWithValue("roles",roles.ToArray());
            await using var rows=await query.ExecuteReaderAsync(ct);var count=0;
            while(await rows.ReadAsync(ct))
            {count++;if(rows.GetBoolean(1))throw PermissionFailure.Conflict("SYSTEM_ROLE_IMMUTABLE","@everyone cannot be assigned manually.");}
            if(count!=roles.Count)throw PermissionFailure.Invalid("roleIds","Every role must belong to this community.");
        }
        if(roles.ToHashSet().SetEquals(current.RoleIds))
        {return current;}
        Capacity(lease,expected);
        await Write(scope,"DELETE FROM community.member_roles WHERE server_id=@server AND user_id=@user; INSERT INTO community.member_roles(server_id,user_id,role_id,membership_id,assigned_by_user_id) SELECT @server,@user,id,@epoch,@actor FROM unnest(@roles::uuid[]) ids(id); UPDATE community.server_members SET version=version+1 WHERE server_id=@server AND user_id=@user AND membership_id=@epoch",ct,
            ("server",server),("user",user),("epoch",current.MembershipId),("actor",actor.UserId),("roles",roles.ToArray()));
        await writes.ChangedAsync(scope,server,lease,"member_roles_changed",null,user,current.MembershipId,ct);
        var result=await reader.MemberRolesAsync(scope,server,user,ct)??throw new InvalidOperationException("Updated membership missing.");

        return result;
    }
    private async Task<RoleView> CustomRole(RelationalWorkScope scope,Guid server,Guid role,int expected,CancellationToken ct)
    {
        var current=await reader.GetAsync(scope,server,role,ct)??throw PermissionFailure.Missing();
        if(current.IsSystem)throw PermissionFailure.Conflict("SYSTEM_ROLE_IMMUTABLE","@everyone cannot be changed.");
        if(current.Version!=expected.ToString(CultureInfo.InvariantCulture))throw PermissionFailure.Conflict("VERSION_CONFLICT","The role has changed. Reload before saving.");
        return current;
    }

}
