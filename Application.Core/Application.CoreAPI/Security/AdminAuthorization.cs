using System.Text.Json;
using Microsoft.AspNetCore.Authorization;

namespace Application.CoreAPI.Security;

public static class CoreAuthorization
{
    public const string AdminPolicy = "CoreSuperAdmin";
    public const string CustomersPolicy = "CoreCustomers";
    public const string TicketsPolicy = "CoreTickets";
    public const string ResolveTicketsPolicy = "CoreResolveTickets";
    public const string ReportsPolicy = "CoreReports";
    public const string UserPolicy = "CoreUser";
}

public sealed class AdminRequirement(params string[] roles) : IAuthorizationRequirement
{
    public string[] Roles { get; } = roles;
}

/// <summary>
/// Roles are owned by Identity and are not in the JWT. The handler asks Identity for the account's current roles,
/// so a revoked role takes effect on the next request.
/// </summary>
public sealed class AdminAuthorizationHandler(IHttpClientFactory clients, ILogger<AdminAuthorizationHandler> logger)
    : AuthorizationHandler<AdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true || context.Resource is not HttpContext http) return;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Authorization", http.Request.Headers.Authorization.ToString());
        try
        {
            using var response = await clients.CreateClient("IdentityAccount").SendAsync(request, http.RequestAborted);
            if (!response.IsSuccessStatusCode) return;
            using var profile = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(http.RequestAborted), cancellationToken: http.RequestAborted);
            if (profile.RootElement.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
                && roles.EnumerateArray().Any(role => role.ValueKind == JsonValueKind.String && requirement.Roles.Contains(role.GetString(), StringComparer.Ordinal)))
                context.Succeed(requirement);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
        {
            logger.LogError(exception, "Identity role lookup failed; access denied.");
        }
    }
}
