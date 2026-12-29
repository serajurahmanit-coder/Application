using Application.Authentication;
using Application.Core.Repositories;
using Application.Core.Repositories.Billing;
using Application.Core.Repositories.Business;
using Application.Core.Services.Billing;
using Application.Core.Services.Business;
using Application.CoreAPI.Controllers;
using Application.CoreAPI.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers(options => options.Filters.Add<IdentityAccountFilter>());
builder.Services.AddScoped<IdentityAccountFilter>();
builder.Services.AddHttpClient("IdentityAccount", client =>
{
    var address = builder.Configuration["IdentityApi:BaseUrl"];
    if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
        || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        throw new InvalidOperationException("Configure IdentityApi:BaseUrl with the trusted HTTPS Identity API address.");
    client.BaseAddress = uri;
    client.Timeout = TimeSpan.FromSeconds(5);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    return new RazorpaySettings(config["Razorpay:KeyId"], config["Razorpay:KeySecret"], config["Razorpay:WebhookSecret"]);
});
builder.Services.AddHttpClient<IRazorpayGateway, RazorpayGateway>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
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
            Description = "Enter the access token returned by the Identity API login."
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
builder.Services.AddApplicationSecurity();
var policies = builder.Services.AddAuthorizationBuilder();
policies.AddPolicy(CoreAuthorization.AdminPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement("Super Admin")));
policies.AddPolicy(CoreAuthorization.CustomersPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement("Super Admin", "Manager")));
policies.AddPolicy(CoreAuthorization.TicketsPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement("Super Admin", "Support", "User")));
policies.AddPolicy(CoreAuthorization.ResolveTicketsPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement("Super Admin", "Support")));
policies.AddPolicy(CoreAuthorization.ReportsPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement("Super Admin", "Accountant")));
policies.AddPolicy(CoreAuthorization.UserPolicy, p => p.RequireAuthenticatedUser().AddRequirements(new AdminRequirement("Super Admin", "User")));
builder.Services.AddScoped<IAuthorizationHandler, AdminAuthorizationHandler>();

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CoreSqlConnectionFactory>();
builder.Services.AddSingleton<ICoreSqlConnectionFactory>(services => services.GetRequiredService<CoreSqlConnectionFactory>());
builder.Services.AddScoped<IBillingRepository, SqlBillingRepository>();
builder.Services.AddScoped<ICheckoutRepository, SqlCheckoutRepository>();
builder.Services.AddScoped<IBillingService, BillingService>();
builder.Services.AddScoped<ICheckoutService, CheckoutService>();
builder.Services.AddScoped<IBusinessRepository, SqlBusinessRepository>();
builder.Services.AddScoped<IBusinessService, BusinessService>();
builder.Services.AddScoped<BillingProblemFilter>();

var app = builder.Build();
_ = app.Services.GetRequiredService<ICoreSqlConnectionFactory>();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("../openapi/v1.json", "Core API v1"));
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseCors(ApiSecurityExtensions.CorsPolicy);
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
