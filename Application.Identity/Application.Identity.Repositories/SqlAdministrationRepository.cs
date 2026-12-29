using System.Data;
using Application.Identity.Contracts;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

public sealed class SqlAdministrationRepository(ISqlConnectionFactory connections, IHttpContextAccessor? httpContextAccessor = null) : IAdministrationRepository
{
    public async Task<IReadOnlyList<string>> GetRolesAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        using var command = new SqlCommand("""
            SELECT r.Name FROM dbo.Roles r INNER JOIN dbo.UserRoles ur ON ur.RoleId = r.Id
            WHERE ur.UserId = @Id ORDER BY r.Name;
            """, connection);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var roles = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) roles.Add(reader.GetString(0));
        return roles;
    }

    public async Task<AdminSummary> GetSummaryAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        using var command = new SqlCommand("""
            SELECT COUNT(*),
                COALESCE(SUM(CASE WHEN a.UserId IS NOT NULL THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN a.UserId IS NULL THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN u.IsManagedAccount = 0 AND ((u.IsDevelopmentMobileAccount = 1 AND u.MobileConfirmedAt IS NULL)
                    OR (u.IsDevelopmentMobileAccount = 0 AND u.Email IS NOT NULL AND u.EmailConfirmedAt IS NULL))
                    THEN 1 ELSE 0 END), 0),
                (SELECT COUNT(*) FROM dbo.AdminActivity WHERE OccurredAt >= @Since)
            FROM dbo.Users u
            LEFT JOIN (SELECT DISTINCT ur.UserId FROM dbo.UserRoles ur INNER JOIN dbo.Roles r ON r.Id = ur.RoleId
                       WHERE r.Name IN (N'Admin', N'Super Admin')) a ON a.UserId = u.Id;
            """, connection);
        command.Parameters.Add("@Since", SqlDbType.DateTimeOffset).Value = now.AddHours(-24);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
    }

    public async Task<PagedResult<AdminUser>> GetUsersAsync(AdminUserQuery page, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        using var command = new SqlCommand("""
            SET NOCOUNT ON;
            WITH Directory AS (
                SELECT u.*, roles.RoleNames,
                    COALESCE(NULLIF(CONCAT_WS(N' ', NULLIF(u.FirstName, N''), NULLIF(u.MiddleName, N''), NULLIF(u.LastName, N'')), N''), u.UserId) AS DisplayName,
                    COALESCE(NULLIF(u.Email, N''), N'No email') AS DisplayEmail,
                    COALESCE(NULLIF(u.MobileNumber, N''), N'No mobile number') AS DisplayMobile,
                    CASE WHEN u.IsManagedAccount = 0 AND ((u.IsDevelopmentMobileAccount = 1 AND u.MobileConfirmedAt IS NULL)
                        OR (u.IsDevelopmentMobileAccount = 0 AND u.Email IS NOT NULL AND u.EmailConfirmedAt IS NULL))
                        THEN 1 ELSE 0 END AS Pending
                FROM dbo.Users u
                CROSS APPLY (SELECT COALESCE(STRING_AGG(r.Name, N', ') WITHIN GROUP (ORDER BY r.Name), N'No role') AS RoleNames
                    FROM dbo.UserRoles ur INNER JOIN dbo.Roles r ON r.Id = ur.RoleId WHERE ur.UserId = u.Id) roles
            ), Labels AS (
                SELECT d.*,
                    CASE WHEN IsActive = 0 THEN N'Disabled' WHEN LockoutEnd > @Now THEN N'Locked'
                        WHEN Pending = 1 THEN N'Verification pending' ELSE N'Active' END AS StatusLabel,
                    CASE WHEN IsManagedAccount = 1 THEN N'Admin-managed (contact unverified unless shown verified)'
                        WHEN IsDevelopmentMobileAccount = 1 THEN CASE WHEN MobileConfirmedAt IS NOT NULL THEN N'Mobile test only' ELSE N'Mobile test pending' END
                        WHEN EmailConfirmedAt IS NOT NULL THEN N'Email verified'
                        WHEN Pending = 1 THEN N'Email pending' ELSE N'Legacy account' END AS VerificationLabel
                FROM Directory d
            )
            SELECT l.*,
                CASE @SortBy WHEN N'name' THEN DisplayName WHEN N'contact' THEN DisplayEmail
                    WHEN N'role' THEN RoleNames WHEN N'status' THEN StatusLabel WHEN N'verification' THEN VerificationLabel END
                    COLLATE Latin1_General_100_CI_AS_SC AS SortKey
            INTO #MatchedUsers
            FROM Labels l
            WHERE @Search IS NULL OR EXISTS (
                SELECT 1 FROM (VALUES (UserId), (FirstName), (MiddleName), (LastName), (DisplayName),
                    (DisplayEmail), (DisplayMobile), (RoleNames), (StatusLabel), (VerificationLabel),
                    (CASE WHEN NULLIF(CONCAT_WS(N'', FirstName, MiddleName, LastName), N'') IS NULL THEN N'No name' END)) fields(Value)
                WHERE fields.Value COLLATE Latin1_General_100_CI_AS_SC LIKE @Search ESCAPE N'\'
            ) OR EXISTS (
                SELECT 1 FROM dbo.UserRoles ur INNER JOIN dbo.Roles r ON r.Id = ur.RoleId
                WHERE ur.UserId = l.Id AND (CASE WHEN r.Name = N'User' THEN N'General user' ELSE r.Name END)
                    COLLATE Latin1_General_100_CI_AS_SC LIKE @Search ESCAPE N'\'
            );
            SELECT COUNT(*) FROM #MatchedUsers;
            SELECT Id, UserId, Email, MobileNumber, IsActive, EmailConfirmedAt, MobileConfirmedAt,
                IsDevelopmentMobileAccount, LockoutEnd, RoleNames, IsManagedAccount, TokenVersion, FirstName, MiddleName, LastName
            FROM #MatchedUsers
            ORDER BY CASE WHEN @Direction = N'asc' THEN SortKey END ASC,
                CASE WHEN @Direction = N'desc' THEN SortKey END DESC,
                CASE WHEN @SortBy = N'contact' AND @Direction = N'asc' THEN DisplayMobile COLLATE Latin1_General_100_CI_AS_SC END ASC,
                CASE WHEN @SortBy = N'contact' AND @Direction = N'desc' THEN DisplayMobile COLLATE Latin1_General_100_CI_AS_SC END DESC, Id ASC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            DROP TABLE #MatchedUsers;
            """, connection);
        AddPaging(command, page.Page, page.PageSize);
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@SortBy", SqlDbType.NVarChar, 20).Value = page.SortBy;
        command.Parameters.Add("@Direction", SqlDbType.NVarChar, 4).Value = page.SortDirection;
        command.Parameters.Add("@Search", SqlDbType.NVarChar, 402).Value = string.IsNullOrEmpty(page.Search)
            ? DBNull.Value : $"%{EscapeLike(page.Search)}%";
        var items = new List<AdminUser>();
        int total;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            total = reader.GetInt32(0);
            await reader.NextResultAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var emailVerified = !reader.IsDBNull(5);
                var mobileVerified = !reader.IsDBNull(6);
                var mobileTest = reader.GetBoolean(7);
                items.Add(new(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetBoolean(4), emailVerified, mobileVerified,
                    mobileTest, !reader.GetBoolean(10) && (mobileTest ? !mobileVerified : !reader.IsDBNull(2) && !emailVerified),
                    reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                    reader.GetString(9) == "No role" ? [] : reader.GetString(9).Split(", ", StringSplitOptions.RemoveEmptyEntries), reader.GetBoolean(10), reader.GetInt32(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetString(13),
                    reader.IsDBNull(14) ? null : reader.GetString(14)));
            }
        }
        return new(items, page.Page, page.PageSize, total);
    }

    public async Task<PagedResult<AdminActivity>> GetActivityAsync(AdminPageQuery page, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        using var command = new SqlCommand("""
            SELECT COUNT(*) FROM dbo.AdminActivity
            WHERE @UserId IS NULL OR ActorId = @UserId OR TargetUserId = @UserId;
            SELECT a.Id, a.ActorId, COALESCE(NULLIF(CONCAT_WS(N' ', u.FirstName, u.MiddleName, u.LastName), N''), u.UserId, CONVERT(nvarchar(36), a.ActorId)),
                   a.Action, a.Method, a.Endpoint, a.StatusCode, a.OccurredAt,
                   a.TargetUserId, COALESCE(NULLIF(CONCAT_WS(N' ', target.FirstName, target.MiddleName, target.LastName), N''), target.UserId), a.Details,
                   a.DeviceType, a.Browser, a.OperatingSystem, a.IpAddress, a.ApplicationHost, a.Location,
                   a.SessionId, a.Outcome, a.Reason, a.CorrelationId
            FROM dbo.AdminActivity a LEFT JOIN dbo.Users u ON u.Id = a.ActorId
                LEFT JOIN dbo.Users target ON target.Id = a.TargetUserId
            WHERE @UserId IS NULL OR a.ActorId = @UserId OR a.TargetUserId = @UserId
            ORDER BY a.OccurredAt DESC, a.Id DESC
            OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
            """, connection);
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = (object?)page.UserId ?? DBNull.Value;
        AddPaging(command, page);
        var items = new List<AdminActivity>();
        int total;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            await reader.ReadAsync(cancellationToken);
            total = reader.GetInt32(0);
            await reader.NextResultAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                items.Add(new(reader.GetInt64(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset>(7),
                    reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13), reader.IsDBNull(14) ? null : reader.GetString(14),
                    reader.IsDBNull(15) ? null : reader.GetString(15), reader.IsDBNull(16) ? null : reader.GetString(16),
                    reader.IsDBNull(17) ? null : reader.GetGuid(17), reader.IsDBNull(18) ? null : reader.GetString(18),
                    reader.IsDBNull(19) ? null : reader.GetString(19), reader.IsDBNull(20) ? null : reader.GetString(20)));
        }
        return new(items, page.Page, page.PageSize, total);
    }

    public async Task RecordRequestAsync(Guid actor, string method, string endpoint, int statusCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        using var command = new SqlCommand("""
            INSERT dbo.AdminActivity (ActorId, Action, Method, Endpoint, StatusCode, OccurredAt, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
            VALUES (@ActorId, N'AdminAccess', @Method, @Endpoint, @StatusCode, @Now, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
            """, connection);
        command.Parameters.Add("@ActorId", SqlDbType.UniqueIdentifier).Value = actor;
        command.Parameters.Add("@Method", SqlDbType.VarChar, 10).Value = method;
        command.Parameters.Add("@Endpoint", SqlDbType.NVarChar, 200).Value = endpoint;
        command.Parameters.Add("@StatusCode", SqlDbType.Int).Value = statusCode;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        AuditConnectionMetadata.Add(command, httpContextAccessor, statusCode);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private static void AddPaging(SqlCommand command, AdminPageQuery page) => AddPaging(command, page.Page, page.PageSize);

    private static void AddPaging(SqlCommand command, int page, int pageSize)
    {
        command.Parameters.Add("@Offset", SqlDbType.Int).Value = (page - 1) * pageSize;
        command.Parameters.Add("@PageSize", SqlDbType.Int).Value = pageSize;
    }
}
