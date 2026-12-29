using System.Data;
using Application.Identity.Models;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

public sealed class SqlMobileVerificationRepository(ISqlConnectionFactory connections) : IMobileVerificationRepository
{
    public async Task<bool> ReplaceAsync(Guid userId, EmailVerificationCode code, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand("""
            IF EXISTS (SELECT 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK)
                       WHERE Id = @Id AND IsActive = 1 AND IsDevelopmentMobileAccount = 1 AND MobileConfirmedAt IS NULL)
               AND NOT EXISTS (SELECT 1 FROM dbo.MobileVerificationCodes WITH (UPDLOCK, HOLDLOCK)
                               WHERE UserId = @Id AND SentAt > @Cutoff)
            BEGIN
                DELETE dbo.MobileVerificationCodes WHERE UserId = @Id;
                INSERT dbo.MobileVerificationCodes (UserId, CodeHash, ExpiresAt, SentAt)
                VALUES (@Id, @Hash, @ExpiresAt, @SentAt);
                SELECT CAST(1 AS bit);
            END
            ELSE SELECT CAST(0 AS bit);
            """, connection, transaction);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = userId;
        command.Parameters.Add("@Hash", SqlDbType.Char, 64).Value = code.CodeHash;
        command.Parameters.Add("@ExpiresAt", SqlDbType.DateTimeOffset).Value = code.ExpiresAt;
        command.Parameters.Add("@SentAt", SqlDbType.DateTimeOffset).Value = code.SentAt;
        command.Parameters.Add("@Cutoff", SqlDbType.DateTimeOffset).Value = cutoff;
        var replaced = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return replaced;
    }

    public async Task<bool> ConfirmAsync(Guid userId, string hash, DateTimeOffset now, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        // Both verification and resend acquire the user lock first, preventing lock-order deadlocks.
        using var command = new SqlCommand("""
            IF NOT EXISTS (SELECT 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK)
                           WHERE Id = @Id AND IsActive = 1 AND IsDevelopmentMobileAccount = 1 AND MobileConfirmedAt IS NULL)
                SELECT CAST(0 AS bit);
            ELSE
            BEGIN
                DECLARE @StoredHash char(64), @ExpiresAt datetimeoffset(7), @Attempts int;
                SELECT @StoredHash = CodeHash, @ExpiresAt = ExpiresAt, @Attempts = FailedAttempts
                FROM dbo.MobileVerificationCodes WITH (UPDLOCK, HOLDLOCK) WHERE UserId = @Id;
                IF @StoredHash IS NULL OR @ExpiresAt <= @Now OR @Attempts >= @MaxAttempts
                    SELECT CAST(0 AS bit);
                ELSE IF @StoredHash = @Hash
                BEGIN
                    UPDATE dbo.Users SET MobileConfirmedAt = @Now WHERE Id = @Id;
                    DELETE dbo.MobileVerificationCodes WHERE UserId = @Id;
                    SELECT CAST(1 AS bit);
                END
                ELSE
                BEGIN
                    UPDATE dbo.MobileVerificationCodes SET FailedAttempts = FailedAttempts + 1 WHERE UserId = @Id;
                    SELECT CAST(0 AS bit);
                END
            END;
            """, connection, transaction);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = userId;
        command.Parameters.Add("@Hash", SqlDbType.Char, 64).Value = hash;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@MaxAttempts", SqlDbType.Int).Value = maxAttempts;
        var confirmed = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return confirmed;
    }
}
