using System.Data;
using System.Data.SqlTypes;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Application.Identity.Tests;

public sealed class AdminUserDirectoryTests(SqlDatabaseFixture database) : IClassFixture<SqlDatabaseFixture>
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Factory(string connection, DateTimeOffset now) : WebApplicationFactory<AuthController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = connection,
                ["Jwt:Issuer"] = "directory-tests", ["Jwt:Audience"] = "directory-tests",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:AccessTokenMinutes"] = "5", ["DevelopmentMobileOtp:Enabled"] = "true"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new Clock(now));
            });
        }

        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
    }

    private async Task LoginAsync(HttpClient client)
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(admin.UserId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
    }

    private async Task<AdminUser> SeedAsync(string userId, string? first = null, string? middle = null, string? last = null,
        string? email = null, string? mobile = null, bool active = true, bool emailVerified = false,
        bool mobileVerified = false, bool mobileTest = false, bool managed = false, DateTimeOffset? lockedUntil = null,
        string role = "User")
    {
        var user = await database.CreateUserAsync(active, role);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand("""
            UPDATE dbo.Users SET UserId = @UserId, NormalizedUserId = UPPER(@UserId), FirstName = @First,
                MiddleName = @Middle, LastName = @Last, Email = @Email, NormalizedEmail = UPPER(@Email),
                MobileNumber = @Mobile, EmailConfirmedAt = @EmailConfirmed, MobileConfirmedAt = @MobileConfirmed,
                IsDevelopmentMobileAccount = @MobileTest, IsManagedAccount = @Managed, LockoutEnd = @Lockout WHERE Id = @Id;
            """, connection);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = user.Id;
        foreach (var (name, value) in new[] { ("@UserId", userId), ("@First", first), ("@Middle", middle), ("@Last", last), ("@Email", email), ("@Mobile", mobile) })
            command.Parameters.Add(name, SqlDbType.NVarChar, 256).Value = (object?)value ?? DBNull.Value;
        command.Parameters.Add("@EmailConfirmed", SqlDbType.DateTimeOffset).Value = emailVerified ? DateTimeOffset.UtcNow : DBNull.Value;
        command.Parameters.Add("@MobileConfirmed", SqlDbType.DateTimeOffset).Value = mobileVerified ? DateTimeOffset.UtcNow : DBNull.Value;
        command.Parameters.Add("@MobileTest", SqlDbType.Bit).Value = mobileTest;
        command.Parameters.Add("@Managed", SqlDbType.Bit).Value = managed;
        command.Parameters.Add("@Lockout", SqlDbType.DateTimeOffset).Value = (object?)lockedUntil ?? DBNull.Value;
        await command.ExecuteNonQueryAsync();
        return new(user.Id, userId, email, mobile, active, emailVerified, mobileVerified, mobileTest,
            !managed && (mobileTest ? !mobileVerified : email is not null && !emailVerified), lockedUntil, [role], managed,
            FirstName: first, MiddleName: middle, LastName: last);
    }

    private static string Name(AdminUser user) => string.Join(' ', new[] { user.FirstName, user.MiddleName, user.LastName }.Where(value => !string.IsNullOrEmpty(value))) is { Length: > 0 } name ? name : user.UserId;
    private static string Status(AdminUser user, DateTimeOffset now) => !user.IsActive ? "Disabled" : user.LockoutEnd > now ? "Locked" : user.VerificationPending ? "Verification pending" : "Active";
    private static string Verification(AdminUser user) => user.IsManagedAccount ? "Admin-managed (contact unverified unless shown verified)"
        : user.IsDevelopmentMobileAccount ? user.MobileVerified ? "Mobile test only" : "Mobile test pending"
        : user.EmailVerified ? "Email verified" : user.VerificationPending ? "Email pending" : "Legacy account";

    private static async Task<PagedResult<AdminUser>> QueryAsync(HttpClient client, string search, string extra = "") =>
        (await client.GetFromJsonAsync<PagedResult<AdminUser>>($"/api/admin/users?search={Uri.EscapeDataString(search)}{extra}"))!;

    [Fact]
    public async Task EveryVisibleFieldAndExactLabelIsSearchableWithoutActionsOrHiddenState()
    {
        var now = DateTimeOffset.UtcNow.AddMinutes(-2);
        var prefix = Guid.NewGuid().ToString("N")[..8];
        var named = await SeedAsync($"{prefix}-identifier", "Zephyr", "Quill", "Nimbus", $"{prefix}-postal@example.com", "+919876540123", emailVerified: true);
        var legacy = await SeedAsync($"{prefix}-legacy");
        await database.ExecuteAsync("DELETE dbo.UserRoles WHERE UserId = @Id;", legacy.Id);
        legacy = legacy with { Roles = [] };
        var managed = await SeedAsync($"{prefix}-managed", managed: true, email: $"{prefix}-managed@example.com", mobileTest: true);
        var mobileOnly = await SeedAsync($"{prefix}-mobile", mobileTest: true, mobileVerified: true);
        var mobilePending = await SeedAsync($"{prefix}-mobilepending", mobileTest: true);
        var emailPending = await SeedAsync($"{prefix}-emailpending", email: $"{prefix}-pending@example.com");
        var disabled = await SeedAsync($"{prefix}-disabled", active: false, lockedUntil: now.AddMinutes(1), email: $"{prefix}-disabled@example.com");
        var locked = await SeedAsync($"{prefix}-locked", lockedUntil: now.AddMinutes(1), email: $"{prefix}-locked@example.com");
        var expired = await SeedAsync($"{prefix}-expired", lockedUntil: now, role: "Admin");
        using var factory = new Factory(database.ConnectionString, now);
        using var client = factory.Client();
        await LoginAsync(client);
        foreach (var term in new[] { "IDENTIFIER", "zEpHyR", "QUILL", "nimbus", "Zephyr Quill Nimbus", $"{prefix}-postal@", "9876540123" })
        {
            var result = await QueryAsync(client, term, "&pageSize=100");
            Assert.Contains(result.Items, item => item.Id == named.Id);
            Assert.Equal(new[] { "User" }, result.Items.Single(item => item.Id == named.Id).Roles);
            if (term != "IDENTIFIER") Assert.Single(result.Items);
        }
        Assert.Empty(Assert.Single((await QueryAsync(client, legacy.UserId)).Items).Roles);
        var expected = new[] { named, legacy, managed, mobileOnly, mobilePending, emailPending, disabled, locked, expired };
        foreach (var term in new[] { "General user", "Admin", "No role", "Disabled", "Locked", "Verification pending", "Active",
            "Admin-managed (contact unverified unless shown verified)", "Mobile test only", "Mobile test pending", "Email verified",
            "Email pending", "Legacy account", "No email", "No mobile number", "No name" })
        {
            var result = await QueryAsync(client, term, "&pageSize=100");
            Assert.Equal(result.Items.Count, result.TotalCount);
            foreach (var user in expected)
            {
                var fields = new[] { user.UserId, user.FirstName, user.MiddleName, user.LastName, Name(user), user.Email ?? "No email",
                    user.MobileNumber ?? "No mobile number", user.Roles.Count == 0 ? "No role" : string.Join(", ", user.Roles), user.Roles.Contains("User") ? "General user" : null,
                    Status(user, now), Verification(user), user.FirstName is null && user.MiddleName is null && user.LastName is null ? "No name" : null };
                Assert.Equal(fields.Any(field => field?.Contains(term, StringComparison.OrdinalIgnoreCase) == true), result.Items.Any(item => item.Id == user.Id));
            }
        }
        foreach (var term in new[] { "Reset password", "Deactivate", "Edit", "View", "UserCreated", "PasswordHash" })
            Assert.Empty((await QueryAsync(client, term)).Items);
        Assert.DoesNotContain(managed.Id, (await QueryAsync(client, "Mobile test pending", "&pageSize=100")).Items.Select(user => user.Id));
        Assert.DoesNotContain(disabled.Id, (await QueryAsync(client, "Locked", "&pageSize=100")).Items.Select(user => user.Id));
        Assert.DoesNotContain(expired.Id, (await QueryAsync(client, "Locked", "&pageSize=100")).Items.Select(user => user.Id));
    }

    [Fact]
    public async Task AllSortsBothDirectionsOperateOnMatchedDatasetBeforeDefaultTwentyRowPaging()
    {
        var now = DateTimeOffset.UtcNow;
        var prefix = $"directory-{Guid.NewGuid():N}";
        var expected = new List<AdminUser>();
        for (var index = 0; index < 27; index++)
            expected.Add(await SeedAsync($"{prefix}-{index:D2}", index == 26 ? null : $"Name{(26 - index) / 2:D2}",
                email: index % 4 == 0 ? null : $"{prefix}-{26 - index:D2}@example.com",
                mobile: index % 5 == 0 ? null : $"+91{index:D10}", active: index % 7 != 0,
                emailVerified: index % 3 == 0, mobileVerified: index % 2 == 0, mobileTest: index % 4 == 0,
                managed: index % 6 == 0, lockedUntil: index % 5 == 0 ? now.AddMinutes(10) : null, role: index % 2 == 0 ? "Admin" : "User"));
        using var factory = new Factory(database.ConnectionString, now);
        using var client = factory.Client();
        await LoginAsync(client);
        foreach (var sort in new[] { "name", "contact", "role", "status", "verification" })
        foreach (var direction in new[] { "asc", "desc" })
        {
            string Key(AdminUser user) => sort switch
            {
                "name" => Name(user), "contact" => user.Email ?? "No email", "role" => string.Join(", ", user.Roles),
                "status" => Status(user, now), _ => Verification(user)
            };
            var ordered = direction == "asc" ? expected.OrderBy(Key, StringComparer.OrdinalIgnoreCase) : expected.OrderByDescending(Key, StringComparer.OrdinalIgnoreCase);
            if (sort == "contact") ordered = direction == "asc"
                ? ordered.ThenBy(user => user.MobileNumber ?? "No mobile number", StringComparer.OrdinalIgnoreCase)
                : ordered.ThenByDescending(user => user.MobileNumber ?? "No mobile number", StringComparer.OrdinalIgnoreCase);
            var ids = ordered.ThenBy(user => new SqlGuid(user.Id)).Select(user => user.Id).ToArray();
            var query = $"&sortBy={sort}&sortDirection={direction}";
            var first = await QueryAsync(client, prefix, query);
            var second = await QueryAsync(client, prefix, query + "&page=2");
            var empty = await QueryAsync(client, prefix, query + "&page=3");
            Assert.Equal(27, first.TotalCount);
            Assert.Equal(27, second.TotalCount);
            Assert.Equal(27, empty.TotalCount);
            Assert.Equal(20, first.PageSize);
            Assert.Equal(ids.Take(20), first.Items.Select(user => user.Id));
            Assert.Equal(ids.Skip(20), second.Items.Select(user => user.Id));
            Assert.Empty(empty.Items);
            Assert.Equal(first.Items.Select(user => user.Id), (await QueryAsync(client, prefix, query)).Items.Select(user => user.Id));
        }
        var defaults = await QueryAsync(client, prefix);
        var explicitDefaults = await QueryAsync(client, prefix, "&sortBy=name&sortDirection=asc");
        Assert.Equal(explicitDefaults.Items.Select(user => user.Id), defaults.Items.Select(user => user.Id));
        var missing = await QueryAsync(client, prefix + "-not-present");
        Assert.Equal(0, missing.TotalCount);
        Assert.Empty(missing.Items);
    }

    [Fact]
    public async Task SqlWildcardsAndInjectionLikeSearchAreLiteralSubstrings()
    {
        var prefix = Guid.NewGuid().ToString("N")[..8];
        var literal = await SeedAsync($"{prefix}-50%_[\\]", first: "O'Brien");
        await SeedAsync($"{prefix}-50abcd");
        var injection = await SeedAsync($"{prefix}-injection", first: "x' OR 1=1--");
        using var factory = new Factory(database.ConnectionString, DateTimeOffset.UtcNow);
        using var client = factory.Client();
        await LoginAsync(client);
        foreach (var term in new[] { "%", "_", "[", "\\", "]", "50%_[\\]", "O'Brien" })
        {
            var result = await QueryAsync(client, term, "&pageSize=100");
            Assert.Equal(1, result.TotalCount);
            Assert.Equal(literal.Id, Assert.Single(result.Items).Id);
        }
        var injected = await QueryAsync(client, "x' OR 1=1--");
        Assert.Equal(1, injected.TotalCount);
        Assert.Equal(injection.Id, Assert.Single(injected.Items).Id);
        var exact = await QueryAsync(client, " O'Brien ");
        Assert.Equal(0, exact.TotalCount);
        Assert.Empty(exact.Items);
    }

    [Fact]
    public async Task InvalidDirectoryQueriesReturnExplicitValidationErrorsWithoutChangingActivityContract()
    {
        using var factory = new Factory(database.ConnectionString, DateTimeOffset.UtcNow);
        using var client = factory.Client();
        await LoginAsync(client);
        foreach (var (query, field) in new[]
        {
            ("sortBy=actions", "SortBy"), ("sortBy=Name", "SortBy"), ("sortBy=name%3BDELETE", "SortBy"),
            ("sortBy=", "SortBy"), ("sortDirection=up", "SortDirection"), ("sortDirection=ASC", "SortDirection"),
            ("sortDirection=", "SortDirection"), ($"search={new string('a', 201)}", "Search"),
            ("page=0", "Page"), ("page=100001", "Page"), ("pageSize=0", "PageSize"), ("pageSize=101", "PageSize"), ("page=abc", "Page")
        })
        {
            using var response = await client.GetAsync($"/api/admin/users?{query}");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
            Assert.Equal(400, problem.Status);
            Assert.Contains(problem.Errors, error => error.Key.Equals(field, StringComparison.OrdinalIgnoreCase) && error.Value.Length > 0);
        }
        foreach (var query in new[] { "search=", $"search={new string('a', 200)}", "sortBy=name&sortDirection=desc" })
        {
            using var response = await client.GetAsync($"/api/admin/users?{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var activity = await client.GetAsync("/api/admin/activity?sortBy=actions&sortDirection=up&search=ignored");
        Assert.Equal(HttpStatusCode.OK, activity.StatusCode);
    }

    [Fact]
    public async Task SearchAndSortingDoNotBypassAdministratorAuthorization()
    {
        using var factory = new Factory(database.ConnectionString, DateTimeOffset.UtcNow);
        using var client = factory.Client();
        const string endpoint = "/api/admin/users?search=Admin&sortBy=role&sortDirection=desc";
        using (var anonymous = await client.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var general = await database.CreateUserAsync();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(general.UserId, SqlDatabaseFixture.Password));
        var tokens = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        using var forbidden = await client.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
