using Application.Identity.Models;

namespace Application.Identity.Repositories;

public interface IMobileVerificationRepository
{
    Task<bool> ReplaceAsync(Guid userId, EmailVerificationCode code, DateTimeOffset cutoff, CancellationToken cancellationToken);
    Task<bool> ConfirmAsync(Guid userId, string hash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken);
}
