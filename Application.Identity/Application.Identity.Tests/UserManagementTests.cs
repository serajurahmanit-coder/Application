using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Application.Identity.Repositories;
using Application.Identity.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Application.Identity.Tests;

public sealed class UserManagementTests : IAsyncLifetime
{
    private readonly SqlDatabaseFixture database = new();
    private const string NewPassword = "New-private-password!84";
    public Task InitializeAsync() => database.InitializeAsync();
    public Task DisposeAsync() => database.DisposeAsync();

    private sealed class NotificationSender(SqlDatabaseFixture database, bool fail) : IAccountNotificationSender
    {
        public List<string> Recipients { get; } = [];
        public int? CommittedVersion { get; private set; }
        public async Task SendPasswordChangedAsync(string email, DateTimeOffset changedAt, CancellationToken cancellationToken)
        {
            var account = await database.Repository().FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(email), cancellationToken);
            CommittedVersion = account?.TokenVersion;
            if (fail) throw new System.Net.Mail.SmtpException("Simulated SMTP failure");
            Recipients.Add(email);
        }
    }

    private sealed class Factory(SqlDatabaseFixture database, bool failNotification = false) : WebApplicationFactory<AuthController>
    {
        public NotificationSender Notifications { get; } = new(database, failNotification);
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = database.ConnectionString,
                ["Jwt:Issuer"] = "management-tests", ["Jwt:Audience"] = "management-tests",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:AccessTokenMinutes"] = "5", ["DevelopmentMobileOtp:Enabled"] = "true"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAccountNotificationSender>();
                services.AddSingleton<IAccountNotificationSender>(Notifications);
            });
        }
        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
    }

    private static ManagedUserRequest Details(string role = "User", bool active = true) =>
        new("Alice", null, "Smith", $"managed-{Guid.NewGuid():N}@example.com", "+91 98765 43210", role, active);

    private static async Task<TokenResponse> LoginAsync(HttpClient client, string userId, string password = SqlDatabaseFixture.Password)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userId, password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        return tokens;
    }

    private static async Task<Guid> CreateAsync(HttpClient client, ManagedUserRequest details)
    {
        using var response = await client.PostAsJsonAsync("/api/admin/users", new CreateManagedUserRequest(details, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ManagementResult>())!;
        Assert.Matches("^user-[0-9a-f]{32}$", result.LoginUserId!);
        return result.UserId!.Value;
    }

    [Fact]
    public async Task DuplicateGeneratedLoginIdIsRejectedWithoutReplacingAccount()
    {
        var original = await database.CreateUserAsync();
        var duplicate = original with { Id = Guid.NewGuid(), Email = $"other-{Guid.NewGuid():N}@example.com" };
        var error = await Assert.ThrowsAsync<SqlException>(() => database.Repository().CreateAsync(duplicate,
            AuthenticationService.NormalizeUserId(duplicate.UserId), "User", null, CancellationToken.None));
        Assert.Equal(50004, error.Number);
        var saved = await database.Repository().FindByUserIdAsync(AuthenticationService.NormalizeUserId(original.UserId), CancellationToken.None);
        Assert.Equal(original.Id, saved!.Id);
        Assert.Null(await database.Repository().FindByIdAsync(duplicate.Id, CancellationToken.None));
    }

    [Fact]
    public async Task NameUpdatesNeverRenameLoginAndAuditUsesNames()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var legacy = await database.CreateUserAsync();
        using var factory = new Factory(database);
        using var client = factory.Client();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("curl/8.0");
        await LoginAsync(client, admin.UserId);
        var details = Details() with { FirstName = "  Jose\u0301 ", MiddleName = " ", LastName = " O’Neil " };
        using var update = await client.PutAsJsonAsync($"/api/admin/users/{legacy.Id}", new
        {
            userId = "attacker-chosen", firstName = details.FirstName, middleName = details.MiddleName,
            lastName = details.LastName, email = details.Email, mobileNumber = details.MobileNumber,
            role = details.Role, isActive = details.IsActive, revision = 0
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var saved = (await database.Repository().FindByIdAsync(legacy.Id, CancellationToken.None))!;
        Assert.Equal(legacy.UserId, saved.UserId);
        Assert.Equal("José", saved.FirstName);
        Assert.Null(saved.MiddleName);
        Assert.Equal("O’Neil", saved.LastName);
        var directory = (await client.GetFromJsonAsync<PagedResult<AdminUser>>("/api/admin/users?pageSize=100"))!;
        Assert.Contains(directory.Items, u => u.Id == legacy.Id && u.UserId == legacy.UserId && u.FirstName == "José" && u.LastName == "O’Neil");
        var events = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>("/api/admin/activity?pageSize=100"))!;
        Assert.Contains(events.Items, e => e.Action == "UserUpdated" && e.TargetUserId == legacy.Id
            && e.TargetUser == "José O’Neil" && e.Actor == admin.UserId && e.DeviceType == "API client"
            && e.ApplicationHost == "localhost" && e.Outcome == "Success" && e.CorrelationId != null);
        using var member = factory.Client();
        // A newly added email on a legacy account must be verified before login.
        using var pending = await member.PostAsJsonAsync("/api/auth/login", new LoginRequest(legacy.UserId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Forbidden, pending.StatusCode);
    }

    [Fact]
    public async Task AnonymousAndGeneralUsersCannotCreateUpdateOrResetAccounts()
    {
        var general = await database.CreateUserAsync();
        using var factory = new Factory(database);
        using var client = factory.Client();
        async Task Denied(HttpStatusCode expected)
        {
            using var create = await client.PostAsJsonAsync("/api/admin/users", new CreateManagedUserRequest(Details("Admin"), NewPassword));
            using var update = await client.PutAsJsonAsync($"/api/admin/users/{general.Id}", Details("Admin"));
            using var reset = await client.PostAsJsonAsync($"/api/admin/users/{general.Id}/password", new ResetUserPasswordRequest(NewPassword));
            using var deactivate = await client.PostAsJsonAsync($"/api/admin/users/{general.Id}/deactivate", new DeactivateUserRequest(0));
            Assert.Equal(expected, create.StatusCode);
            Assert.Equal(expected, update.StatusCode);
            Assert.Equal(expected, reset.StatusCode);
            Assert.Equal(expected, deactivate.StatusCode);
        }
        await Denied(HttpStatusCode.Unauthorized);
        await database.StartTrialAsync(general.Id);
        await LoginAsync(client, general.UserId);
        await Denied(HttpStatusCode.Forbidden);
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(general.Id));
        await LoginAsync(client, general.UserId);
    }

    [Theory]
    [InlineData("User")]
    [InlineData("Admin")]
    public async Task AdminCreatesSingleRoleManagedAccountWithoutFalselyConfirmingContacts(string role)
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        await LoginAsync(client, admin.UserId);
        var details = Details(role);
        var id = await CreateAsync(client, details);
        var saved = (await database.Repository().FindByIdAsync(id, CancellationToken.None))!;
        Assert.True(saved.IsManagedAccount);
        Assert.Matches("^user-[0-9a-f]{32}$", saved.UserId);
        Assert.Equal(details.FirstName, saved.FirstName);
        Assert.Equal(details.LastName, saved.LastName);
        Assert.Null(saved.EmailConfirmedAt);
        Assert.Null(saved.MobileConfirmedAt);
        Assert.False(saved.EmailVerificationPending);
        Assert.Equal("+919876543210", saved.MobileNumber);
        Assert.NotEqual(SqlDatabaseFixture.Password, saved.PasswordHash);
        Assert.Equal(new[] { role }, await database.GetRoleNamesAsync(id));
        var directory = (await client.GetFromJsonAsync<PagedResult<AdminUser>>("/api/admin/users"))!;
        Assert.Contains(directory.Items, u => u.Id == id && u.IsManagedAccount && !u.VerificationPending && !u.EmailVerified);
        await database.StartTrialAsync(id);
        await LoginAsync(client, details.Email);
        var profile = (await client.GetFromJsonAsync<UserProfile>("/api/auth/me"))!;
        Assert.Equal(new[] { role }, profile.Roles);
        Assert.Equal(saved.UserId, profile.UserId);
        Assert.Equal(saved.FirstName, profile.FirstName);
        await LoginAsync(client, saved.UserId);
        Assert.False(profile.EmailVerified);
        Assert.Empty(factory.Notifications.Recipients);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        using var secondRole = new SqlCommand("INSERT dbo.UserRoles (UserId, RoleId) SELECT @Id, Id FROM dbo.Roles WHERE Name = @Role;", connection);
        secondRole.Parameters.AddWithValue("@Id", id);
        secondRole.Parameters.AddWithValue("@Role", role == "Admin" ? "User" : "Admin");
        var duplicate = await Assert.ThrowsAsync<SqlException>(() => secondRole.ExecuteNonQueryAsync());
        Assert.Contains(duplicate.Number, new[] { 2601, 2627 });
    }

    [Fact]
    public async Task ValidationDuplicateAndStaleEditsAreExplicitAndDoNotPartiallyUpdate()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        await LoginAsync(client, admin.UserId);
        var details = Details();
        var id = await CreateAsync(client, details);
        using (var duplicate = await client.PostAsJsonAsync("/api/admin/users", new CreateManagedUserRequest(details, NewPassword)))
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        foreach (var invalid in new[] { details with { Role = "SuperAdmin" }, details with { Email = "invalid" }, details with { MobileNumber = "123" }, details with { FirstName = "A1" }, details with { LastName = null }, details with { MiddleName = "A.B" } })
        {
            using var response = await client.PutAsJsonAsync($"/api/admin/users/{id}", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var updated = await client.PutAsJsonAsync($"/api/admin/users/{id}", details with { Role = "Admin" }))
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        using (var stale = await client.PutAsJsonAsync($"/api/admin/users/{id}", details))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var staleReset = await client.PostAsJsonAsync($"/api/admin/users/{id}/password", new ResetUserPasswordRequest(NewPassword)))
            Assert.Equal(HttpStatusCode.Conflict, staleReset.StatusCode);
        using (var missing = await client.PutAsJsonAsync($"/api/admin/users/{Guid.NewGuid()}", details))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(new[] { "Admin" }, await database.GetRoleNamesAsync(id));
    }

    [Fact]
    public async Task DeactivatePreservesLegacyAccountRevokesSessionsAndCanBeReactivated()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var legacy = await database.CreateUserAsync();
        using var factory = new Factory(database);
        using var client = factory.Client();
        using var member = factory.Client();
        await LoginAsync(client, admin.UserId);
        var old = await LoginAsync(member, legacy.UserId);
        var originalHash = (await database.Repository().FindByIdAsync(legacy.Id, CancellationToken.None))!.PasswordHash;
        using (var lastAdmin = await client.PostAsJsonAsync($"/api/admin/users/{admin.Id}/deactivate", new DeactivateUserRequest(0)))
            Assert.Equal(HttpStatusCode.Conflict, lastAdmin.StatusCode);
        using (var stale = await client.PostAsJsonAsync($"/api/admin/users/{legacy.Id}/deactivate", new DeactivateUserRequest(1)))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var inactive = await client.PostAsJsonAsync($"/api/admin/users/{legacy.Id}/deactivate", new DeactivateUserRequest(0)))
            Assert.Equal(HttpStatusCode.OK, inactive.StatusCode);
        var stored = (await database.Repository().FindByIdAsync(legacy.Id, CancellationToken.None))!;
        Assert.False(stored.IsActive);
        Assert.Equal(originalHash, stored.PasswordHash);
        Assert.Null(stored.Email);
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(legacy.Id));
        using (var oldMe = await member.GetAsync("/api/auth/me")) Assert.Equal(HttpStatusCode.Unauthorized, oldMe.StatusCode);
        using (var oldRefresh = await member.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(old.RefreshToken))) Assert.Equal(HttpStatusCode.Unauthorized, oldRefresh.StatusCode);
        var activity = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>("/api/admin/activity?pageSize=100"))!;
        Assert.Single(activity.Items, e => e.Action == "UserDeactivated" && e.ActorId == admin.Id && e.TargetUserId == legacy.Id);
        var details = new ManagedUserRequest("Legacy", null, "Person", "legacy@example.com", "+919876543210", "User", true, 1);
        using (var reactivate = await client.PutAsJsonAsync($"/api/admin/users/{legacy.Id}", details)) Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);
        stored = (await database.Repository().FindByIdAsync(legacy.Id, CancellationToken.None))!;
        Assert.True(stored.IsActive);
        Assert.Equal(legacy.UserId, stored.UserId);
        Assert.Equal("Legacy", stored.FirstName);
        Assert.True(stored.EmailVerificationPending);
        Assert.Equal(originalHash, stored.PasswordHash);
    }

    [Fact]
    public async Task OwnProfileUpdateUsesRevisionAndInvalidatesPriorSession()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var second = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        var old = await LoginAsync(client, admin.UserId);
        var profile = (await client.GetFromJsonAsync<UserProfile>("/api/auth/me"))!;
        Assert.Equal(0, profile.Revision);
        var update = new ManagedUserRequest("Admin", null, "Person", "admin@example.com", "+919876543210", "Admin", true, profile.Revision);
        using (var response = await client.PutAsJsonAsync($"/api/admin/users/{admin.Id}", update)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var me = await client.GetAsync("/api/auth/me")) Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        using (var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(old.RefreshToken))) Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        var saved = (await database.Repository().FindByIdAsync(admin.Id, CancellationToken.None))!;
        Assert.Equal("admin@example.com", saved.Email);
        Assert.True(saved.EmailVerificationPending);
        Assert.Equal(new[] { "Admin" }, await database.GetRoleNamesAsync(admin.Id));
        Assert.Equal(new[] { "Admin" }, await database.GetRoleNamesAsync(second.Id));
    }

    [Fact]
    public async Task ConcurrentDeactivationsLeaveOneUsableAdministrator()
    {
        var first = await database.CreateUserAsync(roleName: "Admin");
        var second = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var a = factory.Client();
        using var b = factory.Client();
        await LoginAsync(a, first.UserId);
        await LoginAsync(b, second.UserId);
        var responses = await Task.WhenAll(
            a.PostAsJsonAsync($"/api/admin/users/{first.Id}/deactivate", new DeactivateUserRequest(0)),
            b.PostAsJsonAsync($"/api/admin/users/{second.Id}/deactivate", new DeactivateUserRequest(0)));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses) response.Dispose();
        var accounts = await Task.WhenAll(database.Repository().FindByIdAsync(first.Id, CancellationToken.None),
            database.Repository().FindByIdAsync(second.Id, CancellationToken.None));
        Assert.Single(accounts, account => account!.IsActive);
    }

    [Fact]
    public async Task RoleStatusAndResetChangesRevokeOldIdentityTokensAndRefreshSessions()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        using var member = factory.Client();
        await LoginAsync(client, admin.UserId);
        var details = Details();
        var id = await CreateAsync(client, details);
        var original = await LoginAsync(member, details.Email);
        using (var update = await client.PutAsJsonAsync($"/api/admin/users/{id}", details with { Role = "Admin" }))
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using (var staleMe = await member.GetAsync("/api/auth/me")) Assert.Equal(HttpStatusCode.Unauthorized, staleMe.StatusCode);
        using (var staleRefresh = await member.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(original.RefreshToken)))
            Assert.Equal(HttpStatusCode.Unauthorized, staleRefresh.StatusCode);
        await LoginAsync(member, details.Email);
        using (var access = await member.GetAsync("/api/admin/users")) Assert.Equal(HttpStatusCode.OK, access.StatusCode);
        using (var reset = await client.PostAsJsonAsync($"/api/admin/users/{id}/password", new ResetUserPasswordRequest(NewPassword, 1)))
            Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        using (var old = await member.GetAsync("/api/auth/me")) Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using (var oldPassword = await member.PostAsJsonAsync("/api/auth/login", new LoginRequest(details.Email, SqlDatabaseFixture.Password)))
            Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        await LoginAsync(member, details.Email, NewPassword);
        using (var disable = await client.PutAsJsonAsync($"/api/admin/users/{id}", details with { Role = "Admin", IsActive = false, Revision = 2 }))
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        using (var disabled = await member.GetAsync("/api/auth/me")) Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
        using (var enable = await client.PutAsJsonAsync($"/api/admin/users/{id}", details with { Role = "Admin", Revision = 3 }))
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        await LoginAsync(member, details.Email, NewPassword);
        var events = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>("/api/admin/activity?pageSize=100"))!;
        Assert.Contains(events.Items, e => e.Action == "UserCreated" && e.ActorId == admin.Id && e.TargetUserId == id
            && e.Actor == admin.UserId && e.TargetUser == "Alice Smith");
        Assert.Single(events.Items, e => e.Action == "PasswordReset" && e.TargetUserId == id);
        Assert.Equal(3, events.Items.Count(e => e.Action == "UserUpdated" && e.TargetUserId == id));
        var audit = await client.GetStringAsync("/api/admin/activity?pageSize=100");
        Assert.DoesNotContain(NewPassword, audit);
        Assert.DoesNotContain(SqlDatabaseFixture.Password, audit);
    }

    [Fact]
    public async Task LastUsableAdminCannotBeDisabledDemotedOrMadeUnverifiedEvenConcurrently()
    {
        var first = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var a = factory.Client();
        await LoginAsync(a, first.UserId);
        var firstDetails = Details("Admin");
        foreach (var invalid in new[] { firstDetails with { IsActive = false }, firstDetails with { Role = "User" }, firstDetails })
        {
            using var denied = await a.PutAsJsonAsync($"/api/admin/users/{first.Id}", invalid);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        }
        var secondDetails = Details("Admin");
        var second = await CreateAsync(a, secondDetails);
        using var b = factory.Client();
        await LoginAsync(b, secondDetails.Email);
        var results = await Task.WhenAll(
            a.PutAsJsonAsync($"/api/admin/users/{first.Id}", firstDetails with { Role = "User" }),
            b.PutAsJsonAsync($"/api/admin/users/{second}", secondDetails with { Role = "User" }));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        foreach (var result in results) result.Dispose();
        var remaining = new[] { first.Id, second };
        var roleLists = await Task.WhenAll(remaining.Select(database.GetRoleNamesAsync));
        Assert.Single(roleLists, roles => roles.SequenceEqual(new[] { "Admin" }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnPasswordChangesBeforeNotificationAndReportsDeliveryFailureWithoutUndoingChange(bool failNotification)
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database, failNotification);
        using var client = factory.Client();
        await LoginAsync(client, admin.UserId);
        var details = Details();
        var id = await CreateAsync(client, details);
        using var member = factory.Client();
        var old = await LoginAsync(member, details.Email);
        using (var wrong = await member.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest("wrong-password", NewPassword, NewPassword)))
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using (var mismatch = await member.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest(SqlDatabaseFixture.Password, NewPassword, "mismatch")))
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Null(factory.Notifications.CommittedVersion);
        using var changed = await member.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest(SqlDatabaseFixture.Password, NewPassword, NewPassword));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var outcome = (await changed.Content.ReadFromJsonAsync<PasswordChangeResponse>())!;
        Assert.True(outcome.PasswordChanged);
        Assert.Equal(!failNotification, outcome.NotificationSent);
        Assert.Equal(1, factory.Notifications.CommittedVersion);
        if (failNotification)
        {
            Assert.Contains("password was changed", outcome.Message);
            Assert.Contains("could not be sent", outcome.Message);
            Assert.Empty(factory.Notifications.Recipients);
        }
        else Assert.Equal(new[] { details.Email }, factory.Notifications.Recipients);
        using (var stale = await member.GetAsync("/api/auth/me")) Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        using (var refresh = await member.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(old.RefreshToken)))
            Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        using (var oldPassword = await member.PostAsJsonAsync("/api/auth/login", new LoginRequest(details.Email, SqlDatabaseFixture.Password)))
            Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        await LoginAsync(member, details.Email, NewPassword);
        var activity = (await client.GetFromJsonAsync<PagedResult<AdminActivity>>("/api/admin/activity?pageSize=100"))!;
        Assert.Single(activity.Items, e => e.Action == "PasswordChanged" && e.ActorId == id && e.TargetUserId == id);
    }

    [Fact]
    public async Task LegacyAccountWithoutEmailGetsExplicitConflictAndKeepsExistingPassword()
    {
        var user = await database.CreateUserAsync();
        await database.StartTrialAsync(user.Id);
        using var factory = new Factory(database);
        using var client = factory.Client();
        await LoginAsync(client, user.UserId);
        using var response = await client.PostAsJsonAsync("/api/auth/change-password", new ChangePasswordRequest(SqlDatabaseFixture.Password, NewPassword, NewPassword));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("add your email", await response.Content.ReadAsStringAsync());
        Assert.Empty(factory.Notifications.Recipients);
        await LoginAsync(client, user.UserId);
    }

    [Fact]
    public async Task MigrationPreservesAdminForLegacyDualRolesAndAssignsMissingGeneralRole()
    {
        var dual = await database.CreateUserAsync();
        var unassigned = await database.CreateUserAsync();
        await database.ExecuteAsync("DROP INDEX UX_UserRoles_OneRolePerUser ON dbo.UserRoles; INSERT dbo.UserRoles (UserId, RoleId) SELECT @Id, Id FROM dbo.Roles WHERE Name = N'Admin';", dual.Id);
        await database.ExecuteAsync("DELETE dbo.UserRoles WHERE UserId = @Id;", unassigned.Id);
        var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "006_UserManagement.sql"));
        await database.ExecuteAsync("SET QUOTED_IDENTIFIER OFF; " + script, Guid.Empty);
        await database.ExecuteAsync(script, Guid.Empty);
        Assert.Equal(new[] { "Admin" }, await database.GetRoleNamesAsync(dual.Id));
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(unassigned.Id));
        var unchanged = (await database.Repository().FindByIdAsync(dual.Id, CancellationToken.None))!;
        Assert.Equal(dual.PasswordHash, unchanged.PasswordHash);
        Assert.False(unchanged.IsManagedAccount);
    }

    [Fact]
    public async Task PublicAccountEditsPreserveUnchangedOtpAndRequireVerificationForNewMobile()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new Factory(database);
        using var client = factory.Client();
        await LoginAsync(client, admin.UserId);
        var email = $"public-{Guid.NewGuid():N}@example.com";
        using var signup = await client.PostAsJsonAsync("/api/auth/signup", new SignupRequest(email, "+919876543210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password, "Alice", null, "Smith"));
        Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        var challenge = (await signup.Content.ReadFromJsonAsync<SignupResponse>())!;
        var account = (await database.Repository().FindByEmailAsync(SqlIdentityRepository.NormalizeEmail(email), CancellationToken.None))!;
        var details = new ManagedUserRequest("Alice", null, "Smith", email, "+919876543210", "User", true);
        using (var update = await client.PutAsJsonAsync($"/api/admin/users/{account.Id}", details))
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using (var verify = await client.PostAsJsonAsync("/api/auth/verify-mobile", new VerifyEmailRequest(email, challenge.DevelopmentCode!)))
            Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        using var member = factory.Client();
        await LoginAsync(member, email);
        using (var updateContact = await client.PutAsJsonAsync($"/api/admin/users/{account.Id}", details with { MobileNumber = "+919876543211", Revision = 1 }))
            Assert.Equal(HttpStatusCode.OK, updateContact.StatusCode);
        var changed = (await database.Repository().FindByIdAsync(account.Id, CancellationToken.None))!;
        Assert.False(changed.IsManagedAccount);
        Assert.True(changed.MobileVerificationPending);
        Assert.Null(changed.EmailConfirmedAt);
        using (var pending = await member.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, SqlDatabaseFixture.Password)))
            Assert.Equal(HttpStatusCode.Forbidden, pending.StatusCode);
        using var resend = await member.PostAsJsonAsync("/api/auth/resend-mobile", new ResendVerificationRequest(email));
        var newChallenge = (await resend.Content.ReadFromJsonAsync<SignupResponse>())!;
        Assert.Equal("+919876543211", newChallenge.MobileNumber);
        using (var verified = await member.PostAsJsonAsync("/api/auth/verify-mobile", new VerifyEmailRequest(email, newChallenge.DevelopmentCode!)))
            Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        await LoginAsync(member, email);
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(account.Id));
    }

    [Fact]
    public async Task ConcurrentPasswordChangesAndStaleLoginCannotOverwriteNewCredentials()
    {
        var user = await database.CreateUserAsync();
        await database.ExecuteAsync("UPDATE dbo.Users SET Email = N'concurrency@example.com', NormalizedEmail = N'CONCURRENCY@EXAMPLE.COM', EmailConfirmedAt = SYSDATETIMEOFFSET() WHERE Id = @Id;", user.Id);
        using var factory = new Factory(database);
        using var scope = factory.Services.CreateScope();
        var management = scope.ServiceProvider.GetRequiredService<SqlUserManagementRepository>();
        var stale = (await database.Repository().FindByIdAsync(user.Id, CancellationToken.None))!;
        var results = await Task.WhenAll(
            management.ChangePasswordAsync(stale, "first-new-hash", DateTimeOffset.UtcNow, CancellationToken.None),
            management.ChangePasswordAsync(stale, "second-new-hash", DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Single(results, changed => changed);
        var token = new RefreshTokenRecord(new string('A', 64), user.Id, Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(LoginCompletion.Unavailable, await database.Repository().CompleteLoginAsync(user.Id, stale.PasswordHash, DateTimeOffset.UtcNow, token, stale.TokenVersion, CancellationToken.None));

        var saved = (await database.Repository().FindByIdAsync(user.Id, CancellationToken.None))!;
        Assert.Equal(results[0] ? "first-new-hash" : "second-new-hash", saved.PasswordHash);
        Assert.Equal(1, saved.TokenVersion);
    }
}
