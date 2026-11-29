using System.Globalization;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.BuildingBlocks.Application.Text;
using SCDC.Modules.Community.Features.Permissions.Application;
using SCDC.Modules.Community.Features.Permissions.Domain;

namespace SCDC.Modules.Community.Features.Permissions.Application;

internal static class RoleRules
{
    internal static int Version(string? value)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1 || value != version.ToString(CultureInfo.InvariantCulture))
            throw PermissionFailure.Invalid("expectedVersion", "A positive resource version string is required.");
        return version;
    }
    internal static string Name(string? name)
    {
        if (name is null || !UnicodeTextPolicy.IsValidUnicode(name)) throw PermissionFailure.Invalid("name", "A valid Unicode name is required.");
        name = UnicodeTextPolicy.TrimWhitespace(name);
        if (!UnicodeTextPolicy.IsValidName(name, 1, 64)) throw PermissionFailure.Invalid("name", "Name must contain 1–64 UTF-16 units of single-line text.");
        return name;
    }
    internal static IReadOnlyList<string> NormalizePermissions(IReadOnlyList<string>? permissions)
    {
        if (permissions is null || permissions.Count > 5 || permissions.Any(code => !ManagementPermissions.Contains(code)) || permissions.Distinct(StringComparer.Ordinal).Count() != permissions.Count)
            throw PermissionFailure.Invalid("permissions", "Specify distinct supported management permissions.");
        return permissions.Order(StringComparer.Ordinal).ToArray();
    }
    internal static void EnsureCapacity(int serverVersion, int accessVersion, int version = 1, int access = 1)
    {
        if (serverVersion == int.MaxValue || accessVersion == int.MaxValue || version == int.MaxValue || access == int.MaxValue)
            throw PermissionFailure.Conflict("VERSION_LIMIT_REACHED", "The resource version limit has been reached.");
    }

}
