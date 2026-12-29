using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Application.Authentication;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Microsoft.IdentityModel.Tokens;

namespace Application.Identity.Security;

public sealed class TokenService(JwtSettings settings) : ITokenService
{
    public DateTimeOffset GetAccessTokenExpiresAt(DateTimeOffset now) =>
        DateTimeOffset.FromUnixTimeSeconds(now.AddMinutes(settings.AccessTokenMinutes).ToUnixTimeSeconds());

    public (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(IdentityUser user, DateTimeOffset now)
    {
        var expires = GetAccessTokenExpiresAt(now);
        var token = new JwtSecurityToken(
            issuer: settings.Issuer,
            audience: settings.Audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim(JwtRegisteredClaimNames.Iat, now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
                new Claim("ver", user.TokenVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer32)
            ],
            notBefore: now.UtcDateTime,
            expires: expires.UtcDateTime,
            signingCredentials: new SigningCredentials(settings.GetSecurityKey(), SecurityAlgorithms.HmacSha512));
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public string CreateRefreshToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    public string HashRefreshToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
