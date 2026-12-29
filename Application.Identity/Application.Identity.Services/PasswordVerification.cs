using System.Security.Cryptography;
using IdentityUser = Application.Identity.Models.IdentityUser;
using Microsoft.AspNetCore.Identity;
using Application.Identity.Services;

namespace Application.Identity.Security;

public sealed class PasswordVerification(IPasswordHasher<IdentityUser> hasher) : IPasswordVerification
{
    private readonly IdentityUser dummyUser = new(Guid.Empty, "", "", false, null);
    private readonly string dummyHash = hasher.HashPassword(
        new IdentityUser(Guid.Empty, "", "", false, null), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    public PasswordVerificationResult Verify(IdentityUser? user, string password) =>
        hasher.VerifyHashedPassword(user ?? dummyUser, user?.PasswordHash ?? dummyHash, password);
}
