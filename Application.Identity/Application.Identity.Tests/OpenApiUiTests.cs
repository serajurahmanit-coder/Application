using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Application.Identity.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Application.Identity.Tests;

public sealed class OpenApiUiTests
{
    private sealed class IdentityFactory(string environment) : WebApplicationFactory<AuthController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:IdentityDatabase"] = "Server=localhost;Database=Identity;Integrated Security=true;Encrypt=false",
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            }));
        }
    }

    [Fact]
    public async Task DevelopmentServesSwaggerUiAndIdentityEndpoints()
    {
        using var factory = new IdentityFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var ui = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        var html = await ui.Content.ReadAsStringAsync();
        Assert.Contains("swagger-ui", html);
        using var bootstrap = await client.GetAsync("/swagger/index.js");
        Assert.Equal(HttpStatusCode.OK, bootstrap.StatusCode);
        Assert.Contains("../openapi/v1.json", await bootstrap.Content.ReadAsStringAsync());

        using var asset = await client.GetAsync("/swagger/swagger-ui-bundle.js");
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);

        using var document = await client.GetFromJsonAsync<JsonDocument>("/openapi/v1.json");
        Assert.NotNull(document);
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/auth/login").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/auth/refresh").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/auth/logout").TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/auth/me").TryGetProperty("get", out _));
    }

    [Fact]
    public async Task OpenApiDocumentsBearerAuthenticationOnlyForProtectedOperations()
    {
        using var factory = new IdentityFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var document = await client.GetFromJsonAsync<JsonDocument>("/openapi/v1.json");
        Assert.NotNull(document);
        var root = document.RootElement;
        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        Assert.Equal("JWT", scheme.GetProperty("bearerFormat").GetString());
        var paths = root.GetProperty("paths");
        var security = paths.GetProperty("/api/auth/me").GetProperty("get").GetProperty("security");
        Assert.True(security[0].TryGetProperty("Bearer", out _));
        foreach (var path in new[] { "/api/admin/summary", "/api/admin/users", "/api/admin/activity" })
        {
            var adminSecurity = paths.GetProperty(path).GetProperty("get").GetProperty("security");
            Assert.True(adminSecurity[0].TryGetProperty("Bearer", out _));
        }
        foreach (var path in new[] { "/api/auth/login", "/api/auth/refresh", "/api/auth/logout" })
        {
            Assert.False(paths.GetProperty(path).GetProperty("post").TryGetProperty("security", out _));
        }
    }

    [Theory]
    [InlineData("/swagger/index.html")]
    [InlineData("/openapi/v1.json")]
    public async Task ProductionDoesNotExposeApiDocumentation(string path)
    {
        using var factory = new IdentityFactory("Production");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
