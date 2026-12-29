using Application.Identity.Interfaces;
using IdentityUser = Application.Identity.Models.IdentityUser;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Services;

public static class UserProvisioning
{
    public static async Task<int> RunAsync(string userId, string roleName, IServiceProvider services)
    {
        userId = userId.Trim();
        roleName = roleName.Trim();
        if (userId.Length is < 1 or > 100 || roleName.Length is < 1 or > 50 || Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Use an interactive console, a user ID of 1-100 characters, and a role name of 1-50 characters.");
            return 1;
        }
        Console.Write("Password (12-1024 characters): ");
        var password = ReadPassword();
        Console.Write("Confirm password: ");
        var confirmation = ReadPassword();
        if (password.Length is < 12 or > 1024 || password != confirmation)
        {
            Console.Error.WriteLine("Passwords must match and contain 12-1024 characters.");
            return 1;
        }
        using var scope = services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<IdentityUser>>();
        var repository = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = new IdentityUser(Guid.NewGuid(), userId, "", true, null);
        user = user with { PasswordHash = hasher.HashPassword(user, password) };
        try
        {
            await repository.CreateAsync(user, AuthenticationService.NormalizeUserId(userId), roleName, null, CancellationToken.None);
        }
        catch (SqlException exception) when (exception.Number is 50004 or 50005 or 2601 or 2627)
        {
            Console.Error.WriteLine("That user ID already exists.");
            return 1;
        }
        catch (SqlException exception) when (exception.Number == 50001)
        {
            Console.Error.WriteLine($"Role '{roleName}' does not exist.");
            return 1;
        }
        Console.WriteLine($"User created with role '{roleName}'.");
        return 0;
    }

    private static string ReadPassword()
    {
        var password = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return password.ToString();
            }
            if (key.Key == ConsoleKey.Backspace && password.Length > 0)
            {
                password.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }
    }
}
