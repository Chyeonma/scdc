using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Application;

internal sealed class ChannelMessageHistory(
    IChannelHistoryData data,
    IMessagingChannelAuthority access,
    IMessagingProfiles profiles,
    IMessagingCursorProtection cursors,
    TimeProvider clock) : IChannelMessageHistory
{
    private const string CursorPurpose = "Messaging.History.v1";
    private const string ScopeName = "channel-messages";

    private sealed record Cursor(
        int Version,
        Guid ActorId,
        Guid ServerId,
        Guid ChannelId,
        Guid MembershipId,
        int Limit,
        string Scope,
        string Mode,
        long Position,
        long Frontier,
        DateTimeOffset ExpiresAt);

    public async Task<Result<ChannelMessagePage>> ReadAsync(ChannelHistoryRequest request, CancellationToken cancellationToken)
    {
        if (request.ServerId == Guid.Empty
            || request.ChannelId == Guid.Empty
            || request.Limit is < 1 or > 100
            || request.Before is not null && request.After is not null
            || request.Through is not null && (request.After is null || request.After == "0"))
            return Fail(Error.Validation("Common.ValidationFailed",
                "Use limit 1–100 and one history direction; through requires a protected after cursor."));

        var raw = request.Before ?? request.After;
        var hasRawCursor = raw is not null && !(request.After == "0" && request.Before is null);
        Cursor? unpacked = null;
        var cursorFormatValid = true;
        if (hasRawCursor)
        {
            if (raw!.Length is < 1 or > 4096)
            {
                cursorFormatValid = false;
            }
            else
            {
                try { unpacked = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(CursorPurpose, raw)); }
                catch (Exception error) when (error is CryptographicException or JsonException or ArgumentException)
                {
                    cursorFormatValid = false;
                }
            }
        }

        // Only forward expectedMembershipId when the protected cursor belongs to this exact actor, server and channel,
        // so an unauthorized caller with a stolen cursor receives 404 rather than a membership hint or 409.
        Guid? expectedMembershipId = cursorFormatValid
            && unpacked is { Version: 1, Scope: ScopeName }
            && unpacked.ActorId == request.ActorId
            && unpacked.ServerId == request.ServerId
            && unpacked.ChannelId == request.ChannelId
            && unpacked.MembershipId != Guid.Empty
            ? unpacked.MembershipId
            : null;

        try
        {
            var (identityPermit, communityPermit) = await access.AcquireAsync(
                new(request.ActorId, request.SessionId, request.SecurityStamp, request.AccessExpiresAt),
                IdentityPurpose.ChannelRead,
                request.ServerId,
                request.ChannelId,
                cancellationToken,
                expectedMembershipId);

            var currentMembershipId = communityPermit.Scopes.Single(s => s.Kind == 3).MembershipId;

            await using var owner = await data.BeginChannelAsync(identityPermit, communityPermit, cancellationToken);
            var space = await data.LockChannelSpaceAsync(request.ServerId, request.ChannelId, false, cancellationToken);
            if (space is null) return NotFound();

            var now = clock.GetUtcNow();
            Cursor? cursor = null;
            if (hasRawCursor)
            {
                if (!cursorFormatValid
                    || unpacked is null
                    || unpacked.Version != 1
                    || unpacked.ActorId != request.ActorId
                    || unpacked.ServerId != request.ServerId
                    || unpacked.ChannelId != request.ChannelId
                    || unpacked.MembershipId == Guid.Empty
                    || unpacked.Limit != request.Limit
                    || unpacked.Scope != ScopeName
                    || unpacked.ExpiresAt <= now
                    || unpacked.Frontier < 0
                    || unpacked.Position < 0
                    || unpacked.Position > unpacked.Frontier
                    || (request.Before is not null ? unpacked.Mode != "before" : unpacked.Mode is not ("after" or "resume")))
                    return BadCursor();

                if (request.Through is not null
                    && (!long.TryParse(request.Through, NumberStyles.None, CultureInfo.InvariantCulture, out var through)
                        || through != unpacked.Frontier))
                    return BadCursor();

                if (unpacked.MembershipId != currentMembershipId)
                    return Fail(Error.Conflict("ACCESS_CHANGED", "Access changed. Reload before trying again."));

                cursor = unpacked;
            }

            var forward = request.After is not null;
            var frontier = cursor is { Mode: "before" or "after" } ? cursor.Frontier : space.LastMessageSequence ?? 0;
            var position = cursor?.Position ?? 0;
            var expires = cursor?.ExpiresAt ?? now.AddHours(24);

            var rows = await data.ReadHistoryRowsAsync(
                request.ChannelId,
                frontier,
                position,
                forward,
                cursor is not null,
                request.Limit,
                cancellationToken);

            var page = rows.Take(request.Limit).OrderBy(m => m.ConversationSequence).ToArray();
            if (page.Any(m => m.AuthorId is null || m.ClientId is null || (m.DeletedAt is null && m.Content is null)))
                return Unavailable();

            await owner.CommitAsync(cancellationToken);
            await owner.DisposeAsync();

            var people = await profiles.ReadAsync(page.Select(m => m.AuthorId!.Value).Distinct().ToArray(), cancellationToken);
            if (page.Any(m => !people.ContainsKey(m.AuthorId!.Value)))
                return Unavailable();

            var items = page.Select(m => new ChannelMessageResponse(
                m.Id,
                m.SpaceId,
                people[m.AuthorId!.Value],
                m.ClientId!.Value,
                m.ConversationSequence.ToString(CultureInfo.InvariantCulture),
                m.Version.ToString(CultureInfo.InvariantCulture),
                m.DeletedAt is null ? m.Content : null,
                m.CreatedAt,
                m.EditedAt,
                m.DeletedAt, m.DeletedAt is null ? m.Moderation : null)).ToArray();

            string Protect(string mode, long pos, DateTimeOffset cursorExpires) => cursors.Protect(CursorPurpose, JsonSerializer.Serialize(new Cursor(
                1,
                request.ActorId,
                request.ServerId,
                request.ChannelId,
                currentMembershipId,
                request.Limit,
                ScopeName,
                mode,
                pos,
                frontier,
                cursorExpires)));

            var more = rows.Count > request.Limit;
            var next = more
                ? Protect(forward ? "after" : "before", forward ? page[^1].ConversationSequence : page[0].ConversationSequence, expires)
                : null;
            var resume = request.Before is null && (!forward || !more)
                ? Protect("resume", frontier, now.AddHours(24))
                : null;

            return Result.Success(new ChannelMessagePage(
                items,
                next,
                more,
                frontier.ToString(CultureInfo.InvariantCulture),
                resume));
        }
        catch (MessagingAccessFailure failure) { return Result.Failure<ChannelMessagePage>(failure.Error); }
        catch (MessagingUnavailableException) { return Unavailable(); }
    }

    private static Result<ChannelMessagePage> Fail(Error error) => Result.Failure<ChannelMessagePage>(error);
    private static Result<ChannelMessagePage> BadCursor() =>
        Fail(Error.Validation("CURSOR_INVALID", "The history cursor is invalid or expired; reload history."));
    private static Result<ChannelMessagePage> NotFound() =>
        Fail(Error.NotFound("RESOURCE_NOT_FOUND", "The requested channel is not available."));
    private static Result<ChannelMessagePage> Unavailable() =>
        Fail(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "The service cannot confirm this request. Please try again."));
}
