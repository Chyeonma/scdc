using System.Globalization;
using SCDC.BuildingBlocks.Application.Results;

namespace SCDC.Modules.Community.Application.Admission;

public sealed record CommunityPage<T>(IReadOnlyList<T> Items, string? NextCursor);
internal sealed record AdmissionServer(Guid Id, Guid OwnerId, short Visibility, short JoinMode, int Version, int AccessVersion);
internal interface IAdmissionTransaction : IAsyncDisposable
{
    AdmissionServer Server { get; }
    Task CommitAsync(CancellationToken ct);
}
internal sealed class AdmissionFailure(Error error) : Exception
{
    public Error Error { get; } = error;
}
internal static class AdmissionRules
{
    public static AdmissionFailure Invalid(string field, string message) => new(new ValidationError(
        "VALIDATION_FAILED", "Invalid community data.", new Dictionary<string, string[]> { [field] = [message] }));
    public static AdmissionFailure Missing() => new(Error.NotFound("RESOURCE_NOT_FOUND", "Resource was not found."));
    public static AdmissionFailure Conflict(string code, string message) => new(Error.Conflict(code, message));
    public static int Version(string? value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            || version < 1 || value != version.ToString(CultureInfo.InvariantCulture))
            throw Invalid("expectedVersion", "A positive resource version string is required.");
        return version;
    }
    public static void MatchVersion(string actual, string? expected)
    {
        Version(expected);
        if (actual != expected) throw Conflict("VERSION_CONFLICT", "The resource changed. Reload before saving.");
    }
    public static void Capacity(params int[] versions)
    {
        if (versions.Any(v => v == int.MaxValue))
            throw Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached.");
    }
    public static void Operation(Guid id)
    {
        if (id.Version != 4 || (id.ToByteArray(true)[8] & 0xc0) != 0x80)
            throw Invalid("clientOperationId", "A UUIDv4 with RFC variant is required.");
    }
    public static void Page(int limit)
    {
        if (limit is < 1 or > 50) throw Invalid("limit", "Limit must be between 1 and 50.");
    }
    public static async Task<Result<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try { return Result.Success(await action()); }
        catch (AdmissionFailure failure) { return Result.Failure<T>(failure.Error); }
    }
}
