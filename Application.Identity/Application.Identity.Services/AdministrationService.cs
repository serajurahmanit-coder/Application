using Application.Identity.Contracts;
using Application.Identity.Repositories;

namespace Application.Identity.Services;

public sealed class AdministrationService(IAdministrationRepository administration, TimeProvider timeProvider) : IAdministrationService
{
    public Task<AdminSummary> GetSummaryAsync(CancellationToken cancellationToken) =>
        administration.GetSummaryAsync(timeProvider.GetUtcNow(), cancellationToken);

    public Task<PagedResult<AdminUser>> GetUsersAsync(AdminUserQuery query, CancellationToken cancellationToken) =>
        administration.GetUsersAsync(query, timeProvider.GetUtcNow(), cancellationToken);

    public Task<PagedResult<AdminActivity>> GetActivityAsync(AdminPageQuery query, CancellationToken cancellationToken) =>
        administration.GetActivityAsync(query, cancellationToken);
}
