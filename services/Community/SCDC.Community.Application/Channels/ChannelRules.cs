using System.Globalization;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Domain;

namespace SCDC.Modules.Community.Features.Channels.Application;

internal static class ChannelRules
{
    internal static int Version(string? value, string field)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result < 1 || value != result.ToString(CultureInfo.InvariantCulture))
            throw Invalid(field, "A positive resource version string is required.");
        return result;
    }
    internal static string Name(string? name)
    {
        if (name is null || !UnicodeTextPolicy.IsValidUnicode(name)) throw Invalid("name", "A valid Unicode name is required.");
        name = UnicodeTextPolicy.TrimWhitespace(name);
        if (!UnicodeTextPolicy.IsValidName(name, 1, 100)) throw Invalid("name", "Name must contain 1–100 UTF-16 units of single-line text.");
        return name;
    }
    internal static string? Topic(string? topic)
    {
        topic = UnicodeTextPolicy.NormalizeDescription(topic);
        if (topic is not null && (!UnicodeTextPolicy.IsValidUnicode(topic) || topic.Length > 1000)) throw Invalid("topic", "Topic must contain at most 1,000 valid UTF-16 units.");
        return topic;
    }
    internal static short Effect(string? value) => (short)(value == "allow" ? 1 : 2);
    internal static PermissionFailure Invalid(string field, string message) => new(new ValidationError("VALIDATION_FAILED", "Invalid channel data.", new Dictionary<string, string[]> { { field, [message] } }));
    internal static void EnsureCapacity(int serverVersion, int accessVersion, int version = 1, int access = 1)
    {
        if (serverVersion == int.MaxValue || accessVersion == int.MaxValue || version == int.MaxValue || access == int.MaxValue)
            throw PermissionFailure.Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached.");
    }

}
