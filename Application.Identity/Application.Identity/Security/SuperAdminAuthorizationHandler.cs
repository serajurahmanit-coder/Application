using Application.Identity.Interfaces;
using Application.Identity.Models;
using Microsoft.AspNetCore.Authorization;

namespace Application.Identity.Security;

public sealed class SuperAdminRequirement : IAuthorizationRequirement;

public sealed class SuperAdminAuthorizationHandler(IAuthenticationService authentication) : AuthorizationHandler<SuperAdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, SuperAdminRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true || !Guid.TryParse(context.User.FindFirst("sub")?.Value, out var id)) return;
        var cancellationToken = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        var profile = await authentication.GetProfileAsync(id, cancellationToken);
        if (profile?.Roles?.Contains(RolePermissions.SuperAdmin, StringComparer.Ordinal) == true) context.Succeed(requirement);
    }
}
