using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SCDC.BuildingBlocks.Application.Results;
using SCDC.Contracts.Identity;
using SCDC.Identity.Api.Errors;
using SCDC.Modules.Identity.Application;

namespace SCDC.Identity.Api.Controllers.Identity;

[Route("api/v1/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(
    IRegistrationService registrationService,
    IAuthenticationService authenticationService,
    IUserAccountService userAccountService,
    IRevocationStatusReader revocations) : ApiControllerBase
{
    public const string RefreshCookieName = "scdc_refresh_token";
    private const string RefreshCookiePath = "/api/v1/auth";
    private const string TransportHeader = "X-SCDC-Token-Transport";
    [Authorize]
    [HttpGet("revocations/{operationId:guid}")]
    public async Task<IActionResult> GetRevocation(Guid operationId, CancellationToken cancellationToken)
    {
        var status = await revocations.ReadAsync(operationId, User.GetUserId(), cancellationToken);
        return status is null ? NotFound() : Ok(new { status.OperationId, status.Phase, version = status.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), status.CleanupPending });
    }
    [AllowAnonymous]
    [HttpPost("register")]
    [ProducesResponseType<RegistrationResponse>(StatusCodes.Status201Created)]
    public async Task<ActionResult<RegistrationResponse>> Register(
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        var result = await registrationService.RegisterAsync(
            new RegisterUserCommand(
                request.Username,
                request.DisplayName,
                request.Email,
                request.Password,
                CreateRequestContext()),
            cancellationToken);
        return FromCreatedResult(result, "/api/v1/users/me");
    }

    [AllowAnonymous]
    [HttpPost("verify-email")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> VerifyEmail(
        VerifyEmailRequest request,
        CancellationToken cancellationToken)
    {
        var result = await registrationService.VerifyEmailAsync(
            new VerifyEmailCommand(request.Token, CreateRequestContext()),
            cancellationToken);
        return FromNoContentResult(result);
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AuthResponse>> Login(
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        var result = await authenticationService.LoginAsync(
            new LoginCommand(
                request.Login,
                request.Password,
                CreateRequestContext(request.DeviceName)),
            cancellationToken);
        if (result.IsFailure)
        {
            return ApiErrorMapper.ToObjectResult(result.Error, HttpContext);
        }
        SetRefreshCookie(result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Ok(FormatAuthResponse(result.Value));
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AuthResponse>> Refresh(
        RefreshRequest? request,
        CancellationToken cancellationToken)
    {
        var token = ResolveRefreshToken(request?.RefreshToken, out var validationError);
        if (token is null)
        {
            return ApiErrorMapper.ToObjectResult(validationError!, HttpContext);
        }
        var result = await authenticationService.RefreshAsync(
            new RefreshSessionCommand(token, CreateRequestContext()),
            cancellationToken);
        if (result.IsFailure)
        {
            if (IsTerminalAuthError(result.Error))
            {
                ClearRefreshCookie();
            }
            return ApiErrorMapper.ToObjectResult(result.Error, HttpContext);
        }
        SetRefreshCookie(result.Value.RefreshToken, result.Value.RefreshTokenExpiresAt);
        return Ok(FormatAuthResponse(result.Value));
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(
        LogoutRequest? request,
        CancellationToken cancellationToken)
    {
        var token = ResolveRefreshToken(request?.RefreshToken, out var validationError);
        if (token is null)
        {
            return ApiErrorMapper.ToObjectResult(validationError!, HttpContext);
        }
        var result = await authenticationService.LogoutAsync(
            new LogoutCommand(token, CreateRequestContext()),
            cancellationToken);
        if (result.IsSuccess)
        {
            ClearRefreshCookie();
        }
        return FromNoContentResult(result);
    }

    [Authorize]
    [HttpPost("logout-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LogoutAll(CancellationToken cancellationToken)
    {
        var result = await authenticationService.LogoutAllAsync(
            User.GetUserId(),
            CreateRequestContext(),
            cancellationToken);
        if (result.IsSuccess)
        {
            ClearRefreshCookie();
        }
        return FromNoContentResult(result);
    }

    [AllowAnonymous]
    [HttpPost("forgot-password")]
    [ProducesResponseType<PasswordResetRequestedResponse>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<PasswordResetRequestedResponse>> ForgotPassword(
        ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await registrationService.ForgotPasswordAsync(
            new ForgotPasswordCommand(request.Email, CreateRequestContext()),
            cancellationToken);
        return FromAcceptedResult(result);
    }

    [AllowAnonymous]
    [HttpPost("resend-verification")]
    [ProducesResponseType<VerificationRequestedResponse>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<VerificationRequestedResponse>> ResendVerification(
        ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await registrationService.ResendVerificationAsync(
            new ResendVerificationCommand(request.Email, CreateRequestContext()), cancellationToken);
        return FromAcceptedResult(result);
    }

    [AllowAnonymous]
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword(
        ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await registrationService.ResetPasswordAsync(
            new ResetPasswordCommand(
                request.Token,
                request.NewPassword,
                CreateRequestContext()),
            cancellationToken);
        if (result.IsSuccess)
        {
            ClearRefreshCookie();
        }
        return FromNoContentResult(result);
    }

    [Authorize]
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await userAccountService.ChangePasswordAsync(
            new ChangePasswordCommand(
                User.GetUserId(),
                User.GetSessionId(),
                request.CurrentPassword,
                request.NewPassword,
                CreateRequestContext()),
            cancellationToken);
        if (result.IsSuccess)
        {
            ClearRefreshCookie();
        }
        return FromNoContentResult(result);
    }

    [Authorize]
    [HttpGet("sessions")]
    [ProducesResponseType<IReadOnlyList<SessionResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SessionResponse>>> GetSessions(
        CancellationToken cancellationToken)
    {
        var result = await authenticationService.GetSessionsAsync(
            User.GetUserId(),
            User.GetSessionId(),
            cancellationToken);
        return FromResult(result);
    }

    [Authorize]
    [HttpDelete("sessions/{sessionId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeSession(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        var result = await authenticationService.RevokeSessionAsync(
            User.GetUserId(),
            sessionId,
            CreateRequestContext(),
            cancellationToken);
        return FromNoContentResult(result);
    }

    private bool IsCookieTransport() =>
        string.Equals(Request.Headers[TransportHeader], "cookie", StringComparison.OrdinalIgnoreCase);

    private bool IsSecureRequest() =>
        Request.IsHttps || string.Equals(Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

    private AuthResponse FormatAuthResponse(AuthResponse response) =>
        IsCookieTransport() ? response with { RefreshToken = string.Empty } : response;

    private string? ResolveRefreshToken(string? bodyToken, out Error? error)
    {
        var candidate = !string.IsNullOrWhiteSpace(bodyToken)
            ? bodyToken
            : Request.Cookies.TryGetValue(RefreshCookieName, out var cookieToken) ? cookieToken : null;
        if (!string.IsNullOrWhiteSpace(candidate) && candidate.Length is >= 20 and <= 512)
        {
            error = null;
            return candidate;
        }
        error = Error.Validation(
            "Common.ValidationFailed",
            "Refresh token is required and must be between 20 and 512 characters.");
        return null;
    }

    private void SetRefreshCookie(string refreshToken, DateTimeOffset expiresAt)
    {
        Response.Cookies.Append(RefreshCookieName, refreshToken, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = RefreshCookiePath,
            Secure = IsSecureRequest(),
            IsEssential = true,
            Expires = expiresAt
        });
    }

    private void ClearRefreshCookie()
    {
        Response.Cookies.Delete(RefreshCookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = RefreshCookiePath,
            Secure = IsSecureRequest(),
            IsEssential = true
        });
    }

    private static bool IsTerminalAuthError(Error error) =>
        error.Type is ErrorType.Unauthorized or ErrorType.Forbidden;

    private RequestContext CreateRequestContext(string? deviceName = null) => new(
        HttpContext.Connection.RemoteIpAddress?.ToString(),
        Request.Headers.UserAgent.ToString(),
        deviceName);
}
