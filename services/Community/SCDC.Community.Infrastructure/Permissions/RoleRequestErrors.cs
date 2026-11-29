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

internal static class RoleRequestErrors
{
    internal static async Task<T> RunAsync<T>(Func<Task<T>> action, ILogger logger)
    {
        try{return await action();}

        catch(FingerprintKeyUnavailableException){throw new PermissionFailure(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE","The operation key is unavailable."));}
        catch(InvalidCursorException){throw new PermissionFailure(Error.Validation("CURSOR_INVALID","Cursor is invalid or expired."));}
        catch(CursorKeyUnavailableException){throw new PermissionFailure(Error.ServiceUnavailable("CURSOR_KEY_UNAVAILABLE","Cursor keys are unavailable."));}
        catch(PostgresException ex)when(ex is {SqlState:"23505",ConstraintName:"ux_role_name_key"})
        {throw new PermissionFailure(Error.Conflict("NAME_CONFLICT","A role with this name already exists."));}
        catch(Exception ex)when(Temporary(ex))
        {logger.LogWarning("Community role operation was interrupted ({FailureType}).",ex.GetType().Name);throw new PermissionFailure(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE","Community is temporarily unavailable. Reload current state before retrying."));}
    }
    private static bool Temporary(Exception error)
    {
        for(Exception? cause=error;cause is not null;cause=cause.InnerException)
            if(cause is NpgsqlException{IsTransient:true}||cause is PostgresException{SqlState:"55P03" or "40P01" or "40001" or "57014" or "25P04"})return true;
        return false;
    }
}
