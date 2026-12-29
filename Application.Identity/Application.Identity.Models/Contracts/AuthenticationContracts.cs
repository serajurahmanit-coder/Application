using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Application.Identity.Contracts;

public sealed record LoginRequest(
    [Required, StringLength(100)] string UserId,
    [Required, StringLength(1024)] string Password,
    bool ReplaceExistingSessions = false);

public sealed partial record SignupRequest(
    [Required, StringLength(100)] string Email,
    [Required, StringLength(25)] string MobileNumber,
    [Required, StringLength(1024, MinimumLength = 12)] string Password,
    [Required] string ConfirmPassword,
    [PersonalName] string? FirstName,
    [PersonalName(false)] string? MiddleName,
    [PersonalName] string? LastName) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!EmailRules.IsValid(Email))
        {
            yield return new ValidationResult("Enter a valid email address.", [nameof(Email)]);
        }
        if (!MobilePattern().IsMatch(NormalizeMobileNumber(MobileNumber)))
        {
            yield return new ValidationResult("Enter a valid mobile number with 10-15 digits, optionally starting with +.", [nameof(MobileNumber)]);
        }
        if (Password != ConfirmPassword)
        {
            yield return new ValidationResult("Passwords must match.", [nameof(ConfirmPassword)]);
        }
    }

    public static string NormalizeMobileNumber(string? value) =>
        new((value ?? "").Where(character => character is not (' ' or '-' or '(' or ')')).ToArray());

    [GeneratedRegex(@"^\+?[1-9][0-9]{9,14}$")]
    private static partial Regex MobilePattern();
}

public static class EmailRules
{
    public static bool IsValid(string? email)
    {
        var trimmed = email?.Trim();
        return !string.IsNullOrEmpty(trimmed) && trimmed.Length <= 100
            && MailAddress.TryCreate(trimmed, out var address) && address.Address == trimmed
            && address.Host.Contains('.');
    }
}

public sealed record SignupResponse(string Email, DateTimeOffset CodeExpiresAt,
    string VerificationMethod = "email", string? DevelopmentCode = null, string? MobileNumber = null, string? UserId = null);

public sealed record VerifyEmailRequest(
    [Required, StringLength(100)] string Email,
    [Required, RegularExpression(@"^[0-9]{6}$", ErrorMessage = "Enter the 6-digit code.")] string Code);

public sealed record ResendVerificationRequest(
    [Required, StringLength(100)] string Email);

public sealed record RefreshRequest(
    [Required, StringLength(128, MinimumLength = 64)] string RefreshToken);

public sealed record TokenResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    string TokenType = "Bearer");

public sealed record UserProfile(Guid Id, string UserId, string? Email = null, string? MobileNumber = null,
    bool EmailVerified = false, bool MobileVerified = false, bool IsDevelopmentMobileAccount = false,
    IReadOnlyList<string>? Roles = null, int Revision = 0,
    string? FirstName = null, string? MiddleName = null, string? LastName = null,
    IReadOnlyList<string>? Permissions = null);
