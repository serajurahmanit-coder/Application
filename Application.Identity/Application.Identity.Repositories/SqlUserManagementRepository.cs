using System.Data;
using Application.Identity.Contracts;
using Application.Identity.Interfaces;
using Application.Identity.Models;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Repositories;

public sealed class SqlUserManagementRepository(ISqlConnectionFactory connections, IDevelopmentMobileOtp mobileOtp, IHttpContextAccessor? httpContextAccessor = null) : IUserManagementRepository
{
    public async Task<ManagementResult> SaveAsync(Guid actor, Guid target, ManagedUserRequest? user,
        string? passwordHash, string operation, int expectedVersion, DateTimeOffset now, CancellationToken cancellationToken, string? loginUserId = null)
    {
        if (operation is not ("Create" or "Update" or "Reset" or "Deactivate")) throw new ArgumentOutOfRangeException(nameof(operation));
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        // Serialize management writes to enforce the last-admin invariant under concurrent requests.
        using var command = new SqlCommand("""
            DECLARE @LockResult int;
            EXEC @LockResult = sys.sp_getapplock @Resource = N'Identity.UserManagement', @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @LockResult < 0 THROW 50003, 'User management is busy. Retry shortly.', 1;
            IF NOT EXISTS (SELECT 1 FROM dbo.Users u JOIN dbo.UserRoles ur ON ur.UserId = u.Id JOIN dbo.Roles r ON r.Id = ur.RoleId
                           WHERE u.Id = @Actor AND u.IsActive = 1 AND r.Name IN (N'Admin', N'Super Admin') AND (u.LockoutEnd IS NULL OR u.LockoutEnd <= @Now))
                SELECT 3;
            ELSE IF NOT EXISTS (SELECT 1 FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id = ur.RoleId
                                WHERE ur.UserId = @Actor AND r.Name = N'Super Admin')
                AND (@Role = N'Super Admin' OR EXISTS (SELECT 1 FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id = ur.RoleId
                                                       WHERE ur.UserId = @Target AND r.Name = N'Super Admin'))
                SELECT 3;
            ELSE IF @Operation <> N'Create' AND NOT EXISTS (SELECT 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = @Target)
                SELECT 1;
            ELSE IF @Operation <> N'Create' AND EXISTS (SELECT 1 FROM dbo.Users WHERE Id = @Target AND TokenVersion <> @ExpectedVersion)
                SELECT 4;
            ELSE IF @Operation IN (N'Create', N'Update') AND EXISTS
                (SELECT 1 FROM dbo.Users WHERE Id <> @Target AND (NormalizedUserId = @NormalizedEmail OR NormalizedEmail = @NormalizedEmail))
                SELECT 5;
            ELSE IF @Operation = N'Create' AND EXISTS
                (SELECT 1 FROM dbo.Users WHERE NormalizedUserId = @NormalizedUserId OR NormalizedEmail = @NormalizedUserId)
                SELECT 6;
            ELSE IF EXISTS (
                SELECT 1 FROM dbo.Users target JOIN dbo.UserRoles ur ON ur.UserId = target.Id JOIN dbo.Roles role ON role.Id = ur.RoleId
                WHERE target.Id = @Target AND target.IsActive = 1 AND role.Name IN (N'Admin', N'Super Admin')
                  AND (@Operation = N'Deactivate' OR (@Operation = N'Update' AND (@IsActive = 0 OR @Role <> role.Name
                    OR (target.IsManagedAccount = 0 AND ((target.IsDevelopmentMobileAccount = 1 AND target.MobileNumber <> @Mobile)
                      OR (target.IsDevelopmentMobileAccount = 0 AND (target.NormalizedEmail IS NULL OR target.NormalizedEmail <> @NormalizedEmail)))))))
                  AND NOT EXISTS (SELECT 1 FROM dbo.Users u JOIN dbo.UserRoles otherRole ON otherRole.UserId = u.Id
                                  WHERE u.Id <> @Target AND u.IsActive = 1 AND otherRole.RoleId = ur.RoleId
                                    AND (u.LockoutEnd IS NULL OR u.LockoutEnd <= @Now)
                                    AND (u.IsDevelopmentMobileAccount = 0 OR @MobileEnabled = 1)
                                    AND (u.IsManagedAccount = 1 OR (u.IsDevelopmentMobileAccount = 1 AND u.MobileConfirmedAt IS NOT NULL)
                                      OR (u.IsDevelopmentMobileAccount = 0 AND (u.Email IS NULL OR u.EmailConfirmedAt IS NOT NULL)))))
                SELECT 2;
            ELSE
            BEGIN
                DECLARE @OldRole nvarchar(50), @OldActive bit, @OldUserId nvarchar(100), @OldEmail nvarchar(256), @OldMobile nvarchar(16);
                SELECT @OldRole = r.Name, @OldActive = u.IsActive, @OldUserId = u.UserId,
                    @OldEmail = u.NormalizedEmail, @OldMobile = u.MobileNumber FROM dbo.Users u
                    JOIN dbo.UserRoles ur ON ur.UserId = u.Id JOIN dbo.Roles r ON r.Id = ur.RoleId WHERE u.Id = @Target;
                IF @Operation = N'Create'
                BEGIN
                    INSERT dbo.Users (Id, UserId, NormalizedUserId, PasswordHash, IsActive, Email, NormalizedEmail,
                                      MobileNumber, IsManagedAccount, CreatedAt, UpdatedAt, FirstName, MiddleName, LastName)
                    VALUES (@Target, @UserId, @NormalizedUserId, @Hash, @IsActive, @Email, @NormalizedEmail, @Mobile, 1, @Now, @Now, @FirstName, @MiddleName, @LastName);
                    INSERT dbo.UserRoles (UserId, RoleId) SELECT @Target, Id FROM dbo.Roles WHERE Name = @Role;
                    IF @@ROWCOUNT <> 1 THROW 50001, 'The requested role does not exist.', 1;
                END
                ELSE IF @Operation = N'Update'
                BEGIN
                    UPDATE dbo.Users SET FirstName = @FirstName, MiddleName = @MiddleName, LastName = @LastName,
                        EmailConfirmedAt = CASE WHEN NormalizedEmail = @NormalizedEmail THEN EmailConfirmedAt ELSE NULL END,
                        MobileConfirmedAt = CASE WHEN MobileNumber = @Mobile THEN MobileConfirmedAt ELSE NULL END,
                        Email = @Email, NormalizedEmail = @NormalizedEmail, MobileNumber = @Mobile,
                        IsActive = @IsActive, UpdatedAt = @Now, TokenVersion = TokenVersion + 1 WHERE Id = @Target;
                    DELETE dbo.UserRoles WHERE UserId = @Target;
                    INSERT dbo.UserRoles (UserId, RoleId) SELECT @Target, Id FROM dbo.Roles WHERE Name = @Role;
                    IF @@ROWCOUNT <> 1 THROW 50001, 'The requested role does not exist.', 1;
                    IF @OldEmail IS NULL OR @OldEmail <> @NormalizedEmail
                        DELETE dbo.EmailVerificationCodes WHERE UserId = @Target;
                    IF @OldMobile IS NULL OR @OldMobile <> @Mobile
                        DELETE dbo.MobileVerificationCodes WHERE UserId = @Target;
                END
                ELSE IF @Operation = N'Deactivate'
                BEGIN
                    UPDATE dbo.Users SET IsActive = 0, UpdatedAt = @Now, TokenVersion = TokenVersion + 1 WHERE Id = @Target;
                END
                ELSE
                BEGIN
                    UPDATE dbo.Users SET PasswordHash = @Hash, PasswordChangedAt = @Now, UpdatedAt = @Now,
                        FailedLoginCount = 0, LockoutEnd = NULL, TokenVersion = TokenVersion + 1 WHERE Id = @Target;
                END;
                IF @Operation <> N'Create'
                    UPDATE dbo.RefreshSessions SET RevokedAt = @Now WHERE UserId = @Target AND RevokedAt IS NULL;
                INSERT dbo.AdminActivity (ActorId, TargetUserId, Action, Details, StatusCode, OccurredAt, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
                VALUES (@Actor, @Target,
                    CASE @Operation WHEN N'Create' THEN N'UserCreated' WHEN N'Update' THEN N'UserUpdated' WHEN N'Deactivate' THEN N'UserDeactivated' ELSE N'PasswordReset' END,
                    CASE WHEN @Operation = N'Create' THEN CONCAT(N'Role: ', @Role)
                         WHEN @Operation = N'Deactivate' THEN N'Account deactivated; sessions revoked. Account can be reactivated.'
                         WHEN @Operation = N'Update' THEN CONCAT(N'Role: ', @OldRole, N' -> ', @Role, N'; Active: ', @OldActive, N' -> ', @IsActive,
                             N'; Email changed: ', CASE WHEN @OldEmail = @NormalizedEmail THEN N'no' ELSE N'yes' END,
                             N'; Mobile changed: ', CASE WHEN @OldMobile = @Mobile THEN N'no' ELSE N'yes' END)
                         ELSE N'Administrator set a temporary password; sessions revoked.' END,
                    200, @Now, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
                SELECT 0;
            END;
            """, connection, transaction);
        command.Parameters.Add("@Actor", SqlDbType.UniqueIdentifier).Value = actor;
        command.Parameters.Add("@Target", SqlDbType.UniqueIdentifier).Value = target;
        command.Parameters.Add("@Operation", SqlDbType.NVarChar, 10).Value = operation;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        command.Parameters.Add("@ExpectedVersion", SqlDbType.Int).Value = expectedVersion;
        command.Parameters.Add("@MobileEnabled", SqlDbType.Bit).Value = mobileOtp.Enabled;
        command.Parameters.Add("@Hash", SqlDbType.NVarChar, 512).Value = (object?)passwordHash ?? DBNull.Value;
        command.Parameters.Add("@UserId", SqlDbType.NVarChar, 100).Value = (object?)loginUserId ?? DBNull.Value;
        command.Parameters.Add("@NormalizedUserId", SqlDbType.NVarChar, 100).Value = loginUserId is null ? DBNull.Value : IdentityNormalization.NormalizeUserId(loginUserId);
        command.Parameters.Add("@FirstName", SqlDbType.NVarChar, 100).Value = (object?)PersonalNameAttribute.Normalize(user?.FirstName) ?? DBNull.Value;
        command.Parameters.Add("@MiddleName", SqlDbType.NVarChar, 100).Value = (object?)PersonalNameAttribute.Normalize(user?.MiddleName) ?? DBNull.Value;
        command.Parameters.Add("@LastName", SqlDbType.NVarChar, 100).Value = (object?)PersonalNameAttribute.Normalize(user?.LastName) ?? DBNull.Value;
        command.Parameters.Add("@Email", SqlDbType.NVarChar, 256).Value = (object?)user?.Email.Trim() ?? DBNull.Value;
        command.Parameters.Add("@NormalizedEmail", SqlDbType.NVarChar, 256).Value = user is null ? DBNull.Value : SqlIdentityRepository.NormalizeEmail(user.Email);
        command.Parameters.Add("@Mobile", SqlDbType.NVarChar, 16).Value = user is null ? DBNull.Value : SignupRequest.NormalizeMobileNumber(user.MobileNumber);
        command.Parameters.Add("@Role", SqlDbType.NVarChar, 50).Value = (object?)user?.Role ?? DBNull.Value;
        command.Parameters.Add("@IsActive", SqlDbType.Bit).Value = (object?)user?.IsActive ?? DBNull.Value;
        AuditConnectionMetadata.Add(command, httpContextAccessor, 200);
        try
        {
            var status = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
            if (status != 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return status switch
                {
                    1 => new(ManagementStatus.NotFound, "User not found."),
                    2 => new(ManagementStatus.Conflict, "The last active administrator cannot be deactivated, demoted or made verification-pending."),
                    4 => new(ManagementStatus.Conflict, "This account was changed. Refresh the directory before retrying."),
                    5 => new(ManagementStatus.Conflict, "That email is already in use."),
                    6 => new(ManagementStatus.IdCollision, "Generated user ID collision."),
                    _ => new(ManagementStatus.Forbidden, "Administrator access is no longer available.")
                };
            }
            await transaction.CommitAsync(cancellationToken);
            return new(ManagementStatus.Success, operation switch
            {
                "Reset" => "Temporary password set. Share it securely; the user can change it from Profile. Existing sessions were revoked.",
                "Deactivate" => "User deactivated, not permanently deleted. Existing sessions were revoked; the account can be reactivated.",
                _ => "User saved. Existing sessions were revoked for updated accounts. Changed contact details may require verification."
            }, target, operation == "Create" ? loginUserId : null);
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(ManagementStatus.Conflict, "That user ID or email is already in use.");
        }
    }

