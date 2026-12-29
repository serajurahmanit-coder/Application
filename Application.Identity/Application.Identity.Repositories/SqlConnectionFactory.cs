using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

public sealed class SqlConnectionFactory : ISqlConnectionFactory
{
    private readonly string connectionString;

    public SqlConnectionFactory(IConfiguration configuration)
    {
        connectionString = configuration.GetConnectionString("IdentityDatabase")
            ?? throw new InvalidOperationException("Configure ConnectionStrings:IdentityDatabase before starting Application.Identity.");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:IdentityDatabase cannot be empty.");
        }
        _ = new SqlConnectionStringBuilder(connectionString);
    }

    public SqlConnection Create() => new(connectionString);
}
