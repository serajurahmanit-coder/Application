using Application.Identity.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace Application.Identity.Security;

public sealed class AdminActivityMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IAdministrationRepository administration, TimeProvider timeProvider)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == "Admin") == true
            && context.User.Identity?.IsAuthenticated == true && Guid.TryParse(context.User.FindFirst("sub")?.Value, out var actor))
        {
            // Persist before response headers go out, including denied attempts; never store query strings or request bodies.
            var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText
                ?? throw new InvalidOperationException("An admin endpoint must have a route template for auditing.");
            context.Response.OnStarting(async () =>
            {
                context.Response.Headers.CacheControl = "no-store";
                await administration.RecordRequestAsync(actor, context.Request.Method, route,
                    context.Response.StatusCode, timeProvider.GetUtcNow(), CancellationToken.None);
            });
        }
        await next(context);
    }
}
