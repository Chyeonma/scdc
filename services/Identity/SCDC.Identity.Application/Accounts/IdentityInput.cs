using System.Net.Mail;

namespace SCDC.Modules.Identity.Application;

/// <summary>Canonical account input shared by HTTP adapters and application entry points.</summary>
public static class IdentityInput
{
    public static string Text(string? value) => (value ?? string.Empty).Trim();
    public static string Email(string? value) => Text(value).ToLowerInvariant();
    public static string? OptionalText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static bool IsText(string? value)
    {
        if (value is null) return true;
        for (var index = 0; index < value.Length; index++)
        {
            var c = value[index];
            if (c == '\0' || char.IsLowSurrogate(c)) return false;
            if (char.IsHighSurrogate(c) && (++index >= value.Length || !char.IsLowSurrogate(value[index]))) return false;
        }
        return true;
    }

    public static bool IsEmail(string? value)
    {
        var email = Email(value);
        return email.Length is >= 3 and <= 254 && IsText(email)
            && MailAddress.TryCreate(email, out var address)
            && address.Address.Equals(email, StringComparison.OrdinalIgnoreCase);
    }
}
