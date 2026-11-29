using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Modules.Community.Infrastructure.Outbox;
using SCDC.Modules.Community.Infrastructure.Persistence;
using SCDC.Contracts.Identity;
using SCDC.Modules.Community.Infrastructure.Access;
using SCDC.Modules.Community.Features.Servers.Domain;
using SCDC.Modules.Community.Features.Memberships.Domain;
using SCDC.Modules.Community.Features.Permissions.Domain;
using SCDC.Modules.Community.Infrastructure;
using SCDC.Modules.Community.Infrastructure.Idempotency;
using SCDC.Modules.Community.Infrastructure.Paging;

namespace SCDC.Modules.Community.Infrastructure.Servers;

using SCDC.Modules.Community.Features.Servers.Application;

internal sealed class ServerQueries(RelationalWorkScopeFactory scopes, CommunityIdentityAccess access,
    ServerReader reader, ServerCursorCodec cursors, SearchCursorCodec searchCursors, ILogger<ServerQueries> logger) : IServerQueries
{
    private sealed class RequestFailure(Error error) : Exception
    {
        public Error Error { get; } = error;
    }
    private static RequestFailure NotFound() => new(Error.NotFound("RESOURCE_NOT_FOUND", "Resource was not found."));

    public Task<Result<MyServerPage>> ListAsync(AccountActor actor, int limit, string? cursor, CancellationToken ct) => ExecuteAsync(async () =>
    {
        if (limit is < 1 or > 50)
            throw new RequestFailure(new ValidationError("VALIDATION_FAILED", "Invalid page size.", new Dictionary<string, string[]> { { "limit", ["Limit must be between 1 and 50."] } }));
        Guid? last = cursor is null ? null : cursors.Decode(cursor, actor.UserId, limit);
        var permit = await access.AcquireAsync(actor, IdentityPurpose.AccountRead, actor.UserId, Guid.NewGuid(), ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await access.AdmitAsync(scope, permit, ct);
        var items = await reader.ListAsync(scope, actor.UserId, limit, last, ct);
        string? next = null;
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            next = cursors.Encode(actor.UserId, limit, items[^1].Id);
        }
        await access.EnsureAsync(scope, lease, ct);
        await scope.CommitAsync(ct);
        return new MyServerPage(items, next);
    });
    public Task<Result<ServerSummary>> GetAsync(AccountActor actor, Guid id, CancellationToken ct) => ReadAsync(actor,
        scope => reader.GetAsync(scope, actor.UserId, id, ct), ct);
    public Task<Result<MembershipView>> GetMembershipAsync(AccountActor actor, Guid id, CancellationToken ct) => ReadAsync(actor,
        scope => reader.MembershipAsync(scope, actor.UserId, id, ct), ct);
    public Task<Result<ServerPage>> SearchAsync(AccountActor actor, string? query, int limit, string? cursor, CancellationToken ct) => ExecuteAsync(async () =>
    {
        var errors = new Dictionary<string, string[]>();
        var text = query is null ? "" : UnicodeTextPolicy.TrimWhitespace(query);
        if (!UnicodeTextPolicy.IsValidName(text, 2, 100)) errors["q"] = ["Query must contain 2–100 UTF-16 units of single-line text."];
        if (limit is < 1 or > 50) errors["limit"] = ["Limit must be between 1 and 50."];
        if (errors.Count > 0) throw new RequestFailure(new ValidationError("VALIDATION_FAILED", "Invalid search query.", errors));
        var key = UnicodeTextPolicy.NormalizeNameKey(text);
        var position = cursor is null ? null : searchCursors.Decode(cursor, actor.UserId, key, limit);
        var permit = await access.AcquireAsync(actor, IdentityPurpose.AccountRead, actor.UserId, Guid.NewGuid(), ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await access.AdmitAsync(scope, permit, ct);
        var matches = await reader.SearchAsync(scope, key, limit, position, ct);
        string? next = null;
        if (matches.Count > limit)
        {
            matches.RemoveAt(matches.Count - 1);
            next = searchCursors.Encode(actor.UserId, key, limit, matches[^1].Position);
        }
        await access.EnsureAsync(scope, lease, ct);
        await scope.CommitAsync(ct);
        return new ServerPage(matches.Select(row => row.Server).ToArray(), next);
    });
    private Task<Result<T>> ReadAsync<T>(AccountActor actor, Func<RelationalWorkScope, Task<T?>> read, CancellationToken ct) where T : class => ExecuteAsync(async () =>
    {
        var permit = await access.AcquireAsync(actor, IdentityPurpose.AccountRead, actor.UserId, Guid.NewGuid(), ct);
        await using var scope = await scopes.OpenAsync(ct);
        var lease = await access.AdmitAsync(scope, permit, ct);
        var value = await read(scope) ?? throw NotFound();
        await access.EnsureAsync(scope, lease, ct);
        await scope.CommitAsync(ct);
        return value;
    });
    private async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Result.Success(await action());
        }
        catch (RequestFailure ex) { return Result.Failure<T>(ex.Error); }
        catch (FingerprintKeyUnavailableException) { return Result.Failure<T>(Error.ServiceUnavailable("FINGERPRINT_KEY_UNAVAILABLE", "The operation key is unavailable.")); }
        catch (InvalidCursorException) { return Result.Failure<T>(Error.Validation("CURSOR_INVALID", "Cursor is invalid or expired.")); }
        catch (CursorKeyUnavailableException) { return Result.Failure<T>(Error.ServiceUnavailable("CURSOR_KEY_UNAVAILABLE", "Cursor keys are unavailable.")); }
        catch (Exception ex) when (IsTemporaryDatabaseFailure(ex))
        {
            logger.LogWarning("Community database operation was interrupted ({FailureType}).", ex.GetType().Name);
            return Result.Failure<T>(Error.ServiceUnavailable("COMMUNITY_TEMPORARILY_UNAVAILABLE", "Community is temporarily unavailable. Reconcile using the same operation key."));
        }
    }
    private static bool IsTemporaryDatabaseFailure(Exception ex)
    {
        // The provider's non-retrying strategy can wrap a transient failure in InvalidOperationException.
        for (Exception? cause = ex; cause is not null; cause = cause.InnerException)
            if (cause is NpgsqlException { IsTransient: true } || cause is PostgresException { SqlState: "55P03" or "40P01" or "40001" or "57014" or "25P04" })
                return true;
        return false;
    }
}
