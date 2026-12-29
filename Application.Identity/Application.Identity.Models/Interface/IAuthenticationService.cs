using Application.Identity.Contracts;
using Application.Identity.Models;

namespace Application.Identity.Interfaces;

public interface IAuthenticationService
{
    Task<SignupResult> SignupAsync(SignupRequest request, CancellationToken cancellationToken);
    Task<bool> VerifyMobileAsync(VerifyEmailRequest request, CancellationToken cancellationToken);
    Task<SignupResponse?> ResendMobileAsync(ResendVerificationRequest request, CancellationToken cancellationToken);
    Task<bool> VerifyEmailAsync(VerifyEmailRequest request, CancellationToken cancellationToken);
    Task<bool> ResendVerificationAsync(ResendVerificationRequest request, CancellationToken cancellationToken);
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken);
    Task<TokenResponse?> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken);
    Task LogoutAsync(RefreshRequest request, CancellationToken cancellationToken);
    Task<UserProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken);
}
