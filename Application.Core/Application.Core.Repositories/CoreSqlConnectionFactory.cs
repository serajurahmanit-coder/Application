using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Repositories;

public sealed class CoreSqlConnectionFactory : ICoreSqlConnectionFactory
{
    private readonly string connectionString;

    public CoreSqlConnectionFactory(IConfiguration configuration)
    {
        connectionString = configuration.GetConnectionString("CoreDatabase")
            ?? throw new InvalidOperationException("Configure ConnectionStrings:CoreDatabase before starting Application.CoreAPI.");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:CoreDatabase cannot be empty.");
        _ = new SqlConnectionStringBuilder(connectionString);
    }

    public SqlConnection Create() => new(connectionString);
}
