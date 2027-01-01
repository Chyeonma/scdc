using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;

namespace SCDC.Messaging.Application;

public sealed record ChannelHistoryRequest(
    Guid ActorId,
    Guid SessionId,
    Guid SecurityStamp,
    Guid ServerId,
    Guid ChannelId,
    int Limit,
    string? Before,
    string? After,
    string? Through,
    DateTimeOffset AccessExpiresAt = default);

public sealed record ChannelMessageResponse(
    Guid Id,
    Guid ChannelId,
    UserSummary Author,
    Guid ClientMessageId,
    string Sequence,
    string Version,
    string? Content,
    DateTimeOffset CreatedAt,
    DateTimeOffset? EditedAt,
    DateTimeOffset? DeletedAt,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Moderation = null);

public sealed record ChannelMessagePage(
    IReadOnlyList<ChannelMessageResponse> Items,
    string? NextCursor,
    bool HasMore,
    string ThroughSequence,
    string? ResumeCursor);

public interface IChannelMessageHistory
{
    Task<Result<ChannelMessagePage>> ReadAsync(ChannelHistoryRequest request, CancellationToken cancellationToken);
}

