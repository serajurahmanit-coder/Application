using Application.Identity.Contracts;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Application.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Application.Identity.Controllers;

[ApiController]
[Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(IAuthenticationService authentication, IDevelopmentMobileOtp mobileOtp, IUserManagementService management) : ControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("signup")]
    public async Task<ActionResult<SignupResponse>> Signup(SignupRequest request, CancellationToken cancellationToken)
    {
        var result = await authentication.SignupAsync(request, cancellationToken);
        return result.Status switch
        {
            SignupStatus.Duplicate => Problem(statusCode: StatusCodes.Status409Conflict,
                title: "An account with this email already exists. Sign in or verify your email."),
            SignupStatus.EmailFailed => Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Your account was created, but we couldn't send the verification email. Request a new code."),
            _ => StatusCode(StatusCodes.Status202Accepted, new SignupResponse(result.Email!, result.CodeExpiresAt!.Value,
                result.VerificationMethod, result.DevelopmentCode, result.MobileNumber, result.UserId))
        };
    }

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("verify-mobile")]
    public async Task<IActionResult> VerifyMobile(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        if (!mobileOtp.Enabled) return NotFound();
        return await authentication.VerifyMobileAsync(request, cancellationToken)
            ? NoContent()
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: "The mobile test code is invalid or has expired.");
    }

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("resend-mobile")]
    public async Task<IActionResult> ResendMobile(ResendVerificationRequest request, CancellationToken cancellationToken)
    {
        if (!mobileOtp.Enabled) return NotFound();
        return Accepted(await authentication.ResendMobileAsync(request, cancellationToken));
    }

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request, CancellationToken cancellationToken) =>
        await authentication.VerifyEmailAsync(request, cancellationToken)
            ? NoContent()
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: "The verification code is invalid or has expired.");

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("resend-verification")]
    public async Task<IActionResult> ResendVerification(ResendVerificationRequest request, CancellationToken cancellationToken) =>
        await authentication.ResendVerificationAsync(request, cancellationToken)
            ? Accepted()
            : Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "We couldn't send the verification email. Try again shortly.");

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("login")]
    public async Task<ActionResult<TokenResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await authentication.LoginAsync(request, cancellationToken);
        return result.Status switch
        {
            LoginStatus.Success => Ok(result.Tokens),
            LoginStatus.MobileNotVerified => Problem(statusCode: StatusCodes.Status403Forbidden,
                title: "Complete mobile test verification before signing in.",
                extensions: new Dictionary<string, object?> { ["verificationMethod"] = "mobile-test" }),
            LoginStatus.EmailNotVerified => Problem(statusCode: StatusCodes.Status403Forbidden,
                title: "Verify your email address before signing in."),
            LoginStatus.AlreadyLoggedIn => Problem(statusCode: StatusCodes.Status409Conflict,
                title: "You are already logged in on another device. Choose whether to sign out previous sessions and sign in here.",
                extensions: new Dictionary<string, object?> { ["code"] = "alreadyLoggedIn" }),
            _ => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email, user ID or password.")
        };
    }

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("refresh")]
    public async Task<ActionResult<TokenResponse>> Refresh(RefreshRequest request, CancellationToken cancellationToken)
    {
        var result = await authentication.RefreshAsync(request, cancellationToken);
        return result is null
            ? Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Refresh token is invalid, expired, or not yet eligible.")
            : Ok(result);
    }

    [AllowAnonymous]
    [EnableRateLimiting("Authentication")]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken cancellationToken)
    {
        await authentication.LogoutAsync(request, cancellationToken);
        return NoContent();
    }

    [Authorize]
    [EnableRateLimiting("Authentication")]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var (result, response) = await management.ChangeOwnPasswordAsync(
            Guid.Parse(User.FindFirst("sub")!.Value), request, cancellationToken);
        return result.Status switch
        {
            ManagementStatus.Success => Ok(response),
            ManagementStatus.InvalidPassword => Problem(statusCode: 400, title: result.Message),
            ManagementStatus.Forbidden => Problem(statusCode: 403, title: result.Message),
            _ => Problem(statusCode: 409, title: result.Message)
        };
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<UserProfile>> Me(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst("sub")?.Value, out var id))
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid access token subject.");
        }
        var profile = await authentication.GetProfileAsync(id, cancellationToken);
        return profile is null
            ? Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Account is unavailable.")
            : Ok(profile);
    }
}
