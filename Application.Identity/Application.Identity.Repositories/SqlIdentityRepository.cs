using System.Data;
using Application.Core.Repositories.Billing;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

public sealed class SqlIdentityRepository(ISqlConnectionFactory connections, IHttpContextAccessor? httpContextAccessor = null, TimeProvider? clock = null) : IUserRepository, IRefreshTokenRepository
{
    public Task<IdentityUser?> FindByUserIdAsync(string normalizedUserId, CancellationToken cancellationToken) =>
        FindUserAsync("NormalizedUserId = @Value", new SqlParameter("@Value", SqlDbType.NVarChar, 100) { Value = normalizedUserId }, cancellationToken);

    public Task<IdentityUser?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
        FindUserAsync("Id = @Value", new SqlParameter("@Value", SqlDbType.UniqueIdentifier) { Value = id }, cancellationToken);

    public Task<IdentityUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        FindUserAsync("NormalizedEmail = @Value", new SqlParameter("@Value", SqlDbType.NVarChar, 256) { Value = normalizedEmail }, cancellationToken);

    private async Task<IdentityUser?> FindUserAsync(string predicate, SqlParameter parameter, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        // The predicate is selected only by the methods above; input values are always parameters.
        using var command = new SqlCommand($"""
            SELECT Id, UserId, PasswordHash, IsActive, LockoutEnd, Email, MobileNumber, EmailConfirmedAt,
                   IsDevelopmentMobileAccount, MobileConfirmedAt, IsManagedAccount, TokenVersion, FirstName, MiddleName, LastName
            FROM dbo.Users WHERE {predicate};
            """, connection);
        command.Parameters.Add(parameter);
        IdentityUser? user;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            user = await reader.ReadAsync(cancellationToken) ? ReadAccount(reader) : null;
        if (user is null) return null;
        await ApplyBillingLifecycle(connection, user.Id, (clock ?? TimeProvider.System).GetUtcNow(), cancellationToken);
        // Reload the entire credential snapshot: never pair a pre-change password hash with a newer token version.
        await using var currentReader = await command.ExecuteReaderAsync(cancellationToken);
        return await currentReader.ReadAsync(cancellationToken) ? ReadAccount(currentReader) : null;
    }

    private static async Task ApplyBillingLifecycle(SqlConnection connection, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        await BillingLifecycle.EnsureAsync(connection, transaction, userId, now, ct);
        await transaction.CommitAsync(ct);
    }

