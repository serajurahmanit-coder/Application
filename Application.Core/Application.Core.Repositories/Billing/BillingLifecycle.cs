using System.Data;
using Microsoft.Data.SqlClient;

namespace Application.Core.Repositories.Billing;

public static class BillingLifecycle
{
    // Shared catalogue lock, then user row: concurrent accounts proceed together; admin edits cannot race snapshots.
    public static async Task EnsureAsync(SqlConnection connection, SqlTransaction transaction, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        using var command = new SqlCommand("""
            DECLARE @CatalogueLock int;
            EXEC @CatalogueLock=sys.sp_getapplock @Resource=N'Identity.BillingCatalogue',@LockMode='Shared',@LockOwner='Transaction',@LockTimeout=10000;
            IF @CatalogueLock<0 THROW 50011,'Billing catalogue busy. Retry shortly.',1;
            DECLARE @Locked uniqueidentifier;
            SELECT @Locked=Id FROM dbo.Users WITH(UPDLOCK,HOLDLOCK) WHERE Id=@UserId;
            IF @Locked IS NULL THROW 50010, 'Account unavailable.', 1;
            DECLARE @Free uniqueidentifier, @FreeVersion int;
            SELECT @Free=p.Id,@FreeVersion=(SELECT MAX(Number) FROM billing.PlanVersions WHERE PlanId=p.Id AND PublishedAt IS NOT NULL) FROM billing.Plans p WHERE p.IsFree=1;
            IF NOT EXISTS(SELECT 1 FROM billing.Subscriptions WHERE UserId=@UserId)
                INSERT billing.Subscriptions(Id,UserId,PlanId,PlanVersion,Status)
                VALUES(NEWID(),@UserId,@Free,@FreeVersion,'Free');
            DECLARE @Expired bit=0;
            IF EXISTS(SELECT 1 FROM billing.Subscriptions WHERE UserId=@UserId
                AND ((Status='Trialing' AND TrialEndsAt<=@Now) OR (Status='Active' AND CurrentPeriodEnd<=@Now)))
            BEGIN
                -- With no settlement integration, a scheduled paid target is intent only, never free paid access.
                UPDATE billing.Subscriptions SET PlanId=@Free,PlanVersion=@FreeVersion,Status='Free',TrialEndsAt=NULL,
                    CurrentPeriodStart=NULL,CurrentPeriodEnd=NULL,CancelAtPeriodEnd=0,ScheduledPlanId=NULL,
                    ScheduledPlanVersion=NULL,PlanPriceId=NULL,NetPaidAmount=NULL,PaidServiceReference=NULL,PaidCurrency=NULL,PaidIntervalMonths=NULL,
                    Revision=Revision+1 WHERE UserId=@UserId;
                SET @Expired=1;
                INSERT billing.Events(UserId,ActorId,Action,OccurredAt,Details)
                VALUES(@UserId,NULL,'EntitlementExpired',@Now,N'Expired access reverted to Free. Scheduled paid changes require verified settlement.');
                INSERT dbo.AdminActivity(ActorId,Action,StatusCode,OccurredAt)
                VALUES(@UserId,N'BillingEntitlementExpired',200,@Now);
            END;
            DECLARE @Limit int;
            SELECT @Limit=v.MaxActiveSessions FROM billing.Subscriptions s
            JOIN billing.PlanVersions v ON v.PlanId=s.PlanId AND v.Number=s.PlanVersion WHERE s.UserId=@UserId;
            UPDATE dbo.Users SET MaxActiveSessions=@Limit WHERE Id=@UserId;
            IF @Expired=1 AND EXISTS(SELECT 1 FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=@UserId AND r.Name=N'User')
                AND (SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId=@UserId AND RevokedAt IS NULL AND ExpiresAt>@Now)>@Limit
            BEGIN
                -- No arbitrary browser wins: all must reauthenticate and choose the existing replace-sessions flow.
                UPDATE dbo.RefreshSessions SET RevokedAt=@Now WHERE UserId=@UserId AND RevokedAt IS NULL;
                UPDATE dbo.Users SET TokenVersion=TokenVersion+1 WHERE Id=@UserId;
                INSERT billing.Events(UserId,ActorId,Action,OccurredAt,Details)
                VALUES(@UserId,NULL,'SessionLimitReauthentication',@Now,N'Expiry reduced concurrent-session allowance; all over-limit sessions revoked. Sign in again.');
            END;
            """, connection, transaction);
        command.Parameters.Add("@UserId", SqlDbType.UniqueIdentifier).Value = userId;
        command.Parameters.Add("@Now", SqlDbType.DateTimeOffset).Value = now;
        await command.ExecuteNonQueryAsync(ct);
    }
}
