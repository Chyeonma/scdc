using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Application;

internal sealed class ConversationInbox(IInboxData data, IMessagingAuthority access, IMessagingProfiles profiles, IMessagingCursorProtection cursors, TimeProvider clock) : IConversationInbox
{
    private const string CursorPurpose = "Messaging.Conversations.v1";
    private sealed record Position(DateTimeOffset? Activity, Guid Id);
    private sealed record Cursor(int Version, Guid ActorId, int Limit, string Scope, Position Position, DateTimeOffset ExpiresAt);

    public async Task<Result<DirectConversationPage>> ListAsync(InboxRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await ReadOnceAsync(request, cancellationToken); }
            catch (MessagingTransactionTimeoutException) when (attempt == 0 && !cancellationToken.IsCancellationRequested)
            {
                // PostgreSQL aborted the cold read. Reacquire the permit for a single retry.
            }
            catch (MessagingAccessFailure e) { return Result.Failure<DirectConversationPage>(e.Error); }
            catch (MessagingUnavailableException) { return Unavailable(); }
        }
    }

    private async Task<Result<DirectConversationPage>> ReadOnceAsync(InboxRequest request, CancellationToken cancellationToken)
    {
        if (request.Limit is < 1 or > 50)
            return Result.Failure<DirectConversationPage>(Error.Validation("Common.ValidationFailed", "Use a page size from 1 to 50."));
        var permit = await access.AcquireAsync(new(request.ActorId, request.SessionId, request.SecurityStamp, request.AccessExpiresAt), IdentityPurpose.DmRead,
            request.ActorId, cancellationToken);
        await using var owner = await data.BeginAsync(permit, cancellationToken);
        var now = clock.GetUtcNow();
        Cursor? cursor = null;
        if (request.Cursor is not null)
        {
            if (request.Cursor.Length is < 1 or > 4096) return BadCursor();
            try { cursor = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(CursorPurpose, request.Cursor)); }
            catch (Exception exception) when (exception is CryptographicException or JsonException or ArgumentException) { return BadCursor(); }
            if (cursor is null || cursor.Version != 1 || cursor.ActorId != request.ActorId
                || cursor.Limit != request.Limit || cursor.Scope != "direct-inbox" || cursor.ExpiresAt <= now
                || cursor.Position is null || cursor.Position.Id == Guid.Empty) return BadCursor();
        }
        var rows = await data.ReadInboxRowsAsync(request.ActorId, request.Limit,
            cursor is null ? null : new InboxPosition(cursor.Position.Activity, cursor.Position.Id), cancellationToken);
        var page = rows.Take(request.Limit).ToArray();
        // Deferred membership changes and space deletion serialize on these same space locks.
        if (page.Length > 0)
        {
            var ids = page.Select(x => x.Space.Id).ToArray();
            var stillVisible = await data.ReadVisibleInboxIdsAsync(ids, request.ActorId, cancellationToken);
            page = page.Where(x => stillVisible.Contains(x.Space.Id)).ToArray();
        }
        await owner.CommitAsync(cancellationToken);
        await owner.DisposeAsync();
        var people = await profiles.ReadAsync(page.SelectMany(x => new[] { x.Pair.UserLowId, x.Pair.UserHighId }).Distinct().ToArray(), cancellationToken);
        var items = new List<DirectConversationResponse>();
        foreach (var row in page)
        {
            if (!people.TryGetValue(row.Pair.UserLowId, out var low) || !people.TryGetValue(row.Pair.UserHighId, out var high))
                return Unavailable();
            items.Add(new(row.Space.Id, new[] { low, high }, row.Space.CreatedAt,
                (row.Space.LastMessageSequence ?? 0).ToString(CultureInfo.InvariantCulture), row.Space.LastActivityAt));
        }
        string? next = null;
        if (rows.Count > request.Limit)
        {
            var last = rows[request.Limit - 1].Space;
            next = cursors.Protect(CursorPurpose, JsonSerializer.Serialize(new Cursor(1, request.ActorId, request.Limit,
                "direct-inbox", new(last.LastActivityAt, last.Id), cursor?.ExpiresAt ?? now.AddHours(24))));
        }
        return Result.Success(new DirectConversationPage(items, next));
    }

    private static Result<DirectConversationPage> BadCursor() => Result.Failure<DirectConversationPage>(
        Error.Validation("CURSOR_INVALID", "The inbox cursor is invalid or expired; restart the list."));
    private static Result<DirectConversationPage> Unavailable() => Result.Failure<DirectConversationPage>(
        Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request. Please try again."));
}
