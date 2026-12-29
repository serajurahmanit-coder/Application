using Application.Identity.Models;

namespace Application.Identity.Interfaces;

public interface ITokenService
{
    DateTimeOffset GetAccessTokenExpiresAt(DateTimeOffset now);
    (string Token, DateTimeOffset ExpiresAt) CreateAccessToken(IdentityUser user, DateTimeOffset now);
    string CreateRefreshToken();
    string HashRefreshToken(string token);
}
