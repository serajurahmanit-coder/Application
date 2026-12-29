using Application.Identity.Models;

namespace Application.Identity.Interfaces;

public interface IRefreshTokenRepository
{
    Task<RefreshResult> RotateAsync(string currentHash, string replacementHash, DateTimeOffset now, DateTimeOffset replacementAccessExpiresAt, CancellationToken cancellationToken);
    Task<bool> RevokeAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken);
}
