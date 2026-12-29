using Application.Identity.Contracts;

namespace Application.Identity.Services;

public interface IUserManagementService
{
    Task<ManagementResult> CreateAsync(Guid actor, CreateManagedUserRequest request, CancellationToken cancellationToken);
    Task<ManagementResult> UpdateAsync(Guid actor, Guid id, ManagedUserRequest request, CancellationToken cancellationToken);
    Task<ManagementResult> DeactivateAsync(Guid actor, Guid id, DeactivateUserRequest request, CancellationToken cancellationToken);
    Task<ManagementResult> ResetAsync(Guid actor, Guid id, ResetUserPasswordRequest request, CancellationToken cancellationToken);
    Task<(ManagementResult Result, PasswordChangeResponse? Response)> ChangeOwnPasswordAsync(Guid id, ChangePasswordRequest request, CancellationToken cancellationToken);
}
