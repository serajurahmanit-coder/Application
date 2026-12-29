namespace Application.Identity.Models;

public static class IdentityNormalization
{
    public static string NormalizeUserId(string userId) => userId.Trim().ToUpperInvariant();
}
