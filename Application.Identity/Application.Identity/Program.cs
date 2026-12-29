using System.Threading.RateLimiting;
using Application.Authentication;
using Application.Identity.Interfaces;
using IdentityUser = Application.Identity.Models.IdentityUser;
using Application.Identity.Repositories;
using Application.Identity.Security;
using Application.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.OpenApi;

var provisioning = args.Length is 2 or 3 && args[0] == "--provision-user";
var builder = WebApplication.CreateBuilder(provisioning ? [] : args);
builder.Services.AddControllers(options => options.Filters.Add<CurrentAccountFilter>());
builder.Services.AddScoped<CurrentAccountFilter>();
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Enter the access token returned by login."
        };
        return Task.CompletedTask;
    });
    options.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
            });
        }
        return Task.CompletedTask;
    });
});
builder.Services.AddProblemDetails();
builder.Services.AddHttpContextAccessor();
builder.Services.AddApplicationSecurity();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<PasswordHasherOptions>(options => options.IterationCount = 210_000);
builder.Services.AddSingleton<IPasswordHasher<IdentityUser>, PasswordHasher<IdentityUser>>();
builder.Services.AddSingleton<PasswordVerification>();
builder.Services.AddSingleton<IPasswordVerification>(services => services.GetRequiredService<PasswordVerification>());
builder.Services.AddSingleton<SqlConnectionFactory>();
builder.Services.AddSingleton<ISqlConnectionFactory>(services => services.GetRequiredService<SqlConnectionFactory>());
builder.Services.AddScoped<SqlIdentityRepository>();
builder.Services.AddScoped<IUserRepository>(services => services.GetRequiredService<SqlIdentityRepository>());
builder.Services.AddScoped<IRefreshTokenRepository>(services => services.GetRequiredService<SqlIdentityRepository>());
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();
builder.Services.AddSingleton<DevelopmentMobileOtp>();
builder.Services.AddSingleton<IDevelopmentMobileOtp>(services => services.GetRequiredService<DevelopmentMobileOtp>());
builder.Services.AddScoped<SqlMobileVerificationRepository>();
builder.Services.AddScoped<IMobileVerificationRepository>(services => services.GetRequiredService<SqlMobileVerificationRepository>());
builder.Services.AddScoped<SqlAdministrationRepository>();
builder.Services.AddScoped<IAdministrationRepository>(services => services.GetRequiredService<SqlAdministrationRepository>());
builder.Services.AddScoped<AdministrationService>();
builder.Services.AddScoped<IAdministrationService>(services => services.GetRequiredService<AdministrationService>());
builder.Services.AddScoped<SqlUserManagementRepository>();
builder.Services.AddScoped<IUserManagementRepository>(services => services.GetRequiredService<SqlUserManagementRepository>());
builder.Services.AddScoped<UserManagementService>();
builder.Services.AddScoped<IUserManagementService>(services => services.GetRequiredService<UserManagementService>());
builder.Services.AddScoped<IAccountNotificationSender, SmtpEmailSender>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Admin", policy => policy.RequireAuthenticatedUser().AddRequirements(new AdminRequirement()));
    options.AddPolicy("SuperAdmin", policy => policy.RequireAuthenticatedUser().AddRequirements(new SuperAdminRequirement()));
});
builder.Services.AddScoped<IAuthorizationHandler, AdminAuthorizationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, SuperAdminAuthorizationHandler>();
// SMTP settings are checked when sending, so the API still starts before email is configured.
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("Authentication", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("AuthenticationRateLimit").LogWarning("Authentication request rate limit exceeded.");
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many requests. Try again later.").ExecuteAsync(context.HttpContext);
    };
});

var app = builder.Build();
// Fail startup rather than allowing simulated OTP outside Development.
var developmentMobileOtp = app.Services.GetRequiredService<IDevelopmentMobileOtp>();
if (developmentMobileOtp.Enabled)
{
    app.Logger.LogWarning("DEVELOPMENT MOBILE OTP ENABLED: codes are returned on screen; no SMS is sent. Not for real users.");
}
// Validate the connection configuration at startup, without opening a connection.
_ = app.Services.GetRequiredService<ISqlConnectionFactory>();
if (provisioning)
{
    Environment.ExitCode = await UserProvisioning.RunAsync(args[1], args.Length == 3 ? args[2] : "User", app.Services);
    return;
}
app.UseExceptionHandler();
app.UseStatusCodePages(async context =>
{
    var response = context.HttpContext.Response;
    await Results.Problem(statusCode: response.StatusCode).ExecuteAsync(context.HttpContext);
});
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseRouting();
app.UseCors(ApiSecurityExtensions.CorsPolicy);
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<AdminActivityMiddleware>();
app.UseAuthorization();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("../openapi/v1.json", "Identity API v1"));
}
app.MapControllers();
app.Run();

public partial class Program;
