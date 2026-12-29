using Application.Identity.Contracts;
using Application.Identity.Models;
using Application.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Application.Identity.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Policy = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminController(IAdministrationService administration, IUserManagementService management) : ControllerBase
{
    [HttpGet("roles")]
    [Authorize(Policy = "SuperAdmin")]
    public IReadOnlyList<RolePermission> Roles() => RolePermissions.Catalog;

    [HttpGet("summary")]
    public Task<AdminSummary> Summary(CancellationToken cancellationToken) =>
        administration.GetSummaryAsync(cancellationToken);

    [HttpGet("users")]
    public Task<PagedResult<AdminUser>> Users([FromQuery] AdminUserQuery query, CancellationToken cancellationToken) =>
        administration.GetUsersAsync(query, cancellationToken);

    [HttpGet("activity")]
    public Task<PagedResult<AdminActivity>> Activity([FromQuery] AdminPageQuery query, CancellationToken cancellationToken) =>
        administration.GetActivityAsync(query, cancellationToken);

    [HttpPost("users")]
    public async Task<IActionResult> Create(CreateManagedUserRequest request, CancellationToken cancellationToken) =>
        Result(await management.CreateAsync(Guid.Parse(User.FindFirst("sub")!.Value), request, cancellationToken));

    [HttpPut("users/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ManagedUserRequest request, CancellationToken cancellationToken) =>
        Result(await management.UpdateAsync(Guid.Parse(User.FindFirst("sub")!.Value), id, request, cancellationToken));

    [HttpPost("users/{id:guid}/password")]
    public async Task<IActionResult> ResetPassword(Guid id, ResetUserPasswordRequest request, CancellationToken cancellationToken) =>
        Result(await management.ResetAsync(Guid.Parse(User.FindFirst("sub")!.Value), id, request, cancellationToken));

    [HttpPost("users/{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, DeactivateUserRequest request, CancellationToken cancellationToken) =>
        Result(await management.DeactivateAsync(Guid.Parse(User.FindFirst("sub")!.Value), id, request, cancellationToken));

    private IActionResult Result(ManagementResult result) => result.Status switch
    {
        ManagementStatus.Success => Ok(new { result.UserId, result.Message, result.LoginUserId }),
        ManagementStatus.NotFound => Problem(statusCode: 404, title: result.Message),
        ManagementStatus.Forbidden => Problem(statusCode: 403, title: result.Message),
        _ => Problem(statusCode: 409, title: result.Message)
    };
}
