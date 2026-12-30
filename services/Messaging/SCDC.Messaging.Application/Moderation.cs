using System.Text.Json;
using System.Text.Json.Nodes;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Messaging.Domain;

namespace SCDC.Messaging.Application;

internal interface IContentDetector
{
    Task<Detection> CheckAsync(string text, byte[]? image, CancellationToken token);
}

internal record ImageDetection(string Label);
internal record OcrDetection(string Label, bool? Uncertain);
internal record Detection(string Text, ImageDetection? Image, OcrDetection? Ocr, string? Jpeg);

internal record Review(string? Action = null, string? Jpeg = null, Error? Error = null)
{
    internal static Review Unavailable => new(Error: Error.ServiceUnavailable("MODERATION_UNAVAILABLE", "Content check unavailable."));
    internal static Review Invalid => new(Error: Error.Validation("INVALID_IMAGE", "Unsupported or oversized image."));

    public static async Task<Review> CheckAsync(IContentDetector? detector, string text, byte[]? image, bool confirmed, CancellationToken ct)
    {
        if (image is { Length: 0 or > 2097152 }) return Invalid;
        if (detector is null) return image is null ? new() : Unavailable;
        var d = await detector.CheckAsync(text, image, ct);
        return Decide(d, image is not null, confirmed);
    }

    private static bool Known(string? label) => label is "CLEAN" or "OFFENSIVE" or "HATE" or "UNCERTAIN";

    internal static Review Decide(Detection d, bool hasImage, bool confirmed)
    {
        if (!Known(d.Text) || hasImage != (d.Image is not null)
            || hasImage && (d.Image?.Label is not ("SFW" or "NSFW" or "NSFL")
                || d.Ocr?.Uncertain is null || !(Known(d.Ocr.Label) || d.Ocr.Label == "NO_TEXT")
                || string.IsNullOrEmpty(d.Jpeg))
            || !hasImage && (d.Ocr is not null || d.Jpeg is not null)) return Unavailable;
        if (d.Text == "HATE" || d.Ocr?.Label == "HATE" || d.Image?.Label == "NSFL")
            return new(Error: Error.Validation("CONTENT_REJECTED", "Content rejected by policy."));
        var warn = d.Text != "CLEAN" || d.Image?.Label == "NSFW" || d.Ocr?.Uncertain == true
            || d.Ocr?.Label is "OFFENSIVE" or "UNCERTAIN";
        if (warn && !confirmed)
            return new(Error: Error.Conflict("CONFIRMATION_REQUIRED", "Review this message before sending."));
        return new(hasImage ? (warn ? "HIDE" : "IMAGE") : (warn ? "WARN" : null), d.Jpeg);
    }

    public void Apply(TextMessage message)
    {
        var fields = JsonSerializer.Deserialize<JsonObject>(message.Metadata)!;
        fields.Remove("aiReviewRequested");
        if (Action is null) fields.Remove("aiAction"); else fields["aiAction"] = Action;
        if (Jpeg is null) fields.Remove("aiImage"); else fields["aiImage"] = Jpeg;
        message.Metadata = JsonSerializer.SerializeToElement(fields);
    }
}

public record MessageMedia(string? Jpeg, bool ReviewRequested);

public interface IMessageMedia
{
    Task<Result<MessageMedia>> AccessAsync(AuthenticatedSession actor, Guid space, Guid id,
        ConversationKind kind, string? reportVersion, CancellationToken token);
}

internal sealed class MessageMediaService(IMessageData data, IConversationData reads, IMessagingAuthority authority,
    PrivateConversationMembership membership) : IMessageMedia
{
    public async Task<Result<MessageMedia>> AccessAsync(AuthenticatedSession actor, Guid space, Guid id,
        ConversationKind kind, string? reportVersion, CancellationToken token)
    {
        var report = reportVersion is not null;
        try
        {
            var permit = await authority.AcquireAsync(actor, IdentityPurpose.DmRead, space, token);
            await using var owner = await data.BeginAsync(permit, token);
            if (await membership.LockAsync(actor.UserId, space, kind, report, token) is null) return Missing();
            var message = await data.TrackMessageAsync(id, space, token);
            if (message is null || message.DeletedAt is not null) return Missing();
            string? jpeg = null;
            if (report)
            {
                if (message.Action is not ("WARN" or "HIDE") || message.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) != reportVersion)
                    return Missing();
                var fields = JsonSerializer.Deserialize<JsonObject>(message.Metadata)!;
                fields["aiReviewRequested"] = true;
                message.Metadata = JsonSerializer.SerializeToElement(fields);
                await data.SaveAsync(token);
            }
            else
            {
                if (message.Action is not ("IMAGE" or "HIDE") || !message.Metadata.TryGetProperty("aiImage", out var value)) return Missing();
                jpeg = value.GetString();
            }
            await reads.EnsureAccessAsync(permit, token);
            await owner.CommitAsync(token);
            return Result.Success(new MessageMedia(jpeg, report));
        }
        catch (MessagingAccessFailure e) { return Result.Failure<MessageMedia>(e.Error); }
        catch (MessagingUnavailableException) { return Result.Failure<MessageMedia>(Error.ServiceUnavailable("AUTHORITY_UNAVAILABLE", "Cannot confirm access.")); }
    }

    private static Result<MessageMedia> Missing() => Result.Failure<MessageMedia>(Error.NotFound("RESOURCE_NOT_FOUND", "Message unavailable."));
}
