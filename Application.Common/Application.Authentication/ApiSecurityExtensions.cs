using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Application.Authentication;

public sealed class JwtSettings
{
    public string Issuer { get; init; } = "";
    public string Audience { get; init; } = "";
    public string SigningKey { get; init; } = "";
    public int AccessTokenMinutes { get; init; } = 1;

    public SymmetricSecurityKey GetSecurityKey() => new(Convert.FromBase64String(SigningKey));

    public TokenValidationParameters CreateValidationParameters() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = Issuer,
        ValidateAudience = true,
        ValidAudience = Audience,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = GetSecurityKey(),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha512],
        ClockSkew = TimeSpan.Zero,
        NameClaimType = "sub"
    };
}

public sealed class CorsSettings
{
    public string[] AllowedOrigins { get; init; } = [];
}

public static class ApiSecurityExtensions
{
    public const string CorsPolicy = "Frontend";

    public static IServiceCollection AddApplicationSecurity(this IServiceCollection services)
    {
        services.AddOptions<JwtSettings>().BindConfiguration("Jwt")
            .Validate(jwt => !string.IsNullOrWhiteSpace(jwt.Issuer) && !string.IsNullOrWhiteSpace(jwt.Audience)
                && jwt.AccessTokenMinutes is >= 1 and <= 30,
                "Configure Jwt:Issuer, Jwt:Audience and Jwt:AccessTokenMinutes (1-30).")
            .Validate(jwt => HasStrongKey(jwt.SigningKey),
                "Jwt:SigningKey must be a Base64-encoded random key of at least 64 bytes.")
            .ValidateOnStart();
        services.AddOptions<CorsSettings>().BindConfiguration("Cors")
            .Validate(cors => cors.AllowedOrigins.All(IsExactOrigin),
                "Cors:AllowedOrigins must contain exact HTTP(S) origins without trailing slashes or wildcards.")
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<JwtSettings>>().Value);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<JwtSettings>((options, jwt) =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = jwt.CreateValidationParameters();
        });
        services.AddAuthorization();
        services.AddCors();
        services.AddOptions<CorsOptions>().Configure<IOptions<CorsSettings>>((options, settings) =>
            options.AddPolicy(CorsPolicy, policy =>
            {
                var origins = settings.Value.AllowedOrigins;
                if (origins.Length > 0)
                {
                    policy.WithOrigins(origins).WithHeaders("Authorization", "Content-Type").WithMethods("GET", "POST");
                }
            }));
        return services;
    }

    private static bool HasStrongKey(string key)
    {
        var buffer = new byte[key.Length];
        return Convert.TryFromBase64String(key, buffer, out var bytesWritten) && bytesWritten >= 64;
    }

    private static bool IsExactOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo) && uri.AbsolutePath == "/"
        && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && !origin.EndsWith('/') && !origin.Contains('*');
}
