using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Application.CoreAPI.Security;

public sealed class IdentityAccountFilter(IHttpClientFactory clients, ILogger<IdentityAccountFilter> logger)
    : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()
            || context.HttpContext.User.Identity?.IsAuthenticated != true) return;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Authorization", context.HttpContext.Request.Headers.Authorization.ToString());
        try
        {
            using var response = await clients.CreateClient("IdentityAccount").SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, context.HttpContext.RequestAborted);
            if (response.StatusCode == HttpStatusCode.OK) return;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                logger.LogWarning("Core access rejected: Identity account or token version is no longer valid.");
                context.Result = new UnauthorizedObjectResult(new ProblemDetails
                {
                    Status = 401, Title = "Your session has ended. Please sign in again."
                });
                return;
            }
            logger.LogError("Identity account validation returned HTTP {StatusCode}.", (int)response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "Identity account validation is unavailable.");
        }
        catch (OperationCanceledException exception) when (!context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(exception, "Identity account validation timed out.");
        }
        context.Result = new ObjectResult(new ProblemDetails
        {
            Status = 503, Title = "Account validation is temporarily unavailable. Please try again."
        }) { StatusCode = 503 };
    }
}
