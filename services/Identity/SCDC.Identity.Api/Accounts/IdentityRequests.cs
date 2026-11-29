using System.ComponentModel.DataAnnotations;
using SCDC.Modules.Identity.Application;

namespace SCDC.Identity.Api.Controllers.Identity;

public sealed record RegisterRequest(
    [param: Required]
    [param: RegularExpression("^[A-Za-z0-9_.]{3,32}$")]
    string Username,
    [param: Required, StringLength(64, MinimumLength = 1)]
    string DisplayName,
    [param: Required, IdentityEmail, StringLength(254)]
    string Email,
    [param: Required, StringLength(128, MinimumLength = 8)]
    string Password)
{
    public string Username { get; init; } = IdentityInput.Text(Username);
    public string DisplayName { get; init; } = IdentityInput.Text(DisplayName);
    public string Email { get; init; } = IdentityInput.Email(Email);
}

public sealed record VerifyEmailRequest(
    [param: Required, StringLength(512, MinimumLength = 20)]
    string Token);

public sealed record LoginRequest(
    [param: Required, StringLength(254, MinimumLength = 3)]
    string Login,
    [param: Required, StringLength(128, MinimumLength = 1)]
    string Password,
    [param: StringLength(100)]
    string? DeviceName)
{
    public string Login { get; init; } = IdentityInput.Text(Login);
}

public sealed record RefreshRequest(
    [param: Required, StringLength(512, MinimumLength = 20)]
    string RefreshToken);

public sealed record LogoutRequest(
    [param: Required, StringLength(512, MinimumLength = 20)]
    string RefreshToken);

public sealed record ForgotPasswordRequest(
    [param: Required, IdentityEmail, StringLength(254)]
    string Email)
{
    public string Email { get; init; } = IdentityInput.Email(Email);
}

public sealed record ResetPasswordRequest(
    [param: Required, StringLength(512, MinimumLength = 20)]
    string Token,
    [param: Required, StringLength(128, MinimumLength = 8)]
    string NewPassword);

public sealed record ChangePasswordRequest(
    [param: Required, StringLength(128, MinimumLength = 1)]
    string CurrentPassword,
    [param: Required, StringLength(128, MinimumLength = 8)]
    string NewPassword);

public sealed record UpdateProfileRequest(
    [param: Required, StringLength(64, MinimumLength = 1)]
    string DisplayName,
    [param: StringLength(500)]
    string? Bio,
    [param: Required, StringLength(16, MinimumLength = 1)]
    string Locale,
    [param: Required, StringLength(64, MinimumLength = 1)]
    string Timezone)
{
    public string DisplayName { get; init; } = IdentityInput.Text(DisplayName);
    public string? Bio { get; init; } = IdentityInput.OptionalText(Bio);
    public string Locale { get; init; } = IdentityInput.Text(Locale);
    public string Timezone { get; init; } = IdentityInput.Text(Timezone);
}

internal sealed class IdentityEmailAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) => value is null || value is string email && IdentityInput.IsEmail(email);
}
