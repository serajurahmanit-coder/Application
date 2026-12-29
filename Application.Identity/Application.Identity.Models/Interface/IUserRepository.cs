using Application.Identity.Models;

namespace Application.Identity.Interfaces;

public interface IUserRepository
{
    Task<IdentityUser?> FindByUserIdAsync(string normalizedUserId, CancellationToken cancellationToken);
    Task<IdentityUser?> FindByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<IdentityUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task RecordFailureAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);
    Task<LoginCompletion> CompleteLoginAsync(Guid id, string passwordHash, DateTimeOffset now, RefreshTokenRecord refreshToken, int expectedVersion, CancellationToken cancellationToken, bool replaceExistingSessions = false);
    Task CreateAsync(IdentityUser user, string normalizedUserId, string roleName, EmailVerificationCode? verification, CancellationToken cancellationToken);
    Task<bool> ReplaceVerificationCodeAsync(Guid userId, EmailVerificationCode code, DateTimeOffset resendCutoff, CancellationToken cancellationToken);
    Task DeleteVerificationCodeAsync(Guid userId, string codeHash, CancellationToken cancellationToken);
    Task<bool> ConfirmEmailAsync(Guid userId, string codeHash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken);
}
