namespace Application.Identity.Models;

public sealed record IdentityUser(
    Guid Id,
    string UserId,
    string PasswordHash,
    bool IsActive,
    DateTimeOffset? LockoutEnd,
    string? Email = null,
    string? MobileNumber = null,
    DateTimeOffset? EmailConfirmedAt = null,
    bool IsDevelopmentMobileAccount = false,
    DateTimeOffset? MobileConfirmedAt = null,
    bool IsManagedAccount = false,
    int TokenVersion = 0,
    string? FirstName = null, string? MiddleName = null, string? LastName = null)
{
    // Administrator-provisioned accounts need no public signup verification; contact ownership remains unverified.
    public bool EmailVerificationPending => !IsManagedAccount && !IsDevelopmentMobileAccount && Email is not null && EmailConfirmedAt is null;
    public bool MobileVerificationPending => IsDevelopmentMobileAccount && MobileConfirmedAt is null;
}

public sealed record EmailVerificationCode(string CodeHash, DateTimeOffset ExpiresAt, DateTimeOffset SentAt);

public enum SignupStatus { Created, Duplicate, EmailFailed }

public sealed record SignupResult(SignupStatus Status, string? Email = null, DateTimeOffset? CodeExpiresAt = null,
    string VerificationMethod = "email", string? DevelopmentCode = null, string? MobileNumber = null, string? UserId = null);

public enum LoginStatus { Success, Failed, EmailNotVerified, MobileNotVerified, AlreadyLoggedIn }

public enum LoginCompletion { Completed, Unavailable, SessionLimitReached }

public sealed record LoginResult(LoginStatus Status, Contracts.TokenResponse? Tokens = null);

public sealed record RefreshTokenRecord(
    string TokenHash,
    Guid UserId,
    Guid FamilyId,
    DateTimeOffset ExpiresAt,
    DateTimeOffset AccessTokenExpiresAt);

public enum RefreshStatus { Success, Invalid, Reused, TooEarly }

public sealed record RefreshResult(
    RefreshStatus Status,
    IdentityUser? User = null,
    DateTimeOffset ExpiresAt = default);
