using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Application.Identity.Contracts;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Application.Identity.Repositories;
using Application.Identity.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using IdentityUser = Application.Identity.Models.IdentityUser;

namespace Application.Identity.Services;

public sealed class AuthenticationService(
    IUserRepository users,
    IRefreshTokenRepository refreshTokens,
    ITokenService tokens,
    IPasswordHasher<IdentityUser> passwordHasher,
    IPasswordVerification passwords,
    IEmailSender emailSender,
    IDevelopmentMobileOtp mobileOtp,
    IMobileVerificationRepository mobileCodes,
    IAdministrationRepository administration,
    TimeProvider timeProvider,
    ILogger<AuthenticationService> logger) : IAuthenticationService
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);
    public const int MaxCodeAttempts = 5;

    public async Task<SignupResult> SignupAsync(SignupRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim();
        var now = timeProvider.GetUtcNow();
        var user = new IdentityUser(Guid.NewGuid(), UserIdGenerator.Generate(), "", true, null, email,
            SignupRequest.NormalizeMobileNumber(request.MobileNumber), IsDevelopmentMobileAccount: mobileOtp.Enabled,
            FirstName: PersonalNameAttribute.Normalize(request.FirstName), MiddleName: PersonalNameAttribute.Normalize(request.MiddleName),
            LastName: PersonalNameAttribute.Normalize(request.LastName));
        user = user with { PasswordHash = passwordHasher.HashPassword(user, request.Password) };
        var (code, verification) = CreateCode(user.Id, now);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await users.CreateAsync(user, NormalizeUserId(user.UserId), "User", verification, cancellationToken);
                break;
            }
            catch (SqlException exception) when (exception.Number == 50004 && attempt < 9)
            {
                user = user with { UserId = UserIdGenerator.Generate() };
            }
            catch (SqlException exception) when (exception.Number is 50005 or 2601 or 2627)
            {
                logger.LogWarning("Signup rejected: email already exists.");
                return new(SignupStatus.Duplicate);
            }
        }
        if (mobileOtp.Enabled)
        {
            logger.LogInformation("Development mobile signup created account {AccountId}; no SMS sent.", user.Id);
            return new(SignupStatus.Created, email, verification.ExpiresAt, "mobile-test", code, user.MobileNumber, user.UserId);
        }
        logger.LogInformation("Signup created account {AccountId}; email verification pending.", user.Id);
        return await SendCodeAsync(user.Id, email, code, verification, cancellationToken)
            ? new(SignupStatus.Created, email, verification.ExpiresAt, UserId: user.UserId)
            : new(SignupStatus.EmailFailed, email);
    }

    public async Task<bool> VerifyMobileAsync(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        if (!mobileOtp.Enabled) throw new InvalidOperationException("Development mobile OTP is disabled.");
        var user = await users.FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(request.Email), cancellationToken);
        if (user is not { IsActive: true, MobileVerificationPending: true })
        {
            logger.LogWarning("Development mobile verification rejected: no pending account.");
            return false;
        }
        var confirmed = await mobileCodes.ConfirmAsync(user.Id, HashVerificationCode(user.Id, request.Code),
            timeProvider.GetUtcNow(), MaxCodeAttempts, cancellationToken);
        logger.LogInformation("Development mobile verification for account {AccountId}: {Confirmed}.", user.Id, confirmed);
        return confirmed;
    }

    public async Task<SignupResponse?> ResendMobileAsync(ResendVerificationRequest request, CancellationToken cancellationToken)
    {
        if (!mobileOtp.Enabled) throw new InvalidOperationException("Development mobile OTP is disabled.");
        var user = await users.FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(request.Email), cancellationToken);
        if (user is not { IsActive: true, MobileVerificationPending: true })
        {
            logger.LogInformation("Development mobile resend skipped: no pending account.");
            return null;
        }
        var now = timeProvider.GetUtcNow();
        var (code, verification) = CreateCode(user.Id, now);
        if (!await mobileCodes.ReplaceAsync(user.Id, verification, now - ResendCooldown, cancellationToken))
        {
            logger.LogInformation("Development mobile resend skipped for account {AccountId}: cooldown active.", user.Id);
            return null;
        }
        return new(user.Email!, verification.ExpiresAt, "mobile-test", code, user.MobileNumber);
    }

    public async Task<bool> VerifyEmailAsync(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(request.Email), cancellationToken);
        if (user is not { IsActive: true, EmailVerificationPending: true })
        {
            logger.LogWarning("Email verification rejected: no pending verification.");
            return false;
        }
        var confirmed = await users.ConfirmEmailAsync(user.Id, HashVerificationCode(user.Id, request.Code), timeProvider.GetUtcNow(), MaxCodeAttempts, cancellationToken);
        if (confirmed)
        {
            logger.LogInformation("Email verified for account {AccountId}.", user.Id);
        }
        else
        {
            logger.LogWarning("Email verification failed for account {AccountId}.", user.Id);
        }
        return confirmed;
    }

    // Returns false only when a code was issued but could not be emailed; other cases look identical to callers.
    public async Task<bool> ResendVerificationAsync(ResendVerificationRequest request, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(request.Email), cancellationToken);
        if (user is not { IsActive: true, EmailVerificationPending: true })
        {
            return true;
        }
        var now = timeProvider.GetUtcNow();
        var (code, verification) = CreateCode(user.Id, now);
        if (!await users.ReplaceVerificationCodeAsync(user.Id, verification, now - ResendCooldown, cancellationToken))
        {
            logger.LogInformation("Verification resend skipped for account {AccountId}: cooldown active.", user.Id);
            return true;
        }
        return await SendCodeAsync(user.Id, user.Email!, code, verification, cancellationToken);
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var failed = new LoginResult(LoginStatus.Failed);
        var user = await users.FindByUserIdAsync(NormalizeUserId(request.UserId), cancellationToken)
            ?? await users.FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(request.UserId), cancellationToken);
        var verification = passwords.Verify(user, request.Password);
        var now = timeProvider.GetUtcNow();
        if (user is null || !user.IsActive || user.LockoutEnd > now)
        {
            logger.LogWarning("Login rejected: invalid credentials or unavailable account.");
            return failed;
        }
        if (verification == PasswordVerificationResult.Failed)
        {
            await users.RecordFailureAsync(user.Id, now, cancellationToken);
            logger.LogWarning("Login rejected: invalid credentials or unavailable account.");
            return failed;
        }
        if (user.IsDevelopmentMobileAccount && !mobileOtp.Enabled)
        {
            logger.LogWarning("Login rejected for development-only account {AccountId}: mobile test mode disabled.", user.Id);
            return failed;
        }
        if (user.MobileVerificationPending)
        {
            logger.LogWarning("Login rejected for account {AccountId}: mobile test verification pending.", user.Id);
            return new(LoginStatus.MobileNotVerified);
        }
        if (user.EmailVerificationPending)
        {
            logger.LogWarning("Login rejected for account {AccountId}: email not verified.", user.Id);
            return new(LoginStatus.EmailNotVerified);
        }

        var passwordHash = verification == PasswordVerificationResult.SuccessRehashNeeded
            ? passwordHasher.HashPassword(user, request.Password)
            : user.PasswordHash;
        var refreshToken = tokens.CreateRefreshToken();
        var expiresAt = now.AddDays(7);
        var record = new RefreshTokenRecord(tokens.HashRefreshToken(refreshToken), user.Id, Guid.NewGuid(), expiresAt, tokens.GetAccessTokenExpiresAt(now));
        switch (await users.CompleteLoginAsync(user.Id, passwordHash, now, record, user.TokenVersion, cancellationToken, request.ReplaceExistingSessions))
        {
            case LoginCompletion.Unavailable:
                logger.LogWarning("Login rejected: account became unavailable during authentication.");
                return failed;
            case LoginCompletion.SessionLimitReached:
                logger.LogWarning("Login rejected for account {AccountId}: active session limit reached.", user.Id);
                return new(LoginStatus.AlreadyLoggedIn);
        }
        if (request.ReplaceExistingSessions)
        {
            user = user with { TokenVersion = user.TokenVersion + 1 };
            logger.LogInformation("Existing sessions replaced for account {AccountId}.", user.Id);
        }
        var access = tokens.CreateAccessToken(user, now);
        logger.LogInformation("Login succeeded for account {AccountId}.", user.Id);
        return new(LoginStatus.Success, new(access.Token, access.ExpiresAt, refreshToken, expiresAt));
    }

    public async Task<TokenResponse?> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var replacement = tokens.CreateRefreshToken();
        var result = await refreshTokens.RotateAsync(tokens.HashRefreshToken(request.RefreshToken),
            tokens.HashRefreshToken(replacement), now, tokens.GetAccessTokenExpiresAt(now), cancellationToken);
        if (result.Status != RefreshStatus.Success || result.User is null
            || (result.User.IsDevelopmentMobileAccount && !mobileOtp.Enabled))
        {
            logger.LogWarning("Refresh rejected with status {RefreshStatus}.", result.Status);
            return null;
        }
        var access = tokens.CreateAccessToken(result.User, now);
        return new(access.Token, access.ExpiresAt, replacement, result.ExpiresAt);
    }

    public async Task LogoutAsync(RefreshRequest request, CancellationToken cancellationToken)
    {
        var revoked = await refreshTokens.RevokeAsync(tokens.HashRefreshToken(request.RefreshToken), timeProvider.GetUtcNow(), cancellationToken);
        logger.LogInformation("Logout processed; active session revoked: {Revoked}.", revoked);
    }

    public async Task<UserProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(id, cancellationToken);
        if (user is not { IsActive: true, EmailVerificationPending: false, MobileVerificationPending: false }
            || user.LockoutEnd > timeProvider.GetUtcNow() || (user.IsDevelopmentMobileAccount && !mobileOtp.Enabled)) return null;
        var roles = await administration.GetRolesAsync(id, cancellationToken);
        return new(user.Id, user.UserId, user.Email, user.MobileNumber, user.EmailConfirmedAt is not null,
            user.MobileConfirmedAt is not null, user.IsDevelopmentMobileAccount, roles, user.TokenVersion,
            user.FirstName, user.MiddleName, user.LastName, RolePermissions.ForRoles(roles));
    }

    public static string NormalizeUserId(string userId) => IdentityNormalization.NormalizeUserId(userId);

    public static string HashVerificationCode(Guid userId, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId:N}:{code}")));

    private static (string Code, EmailVerificationCode Verification) CreateCode(Guid userId, DateTimeOffset now)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        return (code, new(HashVerificationCode(userId, code), now + CodeLifetime, now));
    }

    private async Task<bool> SendCodeAsync(Guid userId, string email, string code, EmailVerificationCode verification, CancellationToken cancellationToken)
    {
        try
        {
            await emailSender.SendVerificationCodeAsync(email, code, CodeLifetime, cancellationToken);
            logger.LogInformation("Verification code sent for account {AccountId}.", userId);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Verification email failed for account {AccountId}: {ErrorType} {ErrorMessage}",
                userId, exception.GetType().Name, exception.Message);
            // Remove the undelivered code so the user can request a new one immediately.
            await users.DeleteVerificationCodeAsync(userId, verification.CodeHash, CancellationToken.None);
            return false;
        }
    }
}
