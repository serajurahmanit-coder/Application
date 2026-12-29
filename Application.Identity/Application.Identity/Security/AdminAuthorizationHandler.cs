using Application.Identity.Interfaces;
using Application.Identity.Models;
using Microsoft.AspNetCore.Authorization;

namespace Application.Identity.Security;

public sealed class AdminRequirement : IAuthorizationRequirement;

public sealed class AdminAuthorizationHandler(IAuthenticationService authentication) : AuthorizationHandler<AdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true || !Guid.TryParse(context.User.FindFirst("sub")?.Value, out var id)) return;
        var cancellationToken = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        var profile = await authentication.GetProfileAsync(id, cancellationToken);
        // Read current database roles, never client-supplied profile data or stale role claims.
        if (RolePermissions.CanManageUsers(profile?.Roles)) context.Succeed(requirement);
    }
}
