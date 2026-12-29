using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

public interface ISqlConnectionFactory
{
    SqlConnection Create();
}
