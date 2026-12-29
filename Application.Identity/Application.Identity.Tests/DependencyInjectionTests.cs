using System.Security.Cryptography;
using Application.Core.Repositories;
using Application.Core.Repositories.Billing;
using Application.Core.Services.Billing;
using Application.CoreAPI.Controllers;
using Application.Identity.Controllers;
using Application.Identity.Interfaces;
using Application.Identity.Repositories;
using Application.Identity.Security;
using Application.Identity.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Application.Identity.Tests;

public sealed class DependencyInjectionTests
{
    private sealed class ApiFactory<TEntryPoint>(string databaseKey) : WebApplicationFactory<TEntryPoint> where TEntryPoint : class
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [databaseKey] = "Server=localhost;Database=Test;Integrated Security=true;Encrypt=false",
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience",
                ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            }));
        }
    }

    [Fact]
    public void IdentityInterfacesResolveToTheirRegisteredInstancesWithCorrectLifetimes()
    {
        using var factory = new ApiFactory<AuthController>("ConnectionStrings:IdentityDatabase");
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        Assert.Same(services.GetRequiredService<SqlConnectionFactory>(), services.GetRequiredService<ISqlConnectionFactory>());
        Assert.Same(services.GetRequiredService<PasswordVerification>(), services.GetRequiredService<IPasswordVerification>());
        Assert.Same(services.GetRequiredService<DevelopmentMobileOtp>(), services.GetRequiredService<IDevelopmentMobileOtp>());
        Assert.Same(services.GetRequiredService<SqlIdentityRepository>(), services.GetRequiredService<IUserRepository>());
        Assert.Same(services.GetRequiredService<SqlIdentityRepository>(), services.GetRequiredService<IRefreshTokenRepository>());
        Assert.Same(services.GetRequiredService<SqlAdministrationRepository>(), services.GetRequiredService<IAdministrationRepository>());
        Assert.Same(services.GetRequiredService<SqlMobileVerificationRepository>(), services.GetRequiredService<IMobileVerificationRepository>());
        Assert.Same(services.GetRequiredService<SqlUserManagementRepository>(), services.GetRequiredService<IUserManagementRepository>());
        Assert.Same(services.GetRequiredService<AdministrationService>(), services.GetRequiredService<IAdministrationService>());
        Assert.Same(services.GetRequiredService<UserManagementService>(), services.GetRequiredService<IUserManagementService>());
        Assert.IsType<AuthenticationService>(services.GetRequiredService<IAuthenticationService>());

        using var otherScope = factory.Services.CreateScope();
        Assert.NotSame(services.GetRequiredService<IAdministrationRepository>(), otherScope.ServiceProvider.GetRequiredService<IAdministrationRepository>());
        Assert.NotSame(services.GetRequiredService<IUserManagementService>(), otherScope.ServiceProvider.GetRequiredService<IUserManagementService>());
        Assert.Same(services.GetRequiredService<ISqlConnectionFactory>(), otherScope.ServiceProvider.GetRequiredService<ISqlConnectionFactory>());
    }

    [Fact]
    public void CoreInterfacesResolveWithCorrectLifetimes()
    {
        using var factory = new ApiFactory<WeatherForecastController>("ConnectionStrings:CoreDatabase");
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        Assert.Same(services.GetRequiredService<CoreSqlConnectionFactory>(), services.GetRequiredService<ICoreSqlConnectionFactory>());
        Assert.IsType<SqlBillingRepository>(services.GetRequiredService<IBillingRepository>());
        Assert.IsType<BillingService>(services.GetRequiredService<IBillingService>());

        using var otherScope = factory.Services.CreateScope();
        Assert.NotSame(services.GetRequiredService<IBillingRepository>(), otherScope.ServiceProvider.GetRequiredService<IBillingRepository>());
        Assert.Same(services.GetRequiredService<ICoreSqlConnectionFactory>(), otherScope.ServiceProvider.GetRequiredService<ICoreSqlConnectionFactory>());
    }
}