    public async Task RecordFailureAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE dbo.Users
            SET FailedLoginCount = CASE WHEN LockoutEnd <= @Now THEN 1 ELSE FailedLoginCount + 1 END,
                LockoutEnd = CASE
                    WHEN (CASE WHEN LockoutEnd <= @Now THEN 1 ELSE FailedLoginCount + 1 END) >= 5
                    THEN DATEADD(minute, 15, @Now) ELSE NULL END
            WHERE Id = @Id AND IsActive = 1 AND (LockoutEnd IS NULL OR LockoutEnd <= @Now);
            INSERT dbo.AdminActivity (ActorId, Action, StatusCode, OccurredAt, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
            VALUES (@Id, N'LoginRejected', 401, @Now, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
            """;
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        AuditConnectionMetadata.Add(command, httpContextAccessor, 401, "IncorrectPassword");
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<LoginCompletion> CompleteLoginAsync(Guid id, string passwordHash, DateTimeOffset now, RefreshTokenRecord refreshToken, int expectedVersion, CancellationToken cancellationToken, bool replaceExistingSessions = false)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        await BillingLifecycle.EnsureAsync(connection, transaction, id, now, cancellationToken);
        using var command = new SqlCommand("""
            UPDATE dbo.Users SET FailedLoginCount = 0, LockoutEnd = NULL, PasswordHash = @PasswordHash,
                TokenVersion = TokenVersion + CASE WHEN @ReplaceExistingSessions = 1 THEN 1 ELSE 0 END
            WHERE Id = @Id AND IsActive = 1 AND TokenVersion = @ExpectedVersion AND (LockoutEnd IS NULL OR LockoutEnd <= @Now)
              AND (IsManagedAccount = 1 OR (IsDevelopmentMobileAccount = 1 AND MobileConfirmedAt IS NOT NULL)
                OR (IsDevelopmentMobileAccount = 0 AND (Email IS NULL OR EmailConfirmedAt IS NOT NULL)));
            """, connection, transaction);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@PasswordHash", SqlDbType.NVarChar, 512).Value = passwordHash;
        command.Parameters.Add("@ExpectedVersion", SqlDbType.Int).Value = expectedVersion;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@ReplaceExistingSessions", SqlDbType.Bit).Value = replaceExistingSessions;
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            await transaction.CommitAsync(cancellationToken);
            return LoginCompletion.Unavailable;
        }
        command.Parameters.Clear();
        // The user row is locked by the update above, so concurrent logins for one user are counted one at a time.
        // Only the User role is limited; other roles are never blocked.
        command.CommandText = """
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.UserRoles ur INNER JOIN dbo.Roles r ON r.Id = ur.RoleId WHERE ur.UserId = @UserId AND r.Name = N'User')
                AND (SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId = @UserId AND RevokedAt IS NULL AND ExpiresAt > @Now)
                    >= (SELECT MaxActiveSessions FROM dbo.Users WHERE Id = @UserId)
                THEN 1 ELSE 0 END AS bit);
            """;
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        if (replaceExistingSessions)
        {
            command.CommandText = "UPDATE dbo.RefreshSessions SET RevokedAt = @Now WHERE UserId = @UserId AND RevokedAt IS NULL;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        else if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
        {
            command.CommandText = """
                INSERT dbo.AdminActivity (ActorId, Action, StatusCode, OccurredAt, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
                VALUES (@UserId, N'LoginRejected', 409, @Now, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
                """;
            AuditConnectionMetadata.Add(command, httpContextAccessor, 409, "SessionLimitReached");
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return LoginCompletion.SessionLimitReached;
        }
        command.Parameters.Clear();
        command.CommandText = """
            INSERT dbo.RefreshSessions (Id, UserId, ExpiresAt, AccessTokenExpiresAt)
            VALUES (@FamilyId, @UserId, @ExpiresAt, @AccessTokenExpiresAt);
            INSERT dbo.RefreshTokens (TokenHash, SessionId) VALUES (@Hash, @FamilyId);
            IF @ReplaceExistingSessions = 1
                INSERT dbo.AdminActivity (ActorId, Action, StatusCode, OccurredAt, SessionId, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
                VALUES (@UserId, N'SessionsReplaced', 200, @Now, @FamilyId, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
            INSERT dbo.AdminActivity (ActorId, Action, StatusCode, OccurredAt, SessionId, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
            VALUES (@UserId, N'LoginSucceeded', 200, @Now, @FamilyId, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
            """;
        command.Parameters.Add("@ReplaceExistingSessions", SqlDbType.Bit).Value = replaceExistingSessions;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@FamilyId", SqlDbType.UniqueIdentifier).Value = refreshToken.FamilyId;
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@ExpiresAt", SqlDbType.DateTimeOffset).Value = refreshToken.ExpiresAt;
        command.Parameters.Add("@AccessTokenExpiresAt", SqlDbType.DateTimeOffset).Value = refreshToken.AccessTokenExpiresAt;
        command.Parameters.Add("@Hash", SqlDbType.Char, 64).Value = refreshToken.TokenHash;
        AuditConnectionMetadata.Add(command, httpContextAccessor, 200);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return LoginCompletion.Completed;
    }

    public async Task CreateAsync(IdentityUser user, string normalizedUserId, string roleName, EmailVerificationCode? verification, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand("""
            DECLARE @LockResult int;
            EXEC @LockResult = sys.sp_getapplock @Resource = N'Identity.UserManagement', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @LockResult < 0 THROW 50003, 'User management is busy. Retry shortly.', 1;
            IF @NormalizedEmail IS NOT NULL AND EXISTS (SELECT 1 FROM dbo.Users WHERE NormalizedEmail = @NormalizedEmail OR NormalizedUserId = @NormalizedEmail)
                THROW 50005, 'Email is already in use.', 1;
            IF EXISTS (SELECT 1 FROM dbo.Users WHERE NormalizedUserId = @NormalizedUserId OR NormalizedEmail = @NormalizedUserId)
                THROW 50004, 'User ID is already in use.', 1;
            INSERT dbo.Users (Id, UserId, NormalizedUserId, PasswordHash, IsActive, Email, NormalizedEmail, MobileNumber, EmailConfirmedAt,
                             IsDevelopmentMobileAccount, MobileConfirmedAt, CreatedAt, FirstName, MiddleName, LastName)
            VALUES (@Id, @UserId, @NormalizedUserId, @PasswordHash, @IsActive, @Email, @NormalizedEmail, @MobileNumber, @EmailConfirmedAt,
                    @IsDevelopmentMobileAccount, @MobileConfirmedAt, SYSDATETIMEOFFSET(), @FirstName, @MiddleName, @LastName);
            INSERT dbo.UserRoles (UserId, RoleId)
            SELECT @Id, Id FROM dbo.Roles WHERE Name = @RoleName;
            IF @@ROWCOUNT <> 1 THROW 50001, 'The requested role does not exist.', 1;
            IF @CodeHash IS NOT NULL
            BEGIN
                IF @IsDevelopmentMobileAccount = 1
                    INSERT dbo.MobileVerificationCodes (UserId, CodeHash, ExpiresAt, SentAt)
                    VALUES (@Id, @CodeHash, @CodeExpiresAt, @CodeSentAt);
                ELSE
                    INSERT dbo.EmailVerificationCodes (UserId, CodeHash, ExpiresAt, SentAt)
                    VALUES (@Id, @CodeHash, @CodeExpiresAt, @CodeSentAt);
            END;
            """, connection, transaction);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = user.Id;
        command.Parameters.Add("@UserId", SqlDbType.NVarChar, 100).Value = user.UserId;
        command.Parameters.Add("@NormalizedUserId", SqlDbType.NVarChar, 100).Value = normalizedUserId;
        command.Parameters.Add("@PasswordHash", SqlDbType.NVarChar, 512).Value = user.PasswordHash;
        command.Parameters.Add("@IsActive", SqlDbType.Bit).Value = user.IsActive;
        command.Parameters.Add("@Email", SqlDbType.NVarChar, 256).Value = (object?)user.Email ?? DBNull.Value;
        command.Parameters.Add("@NormalizedEmail", SqlDbType.NVarChar, 256).Value = user.Email is null ? DBNull.Value : NormalizeEmail(user.Email);
        command.Parameters.Add("@MobileNumber", SqlDbType.NVarChar, 16).Value = (object?)user.MobileNumber ?? DBNull.Value;
        command.Parameters.Add("@EmailConfirmedAt", SqlDbType.DateTimeOffset).Value = (object?)user.EmailConfirmedAt ?? DBNull.Value;
        command.Parameters.Add("@IsDevelopmentMobileAccount", SqlDbType.Bit).Value = user.IsDevelopmentMobileAccount;
        command.Parameters.Add("@MobileConfirmedAt", SqlDbType.DateTimeOffset).Value = (object?)user.MobileConfirmedAt ?? DBNull.Value;
        command.Parameters.Add("@FirstName", SqlDbType.NVarChar, 100).Value = (object?)user.FirstName ?? DBNull.Value;
        command.Parameters.Add("@MiddleName", SqlDbType.NVarChar, 100).Value = (object?)user.MiddleName ?? DBNull.Value;
        command.Parameters.Add("@LastName", SqlDbType.NVarChar, 100).Value = (object?)user.LastName ?? DBNull.Value;
        command.Parameters.Add("@RoleName", SqlDbType.NVarChar, 50).Value = roleName;
        command.Parameters.Add("@CodeHash", SqlDbType.Char, 64).Value = (object?)verification?.CodeHash ?? DBNull.Value;
        command.Parameters.Add("@CodeExpiresAt", SqlDbType.DateTimeOffset).Value = (object?)verification?.ExpiresAt ?? DBNull.Value;
        command.Parameters.Add("@CodeSentAt", SqlDbType.DateTimeOffset).Value = (object?)verification?.SentAt ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    public async Task<bool> ReplaceVerificationCodeAsync(Guid userId, EmailVerificationCode code, DateTimeOffset resendCutoff, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        // Lock the user row so concurrent resends serialize and honor the cooldown.
        using var command = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK)
                       WHERE Id = @UserId AND IsActive = 1 AND Email IS NOT NULL AND EmailConfirmedAt IS NULL)
               AND NOT EXISTS (SELECT 1 FROM dbo.EmailVerificationCodes WITH (UPDLOCK, HOLDLOCK)
                               WHERE UserId = @UserId AND SentAt > @Cutoff)
            BEGIN
                DELETE dbo.EmailVerificationCodes WHERE UserId = @UserId;
                INSERT dbo.EmailVerificationCodes (UserId, CodeHash, ExpiresAt, SentAt)
                VALUES (@UserId, @CodeHash, @ExpiresAt, @SentAt);
                SELECT CAST(1 AS bit);
            END
            ELSE
                SELECT CAST(0 AS bit);
            """, connection, transaction);
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = userId;
        command.Parameters.Add("@Cutoff", SqlDbType.DateTimeOffset).Value = resendCutoff;
        command.Parameters.Add("@CodeHash", SqlDbType.Char, 64).Value = code.CodeHash;
        command.Parameters.Add("@ExpiresAt", SqlDbType.DateTimeOffset).Value = code.ExpiresAt;
        command.Parameters.Add("@SentAt", SqlDbType.DateTimeOffset).Value = code.SentAt;
        var replaced = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return replaced;
    }

    public async Task DeleteVerificationCodeAsync(Guid userId, string codeHash, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        using var command = new SqlCommand("DELETE dbo.EmailVerificationCodes WHERE UserId = @UserId AND CodeHash = @CodeHash;", connection);
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = userId;
        command.Parameters.Add("@CodeHash", SqlDbType.Char, 64).Value = codeHash;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> ConfirmEmailAsync(Guid userId, string codeHash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand("""
            DECLARE @StoredHash char(64), @ExpiresAt datetimeoffset(7), @Attempts int;
            SELECT @StoredHash = CodeHash, @ExpiresAt = ExpiresAt, @Attempts = FailedAttempts
            FROM dbo.EmailVerificationCodes WITH (UPDLOCK, HOLDLOCK) WHERE UserId = @UserId;
            IF @StoredHash IS NULL OR @ExpiresAt <= @Now OR @Attempts >= @MaxAttempts
                SELECT CAST(0 AS bit);
            ELSE IF @StoredHash = @CodeHash
            BEGIN
                UPDATE dbo.Users SET EmailConfirmedAt = @Now WHERE Id = @UserId AND EmailConfirmedAt IS NULL;
                DELETE dbo.EmailVerificationCodes WHERE UserId = @UserId;
                SELECT CAST(1 AS bit);
            END
            ELSE
            BEGIN
                UPDATE dbo.EmailVerificationCodes SET FailedAttempts = FailedAttempts + 1 WHERE UserId = @UserId;
                SELECT CAST(0 AS bit);
            END
            """, connection, transaction);
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = userId;
        command.Parameters.Add("@CodeHash", SqlDbType.Char, 64).Value = codeHash;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@MaxAttempts", SqlDbType.Int).Value = maxAttempts;
        var confirmed = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return confirmed;
    }

    public async Task<RefreshResult> RotateAsync(string currentHash, string replacementHash, DateTimeOffset now, DateTimeOffset replacementAccessExpiresAt, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        var sessionId = await FindSessionAsync(connection, currentHash, cancellationToken);
        if (sessionId is null)
        {
            return new(RefreshStatus.Invalid);
        }
        using (var ownerCommand = new SqlCommand("SELECT UserId FROM dbo.RefreshSessions WHERE Id=@Session", connection))
        {
            ownerCommand.Parameters.Add("@Session", SqlDbType.UniqueIdentifier).Value = sessionId.Value;
            if (await ownerCommand.ExecuteScalarAsync(cancellationToken) is not Guid owner) return new(RefreshStatus.Invalid);
            // Commit expiry even if this refresh is too early, revoked or invalid; rotation below uses the same timestamp.
            await ApplyBillingLifecycle(connection, owner, now, cancellationToken);
        }

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand("""
            DECLARE @Owner uniqueidentifier = (SELECT UserId FROM dbo.RefreshSessions WHERE Id = @SessionId);
            DECLARE @Version int;
            SELECT @Version = TokenVersion FROM dbo.Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = @Owner;
            SELECT u.Id, u.UserId, u.PasswordHash, u.IsActive, u.LockoutEnd,
                   s.ExpiresAt, s.RevokedAt, s.AccessTokenExpiresAt,
                   u.IsDevelopmentMobileAccount, u.MobileConfirmedAt, u.IsManagedAccount, u.TokenVersion
            FROM dbo.RefreshSessions s WITH (UPDLOCK, HOLDLOCK)
            INNER JOIN dbo.Users u ON u.Id = s.UserId
            WHERE s.Id = @SessionId;
            """, connection, transaction);
        command.Parameters.Add("@SessionId", SqlDbType.UniqueIdentifier).Value = sessionId.Value;
        IdentityUser user;
        DateTimeOffset expiresAt;
        DateTimeOffset accessTokenExpiresAt;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return new(RefreshStatus.Invalid);
            }
            user = ReadUser(reader) with
            {
                IsDevelopmentMobileAccount = reader.GetBoolean(8),
                MobileConfirmedAt = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                IsManagedAccount = reader.GetBoolean(10),
                TokenVersion = reader.GetInt32(11)
            };
            expiresAt = reader.GetFieldValue<DateTimeOffset>(5);
            if (!reader.IsDBNull(6) || reader.IsDBNull(7) || expiresAt <= now || !user.IsActive || user.LockoutEnd > now
                || user.MobileVerificationPending)
            {
                return new(RefreshStatus.Invalid);
            }
            accessTokenExpiresAt = reader.GetFieldValue<DateTimeOffset>(7);
        }

        // Lock the session before inspecting a token so rotation, replay and logout serialize per family.
        command.CommandText = "SELECT ConsumedAt FROM dbo.RefreshTokens WHERE TokenHash = @Hash AND SessionId = @SessionId;";
        command.Parameters.Add("@Hash", SqlDbType.Char, 64).Value = currentHash;
        var consumedAt = await command.ExecuteScalarAsync(cancellationToken);
        if (consumedAt is null)
        {
            return new(RefreshStatus.Invalid);
        }
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        if (consumedAt is not DBNull)
        {
            command.CommandText = "UPDATE dbo.RefreshSessions SET RevokedAt = @Now WHERE Id = @SessionId;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(RefreshStatus.Reused);
        }
        if (now < accessTokenExpiresAt)
        {
            return new(RefreshStatus.TooEarly);
        }

        command.CommandText = """
            UPDATE dbo.RefreshTokens SET ConsumedAt = @Now WHERE TokenHash = @Hash;
            INSERT dbo.RefreshTokens (TokenHash, SessionId) VALUES (@ReplacementHash, @SessionId);
            UPDATE dbo.RefreshSessions SET AccessTokenExpiresAt = @AccessTokenExpiresAt WHERE Id = @SessionId;
            INSERT dbo.AdminActivity (ActorId, Action, StatusCode, OccurredAt, SessionId, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
            VALUES (@ActorId, N'TokenRefreshed', 200, @Now, @SessionId, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
            """;
        command.Parameters.Add("@ActorId", SqlDbType.UniqueIdentifier).Value = user.Id;
        command.Parameters.Add("@ReplacementHash", SqlDbType.Char, 64).Value = replacementHash;
        command.Parameters.Add("@AccessTokenExpiresAt", SqlDbType.DateTimeOffset).Value = replacementAccessExpiresAt;
        AuditConnectionMetadata.Add(command, httpContextAccessor, 200);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(RefreshStatus.Success, user, expiresAt);
    }

    public async Task<bool> RevokeAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        var sessionId = await FindSessionAsync(connection, tokenHash, cancellationToken);
        if (sessionId is null)
        {
            return false;
        }
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand("""
            DECLARE @Owner uniqueidentifier = (SELECT UserId FROM dbo.RefreshSessions WHERE Id = @SessionId);
            DECLARE @Version int;
            SELECT @Version = TokenVersion FROM dbo.Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = @Owner;
            DECLARE @Revoked TABLE (UserId uniqueidentifier);
            UPDATE dbo.RefreshSessions SET RevokedAt = @Now
                OUTPUT inserted.UserId INTO @Revoked
                WHERE Id = @SessionId AND RevokedAt IS NULL;
            INSERT dbo.AdminActivity (ActorId, Action, StatusCode, OccurredAt, SessionId, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
                SELECT v.UserId, N'Logout', 204, @Now, @SessionId, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId FROM @Revoked v;
            SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM @Revoked) THEN 1 ELSE 0 END AS bit);
            """, connection, transaction);
        command.Parameters.Add("@SessionId", SqlDbType.UniqueIdentifier).Value = sessionId.Value;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        AuditConnectionMetadata.Add(command, httpContextAccessor, 204);
        var revoked = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return revoked;
    }

    private static async Task<Guid?> FindSessionAsync(SqlConnection connection, string hash, CancellationToken cancellationToken)
    {
        using var command = new SqlCommand("SELECT SessionId FROM dbo.RefreshTokens WHERE TokenHash = @Hash;", connection);
        command.Parameters.Add("@Hash", SqlDbType.Char, 64).Value = hash;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is Guid id ? id : null;
    }

    private static IdentityUser ReadUser(SqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4));

    private static IdentityUser ReadAccount(SqlDataReader reader) => ReadUser(reader) with
    {
        Email = reader.IsDBNull(5) ? null : reader.GetString(5),
        MobileNumber = reader.IsDBNull(6) ? null : reader.GetString(6),
        EmailConfirmedAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
        IsDevelopmentMobileAccount = reader.GetBoolean(8),
        MobileConfirmedAt = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
        IsManagedAccount = reader.GetBoolean(10),
        TokenVersion = reader.GetInt32(11),
        FirstName = reader.IsDBNull(12) ? null : reader.GetString(12),
        MiddleName = reader.IsDBNull(13) ? null : reader.GetString(13),
        LastName = reader.IsDBNull(14) ? null : reader.GetString(14)
    };
}
