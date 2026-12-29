using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Application.CoreAPI.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Application.Identity.Tests;

public sealed class CoreOpenApiUiTests
{
    private sealed class IdentityHandler(CoreFactory factory, string state) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            factory.IdentityRequests++;
            Assert.Equal("/api/auth/me", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            if (state == "network-error") throw new HttpRequestException("Identity unavailable.");
            if (state == "timeout") throw new TaskCanceledException("Identity timed out.");
            return Task.FromResult(new HttpResponseMessage(state switch
            {
                "rejected" => HttpStatusCode.Unauthorized,
                "forbidden" => HttpStatusCode.Forbidden,
                "unavailable" => HttpStatusCode.ServiceUnavailable,
                "redirect" => HttpStatusCode.Redirect,
                _ => HttpStatusCode.OK
            }));
        }
    }

    private sealed class CoreFactory(string environment, string identityState = "valid") : WebApplicationFactory<WeatherForecastController>
    {
        public byte[] SigningKey { get; } = RandomNumberGenerator.GetBytes(64);
        public int IdentityRequests { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience",
                ["ConnectionStrings:CoreDatabase"] = "Server=(localdb)\\unused;Database=unused;Integrated Security=true",
                ["Jwt:SigningKey"] = Convert.ToBase64String(SigningKey)
            }));
            builder.ConfigureTestServices(services => services.AddHttpClient("IdentityAccount")
                .ConfigurePrimaryHttpMessageHandler(() => new IdentityHandler(this, identityState)));
        }
    }

    [Fact]
    public async Task DevelopmentServesSwaggerUiAssetsAndBearerDocumentation()
    {
        using var factory = new CoreFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var ui = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        Assert.Contains("swagger-ui", await ui.Content.ReadAsStringAsync());

        using var asset = await client.GetAsync("/swagger/swagger-ui-bundle.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);

        using var document = await client.GetFromJsonAsync<JsonDocument>("/openapi/v1.json");
        Assert.NotNull(document);
        var root = document.RootElement;
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        Assert.Equal("JWT", scheme.GetProperty("bearerFormat").GetString());
        var operation = root.GetProperty("paths").GetProperty("/WeatherForecast").GetProperty("get");
        Assert.True(operation.GetProperty("security")[0].TryGetProperty("Bearer", out _));
    }

    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger/swagger-ui-bundle.js")]
    [InlineData("/openapi/v1.json")]
    public async Task ProductionDoesNotExposeApiDocumentation(string path)
    {
        using var factory = new CoreFactory("Production");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("missing", "valid", HttpStatusCode.Unauthorized)]
    [InlineData("invalid", "valid", HttpStatusCode.Unauthorized)]
    [InlineData("expired", "valid", HttpStatusCode.Unauthorized)]
    [InlineData("valid", "valid", HttpStatusCode.OK)]
    [InlineData("valid", "rejected", HttpStatusCode.Unauthorized)]
    [InlineData("valid", "forbidden", HttpStatusCode.Unauthorized)]
    [InlineData("valid", "unavailable", HttpStatusCode.ServiceUnavailable)]
    [InlineData("valid", "redirect", HttpStatusCode.ServiceUnavailable)]
    [InlineData("valid", "network-error", HttpStatusCode.ServiceUnavailable)]
    [InlineData("valid", "timeout", HttpStatusCode.ServiceUnavailable)]
    public async Task WeatherForecastStillRequiresValidToken(string tokenState, string identityState, HttpStatusCode expected)
    {
        using var factory = new CoreFactory("Development", identityState);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        if (tokenState != "missing")
        {
            var now = DateTime.UtcNow;
            var key = tokenState == "invalid" ? RandomNumberGenerator.GetBytes(64) : factory.SigningKey;
            var token = new JwtSecurityToken(
                issuer: "test-issuer",
                audience: "test-audience",
                notBefore: now.AddMinutes(-10),
                expires: tokenState == "expired" ? now.AddMinutes(-1) : now.AddMinutes(5),
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha512));
            client.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        }

        using var response = await client.GetAsync("/WeatherForecast");
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(tokenState == "valid" ? 1 : 0, factory.IdentityRequests);
    }
}
