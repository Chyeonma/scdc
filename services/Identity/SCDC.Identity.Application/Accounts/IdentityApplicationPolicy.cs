namespace SCDC.Modules.Identity.Application;

internal sealed class IdentityApplicationPolicy
{
    public int SessionDays { get; init; }
    public int EmailVerificationTokenMinutes { get; init; }
    public int PasswordResetTokenMinutes { get; init; }
    public int MaxFailedLoginAttempts { get; init; }
    public int LockoutMinutes { get; init; }
    public int AccountTokenCooldownSeconds { get; init; }
    public bool ExposeDevelopmentTokens { get; init; }
}