    public async Task<bool> ChangePasswordAsync(IdentityUser user, string newHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        using var command = new SqlCommand("""
            UPDATE dbo.Users SET PasswordHash = @NewHash, PasswordChangedAt = @Now, UpdatedAt = @Now,
                TokenVersion = TokenVersion + 1, FailedLoginCount = 0, LockoutEnd = NULL
            WHERE Id = @Id AND IsActive = 1 AND TokenVersion = @Version
                AND (LockoutEnd IS NULL OR LockoutEnd <= @Now);
            IF @@ROWCOUNT = 0 SELECT CAST(0 AS bit);
            ELSE
            BEGIN
                UPDATE dbo.RefreshSessions SET RevokedAt = @Now WHERE UserId = @Id AND RevokedAt IS NULL;
                INSERT dbo.AdminActivity (ActorId, TargetUserId, Action, Details, StatusCode, OccurredAt, DeviceType, Browser, OperatingSystem, IpAddress, ApplicationHost, Location, Outcome, Reason, CorrelationId)
                VALUES (@Id, @Id, N'PasswordChanged', N'User changed own password from Profile; sessions revoked.', 200, @Now, @AuditDeviceType, @AuditBrowser, @AuditOperatingSystem, @AuditIpAddress, @AuditApplicationHost, @AuditLocation, @AuditOutcome, @AuditReason, @AuditCorrelationId);
                SELECT CAST(1 AS bit);
            END;
            """, connection, transaction);
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = user.Id;
        command.Parameters.Add("@Version", SqlDbType.Int).Value = user.TokenVersion;
        command.Parameters.Add("@NewHash", SqlDbType.NVarChar, 512).Value = newHash;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        AuditConnectionMetadata.Add(command, httpContextAccessor, 200);
        var changed = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return changed;
    }
}
