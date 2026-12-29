using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Application.Authentication;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Application.Identity.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Application.Identity.Tests;

public sealed class AdministrationTests(SqlDatabaseFixture database) : IClassFixture<SqlDatabaseFixture>
{
    private sealed class TestRemoteAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("10.12.34.56");
                await continuation();
            });
            next(app);
        };
    }

    private sealed class Factory(string connection) : WebApplicationFactory<AuthController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, TestRemoteAddress>());
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = connection,
                ["Jwt:Issuer"] = "admin-tests", ["Jwt:Audience"] = "admin-tests",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:AccessTokenMinutes"] = "5",
                ["DevelopmentMobileOtp:Enabled"] = "true"
            }));
        }

        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
    }

    private static async Task<TokenResponse> LoginAsync(HttpClient client, string userId)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        return tokens;
    }

    [Fact]
    public async Task AdminSeesSummaryUsersAndDurableActivityWithoutSecrets()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var general = await database.CreateUserAsync();
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        var tokens = await LoginAsync(client, admin.UserId);
        var profile = (await client.GetFromJsonAsync<UserProfile>("/api/auth/me"))!;
        Assert.Equal(new[] { "Admin" }, profile.Roles);
        using var summaryResponse = await client.GetAsync("/api/admin/summary");
        Assert.True(summaryResponse.Headers.CacheControl?.NoStore);
        var summary = (await summaryResponse.Content.ReadFromJsonAsync<AdminSummary>())!;
        Assert.True(summary.TotalAccounts >= 2);
        Assert.Equal(summary.TotalAccounts, summary.AdminAccounts + summary.GeneralAccounts);
        Assert.True(summary.AdminAccounts >= 1);
        var users = (await client.GetFromJsonAsync<PagedResult<AdminUser>>("/api/admin/users?pageSize=100"))!;
        Assert.Contains(users.Items, item => item.Id == general.Id && item.Roles.SequenceEqual(new[] { "User" }));
        Assert.Contains(users.Items, item => item.Id == admin.Id && item.Roles.Contains("Admin"));
        var activity = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>("/api/admin/activity?pageSize=100"))!;
        Assert.Contains(activity.Items, item => item.ActorId == admin.Id && item.Action == "LoginSucceeded" && item.StatusCode == 200);
        Assert.Contains(activity.Items, item => item.ActorId == admin.Id && item.Endpoint == "api/admin/users" && item.Method == "GET"
            && item.IpAddress == "10.12.34.56" && item.Outcome == "Success" && item.ApplicationHost == "localhost"
            && item.CorrelationId != null);
        Assert.Equal(activity.Items.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id), activity.Items);
        using var raw = await client.GetAsync("/api/admin/users");
        var body = await raw.Content.ReadAsStringAsync();
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", body, StringComparison.OrdinalIgnoreCase);
        using var activityRaw = await client.GetAsync("/api/admin/activity");
        var auditBody = await activityRaw.Content.ReadAsStringAsync();
        Assert.DoesNotContain(tokens.AccessToken, auditBody);
        Assert.DoesNotContain(tokens.RefreshToken, auditBody);
        Assert.DoesNotContain(SqlDatabaseFixture.Password, auditBody);
    }

    [Fact]
    public async Task RepositoryAuditWithoutHttpContextLeavesConnectionMetadataNull()
    {
        var user = await database.CreateUserAsync();
        await database.Repository().RecordFailureAsync(user.Id, DateTimeOffset.UtcNow, CancellationToken.None);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:IdentityDatabase"] = database.ConnectionString
        }).Build();
        var repository = new SqlAdministrationRepository(new SqlConnectionFactory(configuration));
        var activity = await repository.GetActivityAsync(new AdminPageQuery { UserId = user.Id }, CancellationToken.None);
        var entry = Assert.Single(activity.Items);
        Assert.Null(entry.DeviceType);
        Assert.Null(entry.IpAddress);
        Assert.Null(entry.ApplicationHost);
        Assert.Null(entry.Location);
        Assert.Null(entry.CorrelationId);
        Assert.Equal("Failure", entry.Outcome);
        Assert.Equal("IncorrectPassword", entry.Reason);
    }

    [Fact]
    public async Task AnonymousAndGeneralUsersCannotReadAdminDataEvenWithSignedAdminRoleClaim()
    {
        var user = await database.CreateUserAsync();
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        foreach (var endpoint in new[] { "summary", "users", "activity" })
        {
            using var anonymous = await client.GetAsync($"/api/admin/{endpoint}");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }
        await LoginAsync(client, user.UserId);
        foreach (var endpoint in new[] { "summary", "users", "activity" })
        {
            using var denied = await client.GetAsync($"/api/admin/{endpoint}");
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        var jwt = factory.Services.GetRequiredService<JwtSettings>();
        var signed = new JwtSecurityToken(jwt.Issuer, jwt.Audience,
            [new Claim("sub", user.Id.ToString()), new Claim("role", "Admin")],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new(jwt.GetSecurityKey(), SecurityAlgorithms.HmacSha512));
        client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(signed));
        using var forgedRole = await client.GetAsync("/api/admin/users");
        Assert.Equal(HttpStatusCode.Forbidden, forgedRole.StatusCode);
        using var scope = factory.Services.CreateScope();
        var activity = await scope.ServiceProvider.GetRequiredService<SqlAdministrationRepository>()
            .GetActivityAsync(new AdminPageQuery { PageSize = 100 }, CancellationToken.None);
        Assert.Contains(activity.Items, item => item.ActorId == user.Id && item.StatusCode == 403 && item.Action == "AdminAccess");
    }

    [Fact]
    public async Task RoleRemovalAndDisabledAccountsTakeEffectWithExistingToken()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        await LoginAsync(client, admin.UserId);
        using (var allowed = await client.GetAsync("/api/admin/summary")) Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await database.ExecuteAsync("DELETE ur FROM dbo.UserRoles ur INNER JOIN dbo.Roles r ON r.Id = ur.RoleId WHERE ur.UserId = @Id AND r.Name = N'Admin';", admin.Id);
        using (var denied = await client.GetAsync("/api/admin/users")) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await database.ExecuteAsync("INSERT dbo.UserRoles (UserId, RoleId) SELECT @Id, Id FROM dbo.Roles WHERE Name = N'Admin'; UPDATE dbo.Users SET IsActive = 0 WHERE Id = @Id;", admin.Id);
        using var inactive = await client.GetAsync("/api/admin/activity");
        Assert.Equal(HttpStatusCode.Forbidden, inactive.StatusCode);
    }

    [Fact]
    public async Task SignupCannotChooseAdminRoleAndRemainsGeneralAfterVerification()
    {
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        var email = $"general-{Guid.NewGuid():N}@example.com";
        using var signup = await client.PostAsJsonAsync("/api/auth/signup", new
        {
            email, mobileNumber = "+919876543210", password = SqlDatabaseFixture.Password,
            confirmPassword = SqlDatabaseFixture.Password, firstName = "Alice", lastName = "Smith", roleName = "Admin", roles = new[] { "Admin" }, isAdmin = true
        });
        Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        var challenge = (await signup.Content.ReadFromJsonAsync<SignupResponse>())!;
        using var verify = await client.PostAsJsonAsync("/api/auth/verify-mobile", new VerifyEmailRequest(email, challenge.DevelopmentCode!));
        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        await LoginAsync(client, email);
        var profile = (await client.GetFromJsonAsync<UserProfile>("/api/auth/me"))!;
        Assert.Equal(new[] { "User" }, profile.Roles);
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(profile.Id));
        using var forbidden = await client.GetAsync("/api/admin/summary");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task UserActivityIncludesGeneralUserSessionsAndTargetedChangesWithFilteredPaging()
    {
        var user = await database.CreateUserAsync();
        var other = await database.CreateUserAsync();
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.99");
        using (var anonymous = await client.GetAsync($"/api/admin/activity?userId={user.Id}"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var unknownEmail = $"unknown-{Guid.NewGuid():N}@example.com";
        using (var unknown = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(unknownEmail, "wrong")))
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        using (var rejected = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, "wrong")))
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        var tokens = await LoginAsync(client, user.UserId);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var rotated = (await refresh.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (iPhone) Version/17.0 Mobile Safari/605.1");
        using (var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(rotated.RefreshToken)))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using (var replay = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(rotated.RefreshToken)))
            Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        await LoginAsync(client, other.UserId);
        using (var denied = await client.GetAsync($"/api/admin/activity?userId={user.Id}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await database.ExecuteAsync("INSERT dbo.AdminActivity (ActorId, TargetUserId, Action, StatusCode, OccurredAt) VALUES (NEWID(), @Id, N'PasswordReset', 200, SYSDATETIMEOFFSET());", user.Id);
        await LoginAsync(client, admin.UserId);
        var result = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>($"/api/admin/activity?userId={user.Id}&pageSize=100"))!;
        Assert.Equal(5, result.TotalCount);
        Assert.Equal(5, result.Items.Count);
        Assert.All(result.Items, item => Assert.True(item.ActorId == user.Id || item.TargetUserId == user.Id));
        Assert.DoesNotContain(result.Items, item => item.ActorId == other.Id || item.ActorId == admin.Id);
        foreach (var action in new[] { "LoginRejected", "LoginSucceeded", "TokenRefreshed", "Logout", "PasswordReset" })
            Assert.Single(result.Items, item => item.Action == action);
        var login = Assert.Single(result.Items, item => item.Action == "LoginSucceeded");
        var rejectedLogin = Assert.Single(result.Items, item => item.Action == "LoginRejected");
        var refreshEvent = Assert.Single(result.Items, item => item.Action == "TokenRefreshed");
        var logoutEvent = Assert.Single(result.Items, item => item.Action == "Logout");
        Assert.NotNull(login.SessionId);
        Assert.Equal(login.SessionId, refreshEvent.SessionId);
        Assert.Equal(login.SessionId, logoutEvent.SessionId);
        Assert.Null(rejectedLogin.SessionId);
        Assert.Equal("IncorrectPassword", rejectedLogin.Reason);
        Assert.Equal("Failure", rejectedLogin.Outcome);
        Assert.Equal("Success", login.Outcome);
        Assert.Equal("Desktop", login.DeviceType);
        Assert.Equal("Chrome", login.Browser);
        Assert.Equal("Windows", login.OperatingSystem);
        Assert.Equal("localhost", login.ApplicationHost);
        Assert.Equal("10.12.34.56", login.IpAddress);
        Assert.Equal("Local/private", login.Location);
        Assert.Equal(login.IpAddress, refreshEvent.IpAddress);
        Assert.Equal("Mobile", logoutEvent.DeviceType);
        Assert.Equal("Safari", logoutEvent.Browser);
        Assert.Equal("iOS", logoutEvent.OperatingSystem);
        Assert.NotNull(login.CorrelationId);
        Assert.InRange(login.CorrelationId!.Length, 1, 100);
        var targeted = Assert.Single(result.Items, item => item.Action == "PasswordReset");
        Assert.Null(targeted.DeviceType);
        Assert.Null(targeted.SessionId);
        Assert.NotEqual(user.Id, targeted.ActorId);
        Assert.Equal(user.Id, targeted.TargetUserId);
        Assert.Equal(result.Items.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id), result.Items);
        for (var page = 1; page <= 3; page++)
        {
            var paged = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>($"/api/admin/activity?userId={user.Id}&pageSize=2&page={page}"))!;
            Assert.Equal(5, paged.TotalCount);
            Assert.Equal(result.Items.Skip((page - 1) * 2).Take(2).Select(item => item.Id), paged.Items.Select(item => item.Id));
        }
        var empty = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>($"/api/admin/activity?userId={Guid.NewGuid()}"))!;
        Assert.Equal(0, empty.TotalCount);
        Assert.Empty(empty.Items);
        using var invalid = await client.GetAsync("/api/admin/activity?userId=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var json = System.Text.Json.JsonSerializer.Serialize(result);
        Assert.DoesNotContain(tokens.AccessToken, json);
        Assert.DoesNotContain(tokens.RefreshToken, json);
        Assert.DoesNotContain(rotated.RefreshToken, json);
        Assert.DoesNotContain(unknownEmail, json);
        Assert.DoesNotContain(SqlDatabaseFixture.Password, json);
    }

    [Fact]
    public async Task PaginationIsBoundedAndAdminRefreshLogoutAreAuditedExactlyOnce()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        await database.CreateUserAsync();
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        using (var wrongPassword = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(admin.UserId, "wrong")))
            Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        var first = await LoginAsync(client, admin.UserId);
        foreach (var invalid in new[] { "page=0", "pageSize=101", "pageSize=-1", "page=100001" })
        {
            using var bad = await client.GetAsync($"/api/admin/activity?{invalid}");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        var firstPage = (await client.GetFromJsonAsync<PagedResult<AdminUser>>("/api/admin/users?page=1&pageSize=1"))!;
        var secondPage = (await client.GetFromJsonAsync<PagedResult<AdminUser>>("/api/admin/users?page=2&pageSize=1"))!;
        Assert.Single(firstPage.Items);
        Assert.Single(secondPage.Items);
        Assert.NotEqual(firstPage.Items[0].Id, secondPage.Items[0].Id);
        var empty = (await client.GetFromJsonAsync<PagedResult<AdminUser>>("/api/admin/users?page=100000&pageSize=100"))!;
        Assert.Empty(empty.Items);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", admin.Id);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var rotated = (await refresh.Content.ReadFromJsonAsync<TokenResponse>())!;
        using (var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(rotated.RefreshToken))) Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using (var replay = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(rotated.RefreshToken))) Assert.Equal(HttpStatusCode.NoContent, replay.StatusCode);
        using var scope = factory.Services.CreateScope();
        var activity = await scope.ServiceProvider.GetRequiredService<SqlAdministrationRepository>()
            .GetActivityAsync(new AdminPageQuery { PageSize = 100 }, CancellationToken.None);
        Assert.Single(activity.Items, item => item.ActorId == admin.Id && item.Action == "LoginRejected" && item.StatusCode == 401);
        Assert.Single(activity.Items, item => item.ActorId == admin.Id && item.Action == "TokenRefreshed");
        Assert.Single(activity.Items, item => item.ActorId == admin.Id && item.Action == "Logout");
        Assert.Contains(activity.Items, item => item.ActorId == admin.Id && item.StatusCode == 400 && item.Endpoint == "api/admin/activity");
        Assert.All(activity.Items.Where(item => item.Endpoint is not null), item => Assert.DoesNotContain('?', item.Endpoint!));
    }
}
