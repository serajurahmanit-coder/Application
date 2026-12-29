using Application.Identity.Contracts;

namespace Application.Identity.Repositories;

public interface IAdministrationRepository
{
    Task<IReadOnlyList<string>> GetRolesAsync(Guid id, CancellationToken cancellationToken);
    Task<AdminSummary> GetSummaryAsync(DateTimeOffset now, CancellationToken cancellationToken);
    Task<PagedResult<AdminUser>> GetUsersAsync(AdminUserQuery page, DateTimeOffset now, CancellationToken cancellationToken);
    Task<PagedResult<AdminActivity>> GetActivityAsync(AdminPageQuery page, CancellationToken cancellationToken);
    Task RecordRequestAsync(Guid actor, string method, string endpoint, int statusCode, DateTimeOffset now, CancellationToken cancellationToken);
}
