using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal sealed class MessageHistory(IHistoryData data, IMessagingAuthority access, IMessagingProfiles profiles, IMessagingCursorProtection cursors, TimeProvider clock) : IMessageHistory
{
    private const string CursorPurpose = "Messaging.History.v1";
    private sealed record Cursor(int Version, Guid ActorId, Guid ConversationId, int Limit, string Scope,
        string Mode, long Position, long Frontier, DateTimeOffset ExpiresAt);

    public async Task<Result<MessagePage>> ReadAsync(HistoryRequest request, CancellationToken cancellationToken)
    {
        if (request.Limit is < 1 or > 100 || request.Before is not null && request.After is not null
            || request.Through is not null && (request.After is null || request.After == "0"))
            return Fail(Error.Validation("Common.ValidationFailed", "Use limit 1–100 and one history direction; through requires a protected after cursor."));
        for (var attempt = 0; ; attempt++)
        {
            try { return await ReadOnceAsync(request, cancellationToken); }
            catch (MessagingTransactionTimeoutException) when (attempt == 0 && !cancellationToken.IsCancellationRequested)
            {
                // A cold read timed out. Reacquire access once before returning 503.
            }
            catch (MessagingAccessFailure e) { return Result.Failure<MessagePage>(e.Error); }
            catch (MessagingUnavailableException) { return Unavailable(); }
        }
    }

    private async Task<Result<MessagePage>> ReadOnceAsync(HistoryRequest request, CancellationToken cancellationToken)
    {
        var permit = await access.AcquireAsync(new(request.ActorId, request.SessionId, request.SecurityStamp, request.AccessExpiresAt), IdentityPurpose.DmRead,
            request.ConversationId, cancellationToken);
        await using var owner = await data.BeginAsync(permit, cancellationToken);
        ChatSpace? space;
        if (request.Kind == ConversationKind.Group)
        {
            space = await data.LockGroupAsync(request.ActorId, request.ConversationId, false, cancellationToken);
            if (space is null) return NotFound();
        }
        else
        {
            var pair = await data.ReadPairAsync(request.ConversationId, cancellationToken);
            if (pair is null || pair.UserLowId != request.ActorId && pair.UserHighId != request.ActorId) return NotFound();
            // Writers hold FOR UPDATE until commit. This lock waits for a held writer before reading H,
            // and prevents a lower sequence from committing after the reader has sealed its frontier.
            await data.LockSpaceAsync(request.ConversationId, false, cancellationToken);
            space = await data.ReadActiveSpaceAsync(request.ConversationId, cancellationToken);
            var members = await data.ReadMembersAsync(request.ConversationId, cancellationToken);
            if (space is null || members.Count != 2 || !members.Contains(pair.UserLowId) || !members.Contains(pair.UserHighId)) return NotFound();
        }
        var scope = request.Kind == ConversationKind.Group ? "group-messages" : "direct-messages";
        var now = clock.GetUtcNow();
        var raw = request.Before ?? request.After;
        Cursor? cursor = null;
        if (raw is not null && !(request.After == "0" && request.Before is null))
        {
            if (raw.Length is < 1 or > 4096) return BadCursor();
            try { cursor = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(CursorPurpose, raw)); }
            catch (Exception exception) when (exception is CryptographicException or JsonException or ArgumentException) { return BadCursor(); }
            if (cursor is null || cursor.Version != 1 || cursor.ActorId != request.ActorId || cursor.ConversationId != request.ConversationId
                || cursor.Limit != request.Limit || cursor.Scope != scope || cursor.ExpiresAt <= now
                || cursor.Frontier < 0 || cursor.Position < 0 || cursor.Position > cursor.Frontier
                || (request.Before is not null ? cursor.Mode != "before" : cursor.Mode is not ("after" or "resume"))) return BadCursor();
            if (request.Through is not null && (!long.TryParse(request.Through, NumberStyles.None, CultureInfo.InvariantCulture, out var through)
                || through != cursor.Frontier)) return BadCursor();
        }
        var forward = request.After is not null;
        var frontier = cursor is { Mode: "before" or "after" } ? cursor.Frontier : space.LastMessageSequence ?? 0;
        var position = cursor?.Position ?? 0;
        var expires = cursor?.ExpiresAt ?? now.AddHours(24);
        var rows = await data.ReadHistoryRowsAsync(request.ConversationId, frontier, position, forward,
            cursor is not null, request.Limit, cancellationToken);
        var page = rows.Take(request.Limit).OrderBy(m => m.ConversationSequence).ToArray();
        if (page.Any(m => m.AuthorId is null || m.ClientId is null)) return Unavailable();
        var replies = await data.ReadRepliesAsync(request.ConversationId, page.Where(m => m.DeletedAt is null && m.ReplyToMessageId.HasValue)
            .Select(m => m.ReplyToMessageId!.Value).Distinct().ToArray(), cancellationToken);
        var likes = request.Kind == ConversationKind.Group
            ? await data.ReadLikesAsync(page.Where(m => m.DeletedAt is null).Select(m => m.Id).ToArray(), request.ActorId, cancellationToken) : null;
        await owner.CommitAsync(cancellationToken);
        await owner.DisposeAsync();
        var people = await profiles.ReadAsync(page.Select(m => m.AuthorId!.Value).Distinct().ToArray(), cancellationToken);
        if (page.Any(m => !people.ContainsKey(m.AuthorId!.Value))) return Unavailable();
        var items = page.Select(m => new MessageResponse(m.Id, m.SpaceId, people[m.AuthorId!.Value], m.ClientId!.Value,
            m.ConversationSequence.ToString(CultureInfo.InvariantCulture), m.Version.ToString(CultureInfo.InvariantCulture),
            m.DeletedAt is null ? m.Content : null, m.CreatedAt, m.EditedAt, m.DeletedAt,
            m.DeletedAt is null ? likes?.GetValueOrDefault(m.Id, new MessageLikes(0, false)) : null,
            m.DeletedAt is null && m.ReplyToMessageId is Guid replyId ? replies.GetValueOrDefault(replyId) : null,
            m.DeletedAt is null ? m.Moderation : null)).ToArray();
        string Protect(string mode, long pos, DateTimeOffset cursorExpires) => cursors.Protect(CursorPurpose, JsonSerializer.Serialize(new Cursor(1, request.ActorId,
            request.ConversationId, request.Limit, scope, mode, pos, frontier, cursorExpires)));
        var more = rows.Count > request.Limit;
        var next = more ? Protect(forward ? "after" : "before", forward ? page[^1].ConversationSequence : page[0].ConversationSequence, expires) : null;
        var resume = request.Before is null && (!forward || !more) ? Protect("resume", frontier, now.AddHours(24)) : null;
        return Result.Success(new MessagePage(items, next, more, frontier.ToString(CultureInfo.InvariantCulture), resume));
    }

    private static Result<MessagePage> Fail(Error error) => Result.Failure<MessagePage>(error);
    private static Result<MessagePage> BadCursor() => Fail(Error.Validation("CURSOR_INVALID", "The history cursor is invalid or expired; reload history."));
    private static Result<MessagePage> NotFound() => Fail(Error.NotFound("RESOURCE_NOT_FOUND", "The requested conversation is not available."));
    private static Result<MessagePage> Unavailable() => Fail(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request. Please try again."));
}
