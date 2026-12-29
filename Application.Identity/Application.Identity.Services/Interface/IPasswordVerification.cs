using Microsoft.AspNetCore.Identity;
using IdentityUser = Application.Identity.Models.IdentityUser;

namespace Application.Identity.Services;

public interface IPasswordVerification
{
    PasswordVerificationResult Verify(IdentityUser? user, string password);
}
