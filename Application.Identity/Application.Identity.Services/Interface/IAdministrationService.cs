using Application.Identity.Contracts;

namespace Application.Identity.Services;

public interface IAdministrationService
{
    Task<AdminSummary> GetSummaryAsync(CancellationToken cancellationToken);
    Task<PagedResult<AdminUser>> GetUsersAsync(AdminUserQuery query, CancellationToken cancellationToken);
    Task<PagedResult<AdminActivity>> GetActivityAsync(AdminPageQuery query, CancellationToken cancellationToken);
}
