using System.Net.Mail;
using Application.Identity.Contracts;
using Application.Identity.Interfaces;
using IdentityUser = Application.Identity.Models.IdentityUser;
using Application.Identity.Repositories;
using Microsoft.AspNetCore.Identity;

namespace Application.Identity.Services;

public sealed class UserManagementService(IUserManagementRepository management, IUserRepository users,
    IPasswordHasher<IdentityUser> passwords, IAccountNotificationSender notifications,
    TimeProvider timeProvider, ILogger<UserManagementService> logger) : IUserManagementService
{
    public async Task<ManagementResult> CreateAsync(Guid actor, CreateManagedUserRequest request, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var loginUserId = UserIdGenerator.Generate();
            var account = new IdentityUser(id, loginUserId, "", request.User.IsActive, null);
            var hash = passwords.HashPassword(account, request.TemporaryPassword);
            var result = await management.SaveAsync(actor, id, request.User, hash, "Create", 0, timeProvider.GetUtcNow(), cancellationToken, loginUserId);
            if (result.Status != ManagementStatus.IdCollision) return result;
        }
        throw new InvalidOperationException("Unable to generate a unique user ID.");
    }

    public Task<ManagementResult> UpdateAsync(Guid actor, Guid id, ManagedUserRequest request, CancellationToken cancellationToken) =>
        management.SaveAsync(actor, id, request, null, "Update", request.Revision, timeProvider.GetUtcNow(), cancellationToken);

    public Task<ManagementResult> DeactivateAsync(Guid actor, Guid id, DeactivateUserRequest request, CancellationToken cancellationToken) =>
        management.SaveAsync(actor, id, null, null, "Deactivate", request.Revision, timeProvider.GetUtcNow(), cancellationToken);

    public async Task<ManagementResult> ResetAsync(Guid actor, Guid id, ResetUserPasswordRequest request, CancellationToken cancellationToken)
    {
        var account = await users.FindByIdAsync(id, cancellationToken);
        if (account is null) return new(ManagementStatus.NotFound, "User not found.");
        if (account.TokenVersion != request.Revision)
            return new(ManagementStatus.Conflict, "This account was changed. Refresh the directory before retrying.");
        if (passwords.VerifyHashedPassword(account, account.PasswordHash, request.TemporaryPassword) != PasswordVerificationResult.Failed)
            return new(ManagementStatus.Conflict, "Choose a password different from the current password.");
        return await management.SaveAsync(actor, id, null, passwords.HashPassword(account, request.TemporaryPassword),
            "Reset", account.TokenVersion, timeProvider.GetUtcNow(), cancellationToken);
    }

    public async Task<(ManagementResult Result, PasswordChangeResponse? Response)> ChangeOwnPasswordAsync(
        Guid id, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var account = await users.FindByIdAsync(id, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (account is not { IsActive: true } || account.LockoutEnd > now)
            return (new(ManagementStatus.Forbidden, "Account is unavailable."), null);
        if (passwords.VerifyHashedPassword(account, account.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
        {
            await users.RecordFailureAsync(id, now, cancellationToken);
            return (new(ManagementStatus.InvalidPassword, "Current password is incorrect."), null);
        }
        if (string.IsNullOrWhiteSpace(account.Email))
            return (new(ManagementStatus.Conflict, "Ask an administrator to add your email before changing your password, so a security notification can be sent."), null);
        if (!await management.ChangePasswordAsync(account, passwords.HashPassword(account, request.NewPassword), now, cancellationToken))
            return (new(ManagementStatus.Conflict, "Your account changed during this request. Sign in again and retry."), null);

        // The password is committed. A disconnected HTTP client must not cancel the security notification.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await notifications.SendPasswordChangedAsync(account.Email, now, timeout.Token);
            return (new(ManagementStatus.Success, "Password changed."), new(true, true,
                "Password changed and email notification sent. All sessions were revoked. Sign in with your new password."));
        }
        catch (Exception exception) when (exception is SmtpException or InvalidOperationException or FormatException or OperationCanceledException)
        {
            logger.LogError("Password changed for account {AccountId}, but notification failed ({FailureType}).", id, exception.GetType().Name);
            return (new(ManagementStatus.Success, "Password changed; notification failed."), new(true, false,
                "Your password was changed, but the email notification could not be sent. Do not retry the old password. Sign in with your new password."));
        }
    }
}
