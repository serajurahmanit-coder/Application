using Application.Identity.Interfaces;
using Application.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Application.Identity.Security;

public sealed class CurrentAccountFilter(IUserRepository users, IDevelopmentMobileOtp mobileOtp, TimeProvider timeProvider)
    : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()
            || context.HttpContext.User.Identity?.IsAuthenticated != true) return;
        var principal = context.HttpContext.User;
        if (!Guid.TryParse(principal.FindFirst("sub")?.Value, out var id))
        {
            context.Result = new UnauthorizedResult();
            return;
        }
        var user = await users.FindByIdAsync(id, context.HttpContext.RequestAborted);
        var claim = principal.FindFirst("ver")?.Value;
        var version = claim is null ? 0 : int.TryParse(claim, out var parsed) ? parsed : -1;
        if (user is not { IsActive: true, EmailVerificationPending: false, MobileVerificationPending: false }
            || user.TokenVersion != version || user.LockoutEnd > timeProvider.GetUtcNow()
            || (user.IsDevelopmentMobileAccount && !mobileOtp.Enabled))
        {
            context.Result = new UnauthorizedObjectResult(new ProblemDetails
            {
                Status = 401, Title = "Your account or credentials changed. Please sign in again."
            });
        }
    }
}
