using static SCDC.Modules.Community.Infrastructure.Channels.ChannelPersistence;
using static SCDC.Modules.Community.Features.Channels.Application.ChannelRules;
using System.Globalization;
using SCDC.Modules.Community.Infrastructure.Access;
using Microsoft.Extensions.Logging;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Infrastructure;
using SCDC.Modules.Community.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Paging;

namespace SCDC.Modules.Community.Infrastructure.Channels;

using SCDC.Modules.Community.Features.Channels.Application;

internal static class ChannelRequestErrors
{
    internal static async Task<T> RunAsync<T>(Func<Task<T>> action, ILogger logger)
    {
        try { return await action(); }

        catch (FingerprintKeyUnavailableException) { throw new PermissionFailure(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation key is unavailable.")); }
        catch (InvalidCursorException) { throw new PermissionFailure(Error.Validation("CURSOR_INVALID", "Cursor is invalid or expired.")); }
        catch (CursorKeyUnavailableException) { throw new PermissionFailure(Error.ServiceUnavailable("CURSOR_KEY_UNAVAILABLE", "Cursor keys are unavailable.")); }
        catch (PostgresException ex) when (ex is { SqlState: "23505", ConstraintName: "ux_channel_active_name_key" })
        { throw new PermissionFailure(Error.Conflict("NAME_CONFLICT", "A channel with this name already exists.")); }
        catch (NpgsqlException ex) when (ex.IsTransient || ex is PostgresException { SqlState: "55P03" or "40P01" or "40001" or "57014" or "25P04" })
        {
            logger.LogWarning("Community channel operation was interrupted ({FailureType}).", ex.GetType().Name);
            throw new PermissionFailure(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE", "Community is temporarily unavailable. Reload current state before retrying."));
        }
    }
}
