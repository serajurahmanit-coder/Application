using IdentityUser = Application.Identity.Models.IdentityUser;
using Application.Identity.Repositories;
using Application.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Application.Identity.Tests;

public sealed class SqlDatabaseFixture : IAsyncLifetime
{
    private readonly string databaseName = $"ApplicationIdentityTests_{Guid.NewGuid():N}";
    private readonly string masterConnectionString;
    public string ConnectionString { get; }
    public const string Password = "Integration-test-password!42";

    public SqlDatabaseFixture()
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("APPLICATION_IDENTITY_TEST_SQL")
            ?? @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Encrypt=false")
        {
            InitialCatalog = "master",
            Pooling = false
        };
        masterConnectionString = builder.ConnectionString;
        builder.InitialCatalog = databaseName;
        ConnectionString = builder.ConnectionString;
    }

    public async Task InitializeAsync()
    {
        await using var master = new SqlConnection(masterConnectionString);
        await master.OpenAsync();
        using var create = new SqlCommand($"CREATE DATABASE [{databaseName}];", master);
        await create.ExecuteNonQueryAsync();
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        using var schema = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "001_CreateIdentitySchema.sql")), connection);
        await schema.ExecuteNonQueryAsync();
        // Re-running the delivered migrations must be safe.
        await schema.ExecuteNonQueryAsync();
        using var refreshMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "002_RefreshAfterAccessExpiry.sql")), connection);
        await refreshMigration.ExecuteNonQueryAsync();
        await refreshMigration.ExecuteNonQueryAsync();
        using var emailMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "003_EmailVerification.sql")), connection);
        await emailMigration.ExecuteNonQueryAsync();
        await emailMigration.ExecuteNonQueryAsync();
        using var mobileMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "004_DevelopmentMobileOtp.sql")), connection);
        await mobileMigration.ExecuteNonQueryAsync();
        await mobileMigration.ExecuteNonQueryAsync();
        using var adminMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "005_AdminActivity.sql")), connection);
        await adminMigration.ExecuteNonQueryAsync();
        await adminMigration.ExecuteNonQueryAsync();
        using var managementMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "006_UserManagement.sql")), connection);
        await managementMigration.ExecuteNonQueryAsync();
        await managementMigration.ExecuteNonQueryAsync();
        using var namesMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "007_UserNames.sql")), connection);
        await namesMigration.ExecuteNonQueryAsync();
        await namesMigration.ExecuteNonQueryAsync();
        using var metadataMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "008_ActivityConnectionMetadata.sql")), connection);
        await metadataMigration.ExecuteNonQueryAsync();
        await metadataMigration.ExecuteNonQueryAsync();
        using var deviceLimitMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "009_DeviceLimit.sql")), connection);
        await deviceLimitMigration.ExecuteNonQueryAsync();
        await deviceLimitMigration.ExecuteNonQueryAsync();
        using var billingMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "010_Billing.sql")), connection);
        await billingMigration.ExecuteNonQueryAsync();
        await billingMigration.ExecuteNonQueryAsync();
        using var roleMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "011_RolesAndPermissions.sql")), connection);
        await roleMigration.ExecuteNonQueryAsync();
        await roleMigration.ExecuteNonQueryAsync();
        using var businessMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "012_BusinessModules.sql")), connection);
        await businessMigration.ExecuteNonQueryAsync();
        await businessMigration.ExecuteNonQueryAsync();
        using var paymentMigration = new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "013_Razorpay.sql")), connection);
        await paymentMigration.ExecuteNonQueryAsync();
        await paymentMigration.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await using var master = new SqlConnection(masterConnectionString);
        await master.OpenAsync();
        using var drop = new SqlCommand($"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];", master);
        await drop.ExecuteNonQueryAsync();
    }

    public SqlIdentityRepository Repository()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:IdentityDatabase"] = ConnectionString
        }).Build();
        return new SqlIdentityRepository(new SqlConnectionFactory(configuration));
    }

    public Task<Application.Core.Models.Billing.BillingAccount> StartTrialAsync(Guid userId) =>
        BillingStore.Create(ConnectionString, TimeProvider.System).Trial(userId, false, CancellationToken.None);

    public async Task<IdentityUser> CreateUserAsync(bool active = true, string roleName = "User")
    {
        var user = new IdentityUser(Guid.NewGuid(), $"user-{Guid.NewGuid():N}", "", active, null);
        var hasher = new PasswordHasher<IdentityUser>();
        user = user with { PasswordHash = hasher.HashPassword(user, Password) };
        await Repository().CreateAsync(user, AuthenticationService.NormalizeUserId(user.UserId), roleName, null, CancellationToken.None);
        return user;
    }

    public async Task<string[]> GetRoleNamesAsync(Guid userId)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand("SELECT r.Name FROM dbo.Roles AS r INNER JOIN dbo.UserRoles AS ur ON ur.RoleId = r.Id WHERE ur.UserId = @Id ORDER BY r.Name;", connection);
        command.Parameters.Add("@Id", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
        await using var reader = await command.ExecuteReaderAsync();
        var roles = new List<string>();
        while (await reader.ReadAsync()) roles.Add(reader.GetString(0));
        return roles.ToArray();
    }

    public async Task ExecuteAsync(string sql, Guid userId)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        using var command = new SqlCommand(sql, connection);
        command.Parameters.Add("@Id", System.Data.SqlDbType.UniqueIdentifier).Value = userId;
        await command.ExecuteNonQueryAsync();
    }
}
