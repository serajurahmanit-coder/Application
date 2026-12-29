using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Application.Identity.Tests;

public sealed class IdentityApiTests(SqlDatabaseFixture database) : IClassFixture<SqlDatabaseFixture>
{
    private sealed class CapturingEmailSender : IEmailSender
    {
        public ConcurrentQueue<(string Email, string Code)> Sent { get; } = new();
        public bool Fail { get; set; }

        public Task SendVerificationCodeAsync(string email, string code, TimeSpan validFor, CancellationToken cancellationToken)
        {
            if (Fail) throw new InvalidOperationException("SMTP unavailable.");
            Sent.Enqueue((email, code));
            return Task.CompletedTask;
        }
    }

    private sealed class IdentityFactory(string connectionString) : WebApplicationFactory<AuthController>
    {
        public CapturingEmailSender Email { get; } = new();
        public string SigningKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(Email));
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = connectionString,
                ["Jwt:Issuer"] = "test-issuer", ["Jwt:Audience"] = "test-audience",
                ["Jwt:SigningKey"] = SigningKey,
                ["Jwt:AccessTokenMinutes"] = "15",
                ["DevelopmentMobileOtp:Enabled"] = "false",
                ["Cors:AllowedOrigins:0"] = "https://frontend.example"
            }));
        }

        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
    }

    private sealed class CoreFactory(IdentityFactory identity) : WebApplicationFactory<Application.CoreAPI.Controllers.WeatherForecastController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "test-issuer", ["Jwt:Audience"] = "test-audience",
                ["Jwt:SigningKey"] = identity.SigningKey,
                ["IdentityApi:BaseUrl"] = "https://localhost",
                ["ConnectionStrings:CoreDatabase"] = "Server=(localdb)\\unused;Database=unused;Integrated Security=true"
            }));
            builder.ConfigureTestServices(services => services.AddHttpClient("IdentityAccount")
                .ConfigurePrimaryHttpMessageHandler(() => identity.Server.CreateHandler()));
        }
    }

    private static async Task<TokenResponse> LoginAsync(HttpClient client, string userId)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(userId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private static string NewEmail() => $"Signup.{Guid.NewGuid():N}@Example.com";

    private static Task<HttpResponseMessage> SignupAsync(HttpClient client, string email, string mobile = "+91 98765-43210") =>
        client.PostAsJsonAsync("/api/auth/signup", new SignupRequest(email, mobile, SqlDatabaseFixture.Password, SqlDatabaseFixture.Password, "Alice", null, "Smith"));

    private static Task<HttpResponseMessage> VerifyAsync(HttpClient client, string email, string code) =>
        client.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(email, code));

    private static string WrongCode(string code) => ((int.Parse(code) + 1) % 1_000_000).ToString("D6");

    [Fact]
    public async Task SignupRequiresEmailOtpBeforeLogin()
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var email = NewEmail();
        using var signup = await client.PostAsJsonAsync("/api/auth/signup", new
        {
            email = $"  {email} ", mobileNumber = "+91 98765-43210", password = SqlDatabaseFixture.Password,
            confirmPassword = SqlDatabaseFixture.Password, firstName = "  Jose\u0301  ", middleName = "  Mei ", lastName = " O’Neil ", userId = "chosen-id", roleName = "Admin"
        });
        Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        Assert.True(signup.Headers.CacheControl?.NoStore);
        var body = await signup.Content.ReadAsStringAsync();
        var (sentTo, code) = Assert.Single(factory.Email.Sent);
        Assert.Equal(email, sentTo);
        Assert.Matches("^[0-9]{6}$", code);
        Assert.DoesNotContain(code, body);
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        var response = (await signup.Content.ReadFromJsonAsync<SignupResponse>())!;
        Assert.Equal(email, response.Email);
        Assert.Matches("^user-[0-9a-f]{32}$", response.UserId!);
        Assert.NotEqual("chosen-id", response.UserId);
        Assert.InRange(response.CodeExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(11));

        using var unverified = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Forbidden, unverified.StatusCode);
        using var wrong = await VerifyAsync(client, email, WrongCode(code));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using var verified = await VerifyAsync(client, email.ToUpperInvariant(), code);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var replay = await VerifyAsync(client, email, code);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        var tokens = await LoginAsync(client, email.ToLowerInvariant());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var me = await client.GetAsync("/api/auth/me");
        var profile = (await me.Content.ReadFromJsonAsync<UserProfile>())!;
        Assert.Equal(email, profile.Email);
        Assert.Equal(response.UserId, profile.UserId);
        Assert.Equal("José", profile.FirstName);
        Assert.Equal("Mei", profile.MiddleName);
        Assert.Equal("O’Neil", profile.LastName);
        await database.StartTrialAsync(profile.Id);
        await LoginAsync(client, response.UserId!);
        Assert.Equal("+919876543210", profile.MobileNumber);
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(profile.Id));
        var stored = await database.Repository().FindByIdAsync(profile.Id, CancellationToken.None);
        Assert.NotEqual(SqlDatabaseFixture.Password, stored!.PasswordHash);
        Assert.NotNull(stored.EmailConfirmedAt);
    }

    [Theory]
    [InlineData(null, "Smith")]
    [InlineData("A1", "Smith")]
    [InlineData("Alice", "-Smith")]
    public async Task SignupRejectsInvalidNames(string? firstName, string? lastName)
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        using var response = await client.PostAsJsonAsync("/api/auth/signup",
            new SignupRequest(NewEmail(), "+919876543210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password, firstName, null, lastName));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(factory.Email.Sent);
    }

    [Fact]
    public async Task SignupRejectsDuplicateEmailsCaseInsensitively()
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var email = NewEmail();
        using var first = await SignupAsync(client, email);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        using var duplicate = await SignupAsync(client, email.ToLowerInvariant());
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Single(factory.Email.Sent);
    }

    [Theory]
    [InlineData("not-an-email", "9876543210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("user@localhost", "9876543210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("Name <user@example.com>", "9876543210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("", "9876543210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("user@example.com", "12345", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("user@example.com", "98765abc10", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("user@example.com", "", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password)]
    [InlineData("user@example.com", "9876543210", "too-short", "too-short")]
    [InlineData("user@example.com", "9876543210", SqlDatabaseFixture.Password, "different-password")]
    public async Task SignupRejectsInvalidInput(string email, string mobile, string password, string confirmation)
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        using var response = await client.PostAsJsonAsync("/api/auth/signup", new SignupRequest(email, mobile, password, confirmation, "Alice", null, "Smith"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(factory.Email.Sent);
    }

    [Fact]
    public async Task VerificationCodeLocksAfterFiveWrongAttemptsAndResendIssuesNewCode()
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var email = NewEmail();
        using (var signup = await SignupAsync(client, email)) Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        factory.Email.Sent.TryDequeue(out var first);
        for (var index = 0; index < 5; index++)
        {
            using var wrong = await VerifyAsync(client, email, WrongCode(first.Code));
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }
        using (var exhausted = await VerifyAsync(client, email, first.Code)) Assert.Equal(HttpStatusCode.BadRequest, exhausted.StatusCode);
        using (var cooldown = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(email)))
            Assert.Equal(HttpStatusCode.Accepted, cooldown.StatusCode);
        Assert.Empty(factory.Email.Sent);

        var account = await database.Repository().FindByEmailAsync(email.ToUpperInvariant(), CancellationToken.None);
        await database.ExecuteAsync("UPDATE dbo.EmailVerificationCodes SET SentAt = DATEADD(minute, -2, SentAt) WHERE UserId = @Id;", account!.Id);
        using (var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(email)))
            Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        var (_, second) = Assert.Single(factory.Email.Sent);
        using var verified = await VerifyAsync(client, email, second);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
    }

    [Fact]
    public async Task ExpiredVerificationCodeIsRejectedAndUnknownEmailsLookAccepted()
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var email = NewEmail();
        using (var signup = await SignupAsync(client, email)) Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        var (_, code) = Assert.Single(factory.Email.Sent);
        var account = await database.Repository().FindByEmailAsync(email.ToUpperInvariant(), CancellationToken.None);
        await database.ExecuteAsync("UPDATE dbo.EmailVerificationCodes SET ExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", account!.Id);
        using var expired = await VerifyAsync(client, email, code);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        using var unknown = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(NewEmail()));
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        using var unknownVerify = await VerifyAsync(client, NewEmail(), code);
        Assert.Equal(HttpStatusCode.BadRequest, unknownVerify.StatusCode);
    }

    [Fact]
    public async Task EmailDeliveryFailureKeepsAccountAndAllowsImmediateResend()
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var email = NewEmail();
        factory.Email.Fail = true;
        using (var signup = await SignupAsync(client, email)) Assert.Equal(HttpStatusCode.ServiceUnavailable, signup.StatusCode);
        using (var resendFailed = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(email)))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resendFailed.StatusCode);
        factory.Email.Fail = false;
        using (var resend = await client.PostAsJsonAsync("/api/auth/resend-verification", new ResendVerificationRequest(email)))
            Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        var (_, code) = Assert.Single(factory.Email.Sent);
        using var verified = await VerifyAsync(client, email, code);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        await LoginAsync(client, email);
    }

    [Fact]
    public async Task SeededRolesAreAssignedToNewUsers()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var regular = await database.CreateUserAsync();

        Assert.Equal(new[] { "Admin" }, await database.GetRoleNamesAsync(admin.Id));
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(regular.Id));
    }

    [Fact]
    public async Task LoginNormalizesUserIdAndReturnsSafeProfile()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var tokens = await LoginAsync(client, $"  {user.UserId.ToUpperInvariant()}  ");
        Assert.Equal("Bearer", tokens.TokenType);
        Assert.InRange(tokens.AccessTokenExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(16));
        Assert.InRange(tokens.RefreshTokenExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromDays(6.99), TimeSpan.FromDays(7.01));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var response = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = await response.Content.ReadFromJsonAsync<UserProfile>();
        Assert.NotNull(profile);
        Assert.Equal(user.Id, profile.Id);
        Assert.Equal(user.UserId, profile.UserId);
        Assert.Null(profile.Email);
        Assert.Null(profile.MobileNumber);
        Assert.False(profile.EmailVerified);
        Assert.False(profile.MobileVerified);
        Assert.False(profile.IsDevelopmentMobileAccount);
        Assert.Equal(new[] { "User" }, profile.Roles);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnknownWrongInactiveAndInjectionCredentialsHaveSamePublicError()
    {
        var user = await database.CreateUserAsync();
        var inactive = await database.CreateUserAsync(active: false);
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        string? expected = null;
        foreach (var request in new[]
        {
            new LoginRequest(user.UserId, "wrong"),
            new LoginRequest("unknown", SqlDatabaseFixture.Password),
            new LoginRequest(inactive.UserId, SqlDatabaseFixture.Password),
            new LoginRequest("' OR 1=1;--", SqlDatabaseFixture.Password)
        })
        {
            using var response = await client.PostAsJsonAsync("/api/auth/login", request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>();
            expected ??= problem!.Title;
            Assert.Equal(expected, problem!.Title);
        }
        using var missing = await client.PostAsJsonAsync("/api/auth/login", new { userId = "" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    [Fact]
    public async Task FiveFailedAttemptsLockAccountAndExpiredLockoutCanRecover()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        for (var index = 0; index < 5; index++)
        {
            using var wrong = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, "wrong"));
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }
        var locked = await database.Repository().FindByIdAsync(user.Id, CancellationToken.None);
        Assert.InRange(locked!.LockoutEnd!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(16));
        using var rejected = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        await database.ExecuteAsync("UPDATE dbo.Users SET LockoutEnd = DATEADD(minute, -1, SYSDATETIMEOFFSET()) WHERE Id = @Id;", user.Id);
        await LoginAsync(client, user.UserId);
        var recovered = await database.Repository().FindByIdAsync(user.Id, CancellationToken.None);
        Assert.Null(recovered!.LockoutEnd);
    }

    [Fact]
    public async Task RefreshIsRejectedBeforeJwtExpiryAndAllowedAtExpiry()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var tokens = await LoginAsync(client, user.UserId);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tokens.RefreshToken)));
        var replacementHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var repository = database.Repository();

        var early = await repository.RotateAsync(hash, replacementHash, tokens.AccessTokenExpiresAt.AddTicks(-1), tokens.AccessTokenExpiresAt.AddMinutes(15), CancellationToken.None);
        Assert.Equal(RefreshStatus.TooEarly, early.Status);
        var atExpiry = await repository.RotateAsync(hash, replacementHash, tokens.AccessTokenExpiresAt, tokens.AccessTokenExpiresAt.AddMinutes(15), CancellationToken.None);
        Assert.Equal(RefreshStatus.Success, atExpiry.Status);
    }

    [Fact]
    public async Task RefreshRotatesTokenPreservesExpiryAndReplayRevokesFamily()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        using var tooEarly = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, tooEarly.StatusCode);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var rotated = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var second = (await rotated.Content.ReadFromJsonAsync<TokenResponse>())!;
        using var secondTooEarly = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(second.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, secondTooEarly.StatusCode);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        Assert.NotEqual(first.AccessToken, second.AccessToken);
        Assert.Equal(first.RefreshTokenExpiresAt, second.RefreshTokenExpiresAt);
        using var replay = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        using var revoked = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(second.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task ConcurrentRefreshAllowsOneRotationAndReplayRevokesWinner()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        var responses = await Task.WhenAll(
            client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken)),
            client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Unauthorized);
            var winner = (await responses.Single(response => response.StatusCode == HttpStatusCode.OK).Content.ReadFromJsonAsync<TokenResponse>())!;
            using var revoked = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(winner.RefreshToken));
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }

    [Fact]
    public async Task LogoutIsIdempotentAndRevokesRotatedSession()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var refreshed = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var second = (await refreshed.Content.ReadFromJsonAsync<TokenResponse>())!;
        for (var index = 0; index < 2; index++)
        {
            using var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(first.RefreshToken));
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }
        using var rejected = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(second.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken);
        using var access = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, access.StatusCode);
    }

    [Fact]
    public async Task GeneralUserAlreadyLoggedInIsToldAndCanSignInAgainAfterLogout()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);

        using var blocked = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var body = await blocked.Content.ReadAsStringAsync();
        Assert.Contains("already logged in", body);
        Assert.Contains("alreadyLoggedIn", body);
        Assert.DoesNotContain("accessToken", body, StringComparison.OrdinalIgnoreCase);
        await using (var connection = new SqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            using var count = new SqlCommand("SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId = @Id;", connection);
            count.Parameters.AddWithValue("@Id", user.Id);
            Assert.Equal(1, (int)(await count.ExecuteScalarAsync())!);
        }

        using var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        await LoginAsync(client, user.UserId);
    }

    [Fact]
    public async Task ConfirmedLoginImmediatelyRevokesPreviousAccessAndRefreshTokensAcrossBothApis()
    {
        var user = await database.CreateUserAsync();
        var otherUser = await database.CreateUserAsync();
        await database.StartTrialAsync(user.Id);
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        var second = await LoginAsync(client, user.UserId);
        var other = await LoginAsync(client, otherUser.UserId);
        using var coreFactory = new CoreFactory(factory);
        using var core = coreFactory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        core.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken);
        using var before = await core.GetAsync("/WeatherForecast");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, SqlDatabaseFixture.Password, true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var replacement = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        foreach (var old in new[] { first, second })
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", old.AccessToken);
            using var rejectedIdentity = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, rejectedIdentity.StatusCode);
            core.DefaultRequestHeaders.Authorization = new("Bearer", old.AccessToken);
            using var rejectedCore = await core.GetAsync("/WeatherForecast");
            Assert.Equal(HttpStatusCode.Unauthorized, rejectedCore.StatusCode);
            using var rejectedRefresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(old.RefreshToken));
            Assert.Equal(HttpStatusCode.Unauthorized, rejectedRefresh.StatusCode);
        }
        foreach (var valid in new[] { replacement, other })
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", valid.AccessToken);
            using var identityAccess = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.OK, identityAccess.StatusCode);
            core.DefaultRequestHeaders.Authorization = new("Bearer", valid.AccessToken);
            using var coreAccess = await core.GetAsync("/WeatherForecast");
            Assert.Equal(HttpStatusCode.OK, coreAccess.StatusCode);
        }
        using var refreshed = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(replacement.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        using var count = new SqlCommand("SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId = @Id AND RevokedAt IS NULL AND ExpiresAt > SYSDATETIMEOFFSET();", connection);
        count.Parameters.AddWithValue("@Id", user.Id);
        Assert.Equal(1, (int)(await count.ExecuteScalarAsync())!);
        count.CommandText = "SELECT COUNT(*) FROM dbo.AdminActivity WHERE ActorId = @Id AND Action = N'SessionsReplaced';";
        Assert.Equal(1, (int)(await count.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task FailedReplacementRollsBackRevocationAndTokenVersion()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        var now = DateTimeOffset.UtcNow;
        var duplicate = new RefreshTokenRecord(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(first.RefreshToken))),
            user.Id, Guid.NewGuid(), now.AddDays(7), now.AddMinutes(15));
        await Assert.ThrowsAsync<SqlException>(() => database.Repository().CompleteLoginAsync(
            user.Id, user.PasswordHash, now, duplicate, 0, CancellationToken.None, true));
        client.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken);
        using var access = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, access.StatusCode);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.Equal(0, (await database.Repository().FindByIdAsync(user.Id, CancellationToken.None))!.TokenVersion);
    }

    [Fact]
    public async Task ConcurrentReplacementsWithTheSameVersionAllowOnlyOneWinner()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        await LoginAsync(client, user.UserId);
        var now = DateTimeOffset.UtcNow;
        RefreshTokenRecord Record() => new(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), user.Id,
            Guid.NewGuid(), now.AddDays(7), now.AddMinutes(15));
        var results = await Task.WhenAll(
            database.Repository().CompleteLoginAsync(user.Id, user.PasswordHash, now, Record(), 0, CancellationToken.None, true),
            database.Repository().CompleteLoginAsync(user.Id, user.PasswordHash, now, Record(), 0, CancellationToken.None, true));
        Assert.Single(results, result => result == LoginCompletion.Completed);
        Assert.Single(results, result => result == LoginCompletion.Unavailable);
        Assert.Equal(1, (await database.Repository().FindByIdAsync(user.Id, CancellationToken.None))!.TokenVersion);
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        using var count = new SqlCommand("SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId = @Id AND RevokedAt IS NULL;", connection);
        count.Parameters.AddWithValue("@Id", user.Id);
        Assert.Equal(1, (int)(await count.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task ReplacementWithWrongPasswordDoesNotRevokeTheExistingSession()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        using var rejected = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, "wrong-password", true));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken);
        using var access = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, access.StatusCode);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
    }

    [Fact]
    public async Task ExpiredSessionDoesNotCountTowardsTheDeviceLimit()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        await LoginAsync(client, user.UserId);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET ExpiresAt = DATEADD(minute, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        await LoginAsync(client, user.UserId);
    }

    [Fact]
    public async Task DeviceLimitIsReadFromTheDatabasePerUser()
    {
        var user = await database.CreateUserAsync();
        await database.StartTrialAsync(user.Id);
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        await LoginAsync(client, user.UserId);
        await LoginAsync(client, user.UserId);
        using var third = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
    }

    [Fact]
    public async Task AdminIsNotLimitedByTheDeviceLimit()
    {
        var admin = await database.CreateUserAsync(roleName: "Admin");
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        await LoginAsync(client, admin.UserId);
        await LoginAsync(client, admin.UserId);
    }

    [Fact]
    public async Task LegacySessionWithoutAccessExpiryCannotRefresh()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = NULL WHERE UserId = @Id;", user.Id);
        using var rejected = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [Fact]
    public async Task ExpiredSessionCannotRefresh()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        var first = await LoginAsync(client, user.UserId);
        await database.ExecuteAsync("UPDATE dbo.RefreshSessions SET ExpiresAt = DATEADD(minute, -1, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var rejected = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [Fact]
    public async Task ProtectedProfileRejectsMissingAndTamperedTokensAndDisabledAccounts()
    {
        var user = await database.CreateUserAsync();
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        using var anonymous = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var first = await LoginAsync(client, user.UserId);
        client.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken[..^10] + "AAAAAAAAAA");
        using var tampered = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);
        await database.ExecuteAsync("UPDATE dbo.Users SET IsActive = 0 WHERE Id = @Id;", user.Id);
        client.DefaultRequestHeaders.Authorization = new("Bearer", first.AccessToken);
        using var disabled = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Theory]
    [InlineData("https://frontend.example", true)]
    [InlineData("https://untrusted.example", false)]
    public async Task CorsOnlyAllowsConfiguredFrontend(string origin, bool allowed)
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/login");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
        if (allowed) Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task AuthenticationEndpointsSharePerIpRateLimit()
    {
        using var factory = new IdentityFactory(database.ConnectionString);
        using var client = factory.Client();
        for (var index = 0; index < 10; index++)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(new string('x', 88)));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        using var rejected = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("unknown", "wrong"));
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
    }
}
