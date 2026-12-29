using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Application.Identity.Models;

namespace Application.Identity.Contracts;

public sealed record ManagedUserRequest(
    [PersonalName] string? FirstName,
    [PersonalName(false)] string? MiddleName,
    [PersonalName] string? LastName,
    [Required, StringLength(100)] string Email,
    [Required, StringLength(25)] string MobileNumber,
    [Required, RegularExpression(RolePermissions.RolePattern)] string Role,
    bool IsActive,
    [Range(0, int.MaxValue)] int Revision = 0) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!EmailRules.IsValid(Email)) yield return new("Enter a valid email address.", [nameof(Email)]);
        if (!Regex.IsMatch(SignupRequest.NormalizeMobileNumber(MobileNumber), @"^\+?[1-9][0-9]{9,14}$"))
            yield return new("Enter a valid mobile number with 10-15 digits.", [nameof(MobileNumber)]);
    }
}

public sealed record CreateManagedUserRequest(
    [Required] ManagedUserRequest User,
    [Required, StringLength(1024, MinimumLength = 12)] string TemporaryPassword);

public sealed record ResetUserPasswordRequest(
    [Required, StringLength(1024, MinimumLength = 12)] string TemporaryPassword,
    [Range(0, int.MaxValue)] int Revision = 0);

public sealed record DeactivateUserRequest([Range(0, int.MaxValue)] int Revision);

public sealed record ChangePasswordRequest(
    [Required, StringLength(1024)] string CurrentPassword,
    [Required, StringLength(1024, MinimumLength = 12)] string NewPassword,
    [Required] string ConfirmPassword) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (NewPassword != ConfirmPassword) yield return new("Passwords must match.", [nameof(ConfirmPassword)]);
        if (CurrentPassword == NewPassword) yield return new("Choose a different new password.", [nameof(NewPassword)]);
    }
}

public enum ManagementStatus { Success, NotFound, Conflict, Forbidden, InvalidPassword, IdCollision }
public sealed record ManagementResult(ManagementStatus Status, string Message, Guid? UserId = null, string? LoginUserId = null);
public sealed record PasswordChangeResponse(bool PasswordChanged, bool NotificationSent, string Message);
