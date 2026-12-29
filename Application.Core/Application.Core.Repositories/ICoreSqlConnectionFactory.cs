using Microsoft.Data.SqlClient;

namespace Application.Core.Repositories;

public interface ICoreSqlConnectionFactory
{
    SqlConnection Create();
}
