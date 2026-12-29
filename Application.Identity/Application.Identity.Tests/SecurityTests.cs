using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Application.Authentication;
using IdentityUser = Application.Identity.Models.IdentityUser;
using Application.Identity.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Application.Identity.Tests;

public sealed class SecurityTests
{
    private static JwtSettings Settings() => new()
    {
        Issuer = "test-issuer",
        Audience = "test-audience",
        SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
        AccessTokenMinutes = 1
    };

    [Fact]
    public void RefreshTokenHashMatchesSha256AndDoesNotExposeToken()
    {
        var service = new TokenService(Settings());
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", service.HashRefreshToken("abc"));
        var first = service.CreateRefreshToken();
        var second = service.CreateRefreshToken();
        Assert.Equal(64, Convert.FromBase64String(first).Length);
        Assert.Equal(64, Convert.FromBase64String(second).Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void AccessTokenHasMinimalClaimsAndConfiguredExpiry()
    {
        var settings = Settings();
        var now = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var user = new IdentityUser(Guid.NewGuid(), "alice", "not-for-token", true, null);
        var service = new TokenService(settings);
        var result = service.CreateAccessToken(user, now);
        var validation = settings.CreateValidationParameters();
        validation.ValidateLifetime = false;
        var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }
            .ValidateToken(result.Token, validation, out var validated);
        Assert.Equal(user.Id.ToString(), principal.FindFirst("sub")?.Value);
        Assert.Null(principal.FindFirst("PasswordHash"));
        Assert.Null(principal.FindFirst("UserId"));
        Assert.Equal(now.AddMinutes(settings.AccessTokenMinutes), result.ExpiresAt);
        Assert.Equal(now.AddMinutes(settings.AccessTokenMinutes).UtcDateTime, validated.ValidTo);
        Assert.Equal(now.UtcDateTime, validated.ValidFrom);
        Assert.Equal("0", principal.FindFirst("ver")?.Value);
        Assert.Equal(8, principal.Claims.Count());
    }

    [Fact]
    public void AccessTokenExpiryMatchesJwtAtSubsecondIssuance()
    {
        var now = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(500);
        var user = new IdentityUser(Guid.NewGuid(), "alice", "", true, null);
        var service = new TokenService(Settings());
        var result = service.CreateAccessToken(user, now);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(result.Token);
        Assert.Equal(result.ExpiresAt.UtcDateTime, jwt.ValidTo);
        Assert.Equal(service.GetAccessTokenExpiresAt(now), result.ExpiresAt);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("expired")]
    public void ValidationRejectsInvalidTokens(string defect)
    {
        var settings = Settings();
        var token = new JwtSecurityToken(
            defect == "issuer" ? "wrong" : settings.Issuer,
            defect == "audience" ? "wrong" : settings.Audience,
            notBefore: DateTime.UtcNow.AddHours(-2),
            expires: DateTime.UtcNow.AddMinutes(defect == "expired" ? -1 : 15),
            signingCredentials: new SigningCredentials(
                defect == "key" ? Settings().GetSecurityKey() : settings.GetSecurityKey(), SecurityAlgorithms.HmacSha512));
        var encoded = new JwtSecurityTokenHandler().WriteToken(token);
        Assert.ThrowsAny<SecurityTokenException>(() => new JwtSecurityTokenHandler()
            .ValidateToken(encoded, settings.CreateValidationParameters(), out _));
    }

    [Fact]
    public void PasswordHashesAreSaltedAndRejectWrongPasswords()
    {
        var user = new IdentityUser(Guid.NewGuid(), "alice", "", true, null);
        var hasher = new PasswordHasher<IdentityUser>();
        var first = hasher.HashPassword(user, "a-strong-test-password");
        var second = hasher.HashPassword(user, "a-strong-test-password");
        Assert.NotEqual(first, second);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(user, first, "a-strong-test-password"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, first, "wrong"));
        Assert.Equal(PasswordVerificationResult.Failed, new PasswordVerification(hasher).Verify(null, "wrong"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-base64")]
    [InlineData("YWJj")]
    public void StartupRejectsMissingOrWeakSigningKeys(string key)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "issuer", ["Jwt:Audience"] = "audience", ["Jwt:SigningKey"] = key
        }).Build();
        using var services = SecurityProvider(configuration);
        var exception = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<JwtSettings>());
        Assert.Contains("Jwt:SigningKey", exception.Message);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://example.com/")]
    [InlineData("https://example.com/path")]
    [InlineData("https://*.example.com")]
    public void StartupRejectsUnsafeCorsOrigins(string origin)
    {
        var settings = Settings();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = settings.Issuer, ["Jwt:Audience"] = settings.Audience,
            ["Jwt:SigningKey"] = settings.SigningKey, ["Cors:AllowedOrigins:0"] = origin
        }).Build();
        using var services = SecurityProvider(configuration);
        var exception = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IOptions<CorsSettings>>().Value);
        Assert.Contains("Cors:AllowedOrigins", exception.Message);
    }

    private static ServiceProvider SecurityProvider(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton(configuration);
        services.AddApplicationSecurity();
        return services.BuildServiceProvider();
    }
}
