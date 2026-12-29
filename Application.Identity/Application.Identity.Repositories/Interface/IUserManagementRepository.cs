using Application.Identity.Contracts;
using Application.Identity.Models;

namespace Application.Identity.Repositories;

public interface IUserManagementRepository
{
    Task<ManagementResult> SaveAsync(Guid actor, Guid target, ManagedUserRequest? user, string? passwordHash,
        string operation, int expectedVersion, DateTimeOffset now, CancellationToken cancellationToken, string? loginUserId = null);
    Task<bool> ChangePasswordAsync(IdentityUser user, string newHash, DateTimeOffset now, CancellationToken cancellationToken);
}
