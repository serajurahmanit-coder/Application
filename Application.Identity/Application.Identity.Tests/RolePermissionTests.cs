using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Application.Identity.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Application.Identity.Tests;

public sealed class RolePermissionTests : IAsyncLifetime
{
    private readonly SqlDatabaseFixture database = new();
    public Task InitializeAsync() => database.InitializeAsync();
    public Task DisposeAsync() => database.DisposeAsync();

    private sealed class Factory(SqlDatabaseFixture database) : WebApplicationFactory<AuthController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = database.ConnectionString,
                ["Jwt:Issuer"] = "role-tests", ["Jwt:Audience"] = "role-tests",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:AccessTokenMinutes"] = "5", ["DevelopmentMobileOtp:Enabled"] = "true"
            }));
        }
        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
    }

    private static async Task<TokenResponse> Login(HttpClient client, string userId)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.AccessToken);
        return token;
    }

    private static ManagedUserRequest Details(string role) =>
        new("Role", null, "Member", $"role-{Guid.NewGuid():N}@example.com", "+919876543210", role, true);

    [Theory]
    [InlineData("Super Admin", "FullAccess")]
    [InlineData("Admin", "ManageUsers")]
    [InlineData("Manager", "ManageCustomers")]
    [InlineData("Support", "HandleTickets")]
    [InlineData("Accountant", "PaymentsReports")]
    [InlineData("User", "GeneralUser")]
    public async Task ProfileReturnsCurrentFixedPermissionAndSuperAdminCanAssignEachRole(string role, string permission)
    {
        var actor = await database.CreateUserAsync(roleName: "Super Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        await Login(client, actor.UserId);
        using var created = await client.PostAsJsonAsync("/api/admin/users", new CreateManagedUserRequest(Details(role), SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var result = (await created.Content.ReadFromJsonAsync<ManagementResult>())!;
        Assert.Equal(new[] { role }, await database.GetRoleNamesAsync(result.UserId!.Value));
        using var member = factory.Client();
        await Login(member, result.LoginUserId!);
        var profile = (await member.GetFromJsonAsync<UserProfile>("/api/auth/me"))!;
        Assert.Equal(new[] { permission }, profile.Permissions);
        using var catalog = await member.GetAsync("/api/admin/roles");
        Assert.Equal(role == "Super Admin" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, catalog.StatusCode);
    }

    [Theory]
    [InlineData("Manager")]
    [InlineData("Support")]
    [InlineData("Accountant")]
    [InlineData("User")]
    public async Task NonAdministrativeRolesCannotManageUsers(string role)
    {
        var actor = await database.CreateUserAsync(roleName: role);
        using var factory = new Factory(database);
        using var client = factory.Client();
        await Login(client, actor.UserId);
        using var users = await client.GetAsync("/api/admin/users");
        using var created = await client.PostAsJsonAsync("/api/admin/users", new CreateManagedUserRequest(Details("User"), SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);
    }

    [Fact]
    public async Task AdminCannotAssignModifyOrResetSuperAdminEvenWithForgedRoleRequests()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var superAdmin = await database.CreateUserAsync(roleName: "Super Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        await Login(client, admin.UserId);
        using var create = await client.PostAsJsonAsync("/api/admin/users", new CreateManagedUserRequest(Details("Super Admin"), SqlDatabaseFixture.Password));
        using var update = await client.PutAsJsonAsync($"/api/admin/users/{superAdmin.Id}", Details("User"));
        using var reset = await client.PostAsJsonAsync($"/api/admin/users/{superAdmin.Id}/password", new ResetUserPasswordRequest("Different-private-password!84"));
        using var deactivate = await client.PostAsJsonAsync($"/api/admin/users/{superAdmin.Id}/deactivate", new DeactivateUserRequest(0));
        foreach (var response in new[] { create, update, reset, deactivate }) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(new[] { "Super Admin" }, await database.GetRoleNamesAsync(superAdmin.Id));
        var saved = (await database.Repository().FindByIdAsync(superAdmin.Id, CancellationToken.None))!;
        Assert.True(saved.IsActive);
        Assert.Equal(0, saved.TokenVersion);
    }

    [Fact]
    public async Task LastSuperAdminIsProtectedAndRoleCatalogContainsExactlySixMappings()
    {
        var actor = await database.CreateUserAsync(roleName: "Super Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        await Login(client, actor.UserId);
        var catalog = (await client.GetFromJsonAsync<RolePermission[]>("/api/admin/roles"))!;
        Assert.Equal(RolePermissions.Catalog, catalog);
        using var deactivate = await client.PostAsJsonAsync($"/api/admin/users/{actor.Id}/deactivate", new DeactivateUserRequest(0));
        using var demote = await client.PutAsJsonAsync($"/api/admin/users/{actor.Id}", Details("Admin"));
        Assert.Equal(HttpStatusCode.Conflict, deactivate.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        Assert.Equal(new[] { "Super Admin" }, await database.GetRoleNamesAsync(actor.Id));
    }

    [Fact]
    public async Task MigrationUpgradesExistingAdminOnceAndInvalidatesItsSessions()
    {
        var existing = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        var tokens = await Login(client, existing.UserId);
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "011_RolesAndPermissions.sql"));
        await database.ExecuteAsync("DELETE dbo.IdentityRoleMigrations WHERE Version = 11;", existing.Id);
        await database.ExecuteAsync(sql, existing.Id);
        Assert.Equal(new[] { "Super Admin" }, await database.GetRoleNamesAsync(existing.Id));
        Assert.Equal(1, (await database.Repository().FindByIdAsync(existing.Id, CancellationToken.None))!.TokenVersion);
        using var stale = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand("SELECT r.Name, p.Code, p.Description FROM dbo.RolePermissions rp JOIN dbo.Roles r ON r.Id = rp.RoleId JOIN dbo.Permissions p ON p.Id = rp.PermissionId", connection);
        var mappings = new List<RolePermission>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) mappings.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }
        Assert.Equal(RolePermissions.Catalog.OrderBy(item => item.Role, StringComparer.Ordinal), mappings.OrderBy(item => item.Role, StringComparer.Ordinal));
        var later = await database.CreateUserAsync(roleName: "Admin");
        await database.ExecuteAsync(sql, existing.Id);
        Assert.Equal(new[] { "Admin" }, await database.GetRoleNamesAsync(later.Id));
        Assert.Equal(1, (await database.Repository().FindByIdAsync(existing.Id, CancellationToken.None))!.TokenVersion);
    }
}
