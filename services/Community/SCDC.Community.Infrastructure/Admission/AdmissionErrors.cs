using Microsoft.Extensions.Logging;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Modules.Community.Application.Admission;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Infrastructure.Paging;

namespace SCDC.Modules.Community.Infrastructure.Admission;

internal static class AdmissionErrors
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> action, ILogger logger)
    {
        try { return await action(); }
        catch (PermissionFailure failure) { throw new AdmissionFailure(failure.Error); }
        catch (InvalidCursorException) { throw new AdmissionFailure(Error.Validation("CURSOR_INVALID", "Cursor is invalid or expired.")); }
        catch (CursorKeyUnavailableException) { throw new AdmissionFailure(Error.ServiceUnavailable("CURSOR_KEY_UNAVAILABLE", "Cursor keys are unavailable.")); }
        catch (NpgsqlException error) when (error.IsTransient || error is PostgresException { SqlState: "55P03" or "40P01" or "40001" or "57014" or "25P04" })
        {
            logger.LogWarning("Community admission was interrupted ({FailureType}).", error.GetType().Name);
            throw new AdmissionFailure(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE",
                "Community is temporarily unavailable. Check the current result before trying again."));
        }
    }
}
