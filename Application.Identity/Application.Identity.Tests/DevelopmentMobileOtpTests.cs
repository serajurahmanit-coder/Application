using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Application.Identity.Interfaces;
using Application.Identity.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Application.Identity.Tests;

public sealed class DevelopmentMobileOtpTests(SqlDatabaseFixture database) : IClassFixture<SqlDatabaseFixture>
{
    private sealed class RejectEmailSender : IEmailSender
    {
        public Task SendVerificationCodeAsync(string email, string code, TimeSpan validFor, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Mobile test flow must not invoke SMTP.");
    }

    private sealed class Factory(string connection, bool enabled = true, string environment = "Development") : WebApplicationFactory<AuthController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender, RejectEmailSender>());
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = connection,
                ["Jwt:Issuer"] = "mobile-tests",
                ["Jwt:Audience"] = "mobile-tests",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                ["Jwt:AccessTokenMinutes"] = "5",
                ["DevelopmentMobileOtp:Enabled"] = enabled.ToString()
            }));
        }

        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
    }

    private static async Task<SignupResponse> SignupAsync(HttpClient client)
    {
        var email = $"mobile-{Guid.NewGuid():N}@example.com";
        using var response = await client.PostAsJsonAsync("/api/auth/signup",
            new SignupRequest(email, "+91 98765-43210", SqlDatabaseFixture.Password, SqlDatabaseFixture.Password, "Alice", null, "Smith"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var challenge = (await response.Content.ReadFromJsonAsync<SignupResponse>())!;
        Assert.Equal("mobile-test", challenge.VerificationMethod);
        Assert.Equal("+919876543210", challenge.MobileNumber);
        Assert.Matches("^[0-9]{6}$", challenge.DevelopmentCode!);
        Assert.InRange(challenge.CodeExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(9.9), TimeSpan.FromMinutes(10));
        return challenge;
    }

    private static Task<HttpResponseMessage> VerifyAsync(HttpClient client, SignupResponse challenge, string? code = null) =>
        client.PostAsJsonAsync("/api/auth/verify-mobile", new VerifyEmailRequest(challenge.Email, code ?? challenge.DevelopmentCode!));

    [Fact]
    public async Task MobileTestSignupRequiresVerificationWithoutSendingEmailOrConfirmingEmail()
    {
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        var challenge = await SignupAsync(client);
        var login = new LoginRequest(challenge.Email, SqlDatabaseFixture.Password);
        using (var blocked = await client.PostAsJsonAsync("/api/auth/login", login))
        {
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Contains("mobile-test", await blocked.Content.ReadAsStringAsync());
        }
        using (var emailBypass = await client.PostAsJsonAsync("/api/auth/verify-email", new VerifyEmailRequest(challenge.Email, challenge.DevelopmentCode!)))
            Assert.Equal(HttpStatusCode.BadRequest, emailBypass.StatusCode);
        using (var malformed = await VerifyAsync(client, challenge, "12345")) Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        var before = (await database.Repository().FindByEmailAsync(challenge.Email.ToUpperInvariant(), CancellationToken.None))!;
        Assert.True(before.MobileVerificationPending);
        Assert.Null(before.EmailConfirmedAt);
        using (var verified = await VerifyAsync(client, challenge)) Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using (var replay = await VerifyAsync(client, challenge)) Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        using var success = await client.PostAsJsonAsync("/api/auth/login", login);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var tokens = (await success.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", tokens.AccessToken);
        var profile = (await client.GetFromJsonAsync<UserProfile>("/api/auth/me"))!;
        Assert.True(profile.IsDevelopmentMobileAccount);
        Assert.True(profile.MobileVerified);
        Assert.False(profile.EmailVerified);
        var after = (await database.Repository().FindByIdAsync(before.Id, CancellationToken.None))!;
        Assert.NotNull(after.MobileConfirmedAt);
        Assert.Null(after.EmailConfirmedAt);
        Assert.Equal(new[] { "User" }, await database.GetRoleNamesAsync(before.Id));
    }

    [Fact]
    public async Task FiveWrongCodesExhaustChallengeAndResendHonorsSixtySecondCooldown()
    {
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        var challenge = await SignupAsync(client);
        var wrong = ((int.Parse(challenge.DevelopmentCode!) + 1) % 1_000_000).ToString("D6");
        for (var i = 0; i < 5; i++)
        {
            using var rejected = await VerifyAsync(client, challenge, wrong);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        using (var exhausted = await VerifyAsync(client, challenge)) Assert.Equal(HttpStatusCode.BadRequest, exhausted.StatusCode);
        using (var cooldown = await client.PostAsJsonAsync("/api/auth/resend-mobile", new ResendVerificationRequest(challenge.Email)))
        {
            Assert.Equal(HttpStatusCode.Accepted, cooldown.StatusCode);
            Assert.Equal("", await cooldown.Content.ReadAsStringAsync());
        }
        var user = (await database.Repository().FindByEmailAsync(challenge.Email.ToUpperInvariant(), CancellationToken.None))!;
        await database.ExecuteAsync("UPDATE dbo.MobileVerificationCodes SET SentAt = DATEADD(second, -60, SYSDATETIMEOFFSET()) WHERE UserId = @Id;", user.Id);
        using var resend = await client.PostAsJsonAsync("/api/auth/resend-mobile", new ResendVerificationRequest(challenge.Email));
        var replacement = (await resend.Content.ReadFromJsonAsync<SignupResponse>())!;
        Assert.Matches("^[0-9]{6}$", replacement.DevelopmentCode!);
        using var verified = await VerifyAsync(client, replacement);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
    }

    [Fact]
    public async Task ExpiredMobileCodeIsRejected()
    {
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        var challenge = await SignupAsync(client);
        var user = (await database.Repository().FindByEmailAsync(challenge.Email.ToUpperInvariant(), CancellationToken.None))!;
        await database.ExecuteAsync("UPDATE dbo.MobileVerificationCodes SET ExpiresAt = SYSDATETIMEOFFSET() WHERE UserId = @Id;", user.Id);
        using var expired = await VerifyAsync(client, challenge);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Null((await database.Repository().FindByIdAsync(user.Id, CancellationToken.None))!.MobileConfirmedAt);
    }

    [Fact]
    public async Task VerifiedTestAccountsAndTestEndpointsAreUnavailableWhenModeIsDisabled()
    {
        using var factory = new Factory(database.ConnectionString);
        using var client = factory.Client();
        var challenge = await SignupAsync(client);
        using (var verified = await VerifyAsync(client, challenge)) Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var productionFactory = new Factory(database.ConnectionString, enabled: false, environment: "Production");
        using var production = productionFactory.Client();
        using var hidden = await VerifyAsync(production, challenge);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var hiddenResend = await production.PostAsJsonAsync("/api/auth/resend-mobile", new ResendVerificationRequest(challenge.Email));
        Assert.Equal(HttpStatusCode.NotFound, hiddenResend.StatusCode);
        using var rejected = await production.PostAsJsonAsync("/api/auth/login", new LoginRequest(challenge.Email, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void TestModeCannotStartOutsideDevelopment(string environment)
    {
        using var factory = new Factory(database.ConnectionString, environment: environment);
        var error = Assert.Throws<InvalidOperationException>(() => factory.Client());
        Assert.Contains("only allowed in Development", error.Message);
    }
}
