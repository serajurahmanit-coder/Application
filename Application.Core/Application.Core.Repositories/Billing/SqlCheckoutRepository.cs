using System.Data;
using Application.Core.Models.Billing;
using Microsoft.Data.SqlClient;

namespace Application.Core.Repositories.Billing;

public sealed class SqlCheckoutRepository(ICoreSqlConnectionFactory connections, TimeProvider clock) : ICheckoutRepository
{
    private static SqlCommand Command(SqlConnection c, SqlTransaction t, string sql, params (string, object?)[] args)
    {
        var cmd = new SqlCommand(sql, c, t);
        foreach (var (key, value) in args) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }
    private async Task<(SqlConnection, SqlTransaction)> Open(CancellationToken ct)
    {
        var c = connections.Create();
        try { await c.OpenAsync(ct); return (c, (SqlTransaction)await c.BeginTransactionAsync(IsolationLevel.Serializable, ct)); }
        catch { await c.DisposeAsync(); throw; }
    }
    private static async Task LockCatalogue(SqlConnection c, SqlTransaction t, CancellationToken ct)
    {
        using var cmd = Command(c, t, "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'Identity.BillingCatalogue',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; IF @r<0 THROW 50011,'Billing catalogue busy.',1;");
        await cmd.ExecuteNonQueryAsync(ct);
    }
    private static CheckoutReservation Read(SqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetDecimal(4), r.GetString(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7));
    private static async Task<CheckoutReservation?> Find(SqlConnection c, SqlTransaction t, string predicate, CancellationToken ct, params (string, object?)[] args)
    {
        using var cmd = Command(c, t, "SELECT Id,UserId,QuoteId,OrderId,Amount,Currency,Status,PaymentId FROM billing.Payments WITH(UPDLOCK,HOLDLOCK) WHERE " + predicate, args);
        await using var r = await cmd.ExecuteReaderAsync(ct); return await r.ReadAsync(ct) ? Read(r) : null;
    }
    public async Task<CheckoutReservation> ReserveAsync(Guid owner, Guid quoteId, CancellationToken ct)
    {
        var (connection, transaction) = await Open(ct); await using var c = connection; await using var t = transaction;
        await LockCatalogue(c, t, ct);
        await BillingLifecycle.EnsureAsync(c, t, owner, clock.GetUtcNow(), ct);
        var existing = await Find(c, t, "QuoteId=@Quote AND UserId=@User", ct, ("@Quote", quoteId), ("@User", owner));
        if (existing is not null)
        {
            if (existing.OrderId.StartsWith("pending_", StringComparison.Ordinal)) throw new BillingException(409, "Order creation is being reconciled. Contact support before retrying.");
            if (existing.Status != "Created") throw new BillingException(409, "This quote was already processed or requires reconciliation.");
            using var valid = Command(c, t, "SELECT COUNT(*) FROM billing.Quotes q JOIN billing.Subscriptions s ON s.Id=q.SubscriptionId AND s.UserId=q.UserId WHERE q.Id=@Quote AND q.UserId=@User AND q.ExpiresAt>@Now AND s.Revision=q.SubscriptionRevision", ("@Quote", quoteId), ("@User", owner), ("@Now", clock.GetUtcNow()));
            if ((int)(await valid.ExecuteScalarAsync(ct))! != 1) throw new BillingException(409, "The existing order's quote has expired or changed. Contact support before paying.");
            await t.CommitAsync(ct);
            return existing;
        }
        using var cmd = Command(c, t, """
            UPDATE p SET Status='Expired' FROM billing.Payments p JOIN billing.Quotes q ON q.Id=p.QuoteId
            WHERE p.UserId=@User AND p.Status='Created' AND p.OrderId NOT LIKE 'pending[_]%' AND q.ExpiresAt<=@Now;
            IF EXISTS(SELECT 1 FROM billing.Payments WHERE UserId=@User AND Status IN ('Created','Reconcile'))
                THROW 50110, 'An earlier checkout is pending or requires reconciliation.', 1;
            INSERT billing.Payments(Id,UserId,QuoteId,OrderId,Amount,Currency,Status,CreatedAt)
            OUTPUT inserted.Id,inserted.UserId,inserted.QuoteId,inserted.OrderId,inserted.Amount,inserted.Currency,inserted.Status,inserted.PaymentId
            SELECT @Id,@User,q.Id,@Pending,TRY_CONVERT(decimal(19,2),JSON_VALUE(q.Snapshot,'$.totalAmount')),JSON_VALUE(q.Snapshot,'$.currency'),'Created',@Now
            FROM billing.Quotes q JOIN billing.Subscriptions s ON s.Id=q.SubscriptionId AND s.UserId=q.UserId
            WHERE q.Id=@Quote AND q.UserId=@User AND q.ExpiresAt>@Now AND s.Revision=q.SubscriptionRevision
              AND TRY_CONVERT(decimal(19,2),JSON_VALUE(q.Snapshot,'$.totalAmount'))>0
              AND JSON_VALUE(q.Snapshot,'$.currency')='INR';
            """, ("@Id", Guid.NewGuid()), ("@User", owner), ("@Quote", quoteId), ("@Pending", "pending_" + quoteId.ToString("N")), ("@Now", clock.GetUtcNow()));
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new BillingException(409, "Quote is unavailable, expired, changed, or has no payable amount.");
            var result = Read(r); await r.DisposeAsync(); await t.CommitAsync(ct); return result;
        }
        catch (SqlException ex) when (ex.Number == 50110) { throw new BillingException(409, "An earlier checkout is pending or requires reconciliation."); }
    }
    public async Task<CheckoutReservation> AttachOrderAsync(Guid id, string orderId, CancellationToken ct)
    {
        var (connection, transaction) = await Open(ct); await using var c = connection; await using var t = transaction;
        using var cmd = Command(c, t, "UPDATE billing.Payments SET OrderId=@Order OUTPUT inserted.Id,inserted.UserId,inserted.QuoteId,inserted.OrderId,inserted.Amount,inserted.Currency,inserted.Status,inserted.PaymentId WHERE Id=@Id AND Status='Created' AND OrderId LIKE 'pending[_]%'", ("@Id", id), ("@Order", orderId));
        await using var r = await cmd.ExecuteReaderAsync(ct); if (!await r.ReadAsync(ct)) throw new BillingException(409, "Checkout reservation cannot be attached.");
        var result = Read(r); await r.DisposeAsync(); await t.CommitAsync(ct); return result;
    }
    public async Task<CheckoutReservation> FindOrderAsync(string orderId, Guid? owner, CancellationToken ct)
    {
        var (connection, transaction) = await Open(ct); await using var c = connection; await using var t = transaction;
        var result = await Find(c, t, "OrderId=@Order AND (@Owner IS NULL OR UserId=@Owner)", ct, ("@Order", orderId), ("@Owner", owner));
        await t.CommitAsync(ct); return result ?? throw new BillingException(404, "Checkout order not found.");
    }
    private static async Task StoreEvent(SqlConnection c, SqlTransaction t, string? eventId, byte[]? hash, DateTimeOffset now, CancellationToken ct)
    {
        if (eventId is null) return;
        using var cmd = Command(c, t, """
            IF EXISTS(SELECT 1 FROM billing.RazorpayWebhookEvents WHERE EventId=@Event AND PayloadHash<>@Hash)
                THROW 50111,'Webhook event ID collision.',1;
            IF NOT EXISTS(SELECT 1 FROM billing.RazorpayWebhookEvents WHERE EventId=@Event)
                INSERT billing.RazorpayWebhookEvents(EventId,PayloadHash,ProcessedAt) VALUES(@Event,@Hash,@Now);
            """, ("@Event", eventId), ("@Hash", hash), ("@Now", now));
        try { await cmd.ExecuteNonQueryAsync(ct); } catch (SqlException ex) when (ex.Number == 50111) { throw new BillingException(409, "Webhook event ID collision."); }
    }
    public async Task RecordEventAsync(string eventId, byte[] payloadHash, CancellationToken ct)
    {
        var (connection, transaction) = await Open(ct); await using var c = connection; await using var t = transaction;
        await StoreEvent(c, t, eventId, payloadHash, clock.GetUtcNow(), ct); await t.CommitAsync(ct);
    }
    public async Task<bool> FulfillAsync(CheckoutReservation order, CapturedPayment payment, string? eventId, byte[]? payloadHash, CancellationToken ct)
    {
        var (connection, transaction) = await Open(ct); await using var c = connection; await using var t = transaction; var now = clock.GetUtcNow();
        await LockCatalogue(c, t, ct);
        await BillingLifecycle.EnsureAsync(c, t, order.UserId, now, ct);
        var current = await Find(c, t, "Id=@Id", ct, ("@Id", order.Id)) ?? throw new BillingException(404, "Checkout order not found.");
        if (current.OrderId != payment.OrderId || current.Amount * 100m != payment.Amount || current.Currency != payment.Currency || payment.Status != "captured" || !payment.Captured || payment.AmountRefunded != 0)
            throw new BillingException(409, "Payment is not a matching unrefunded captured payment.");
        if (current.Status is "Captured" or "Reconcile")
        {
            if (current.PaymentId != payment.Id) throw new BillingException(409, "Order was already settled with another payment.");
            await StoreEvent(c, t, eventId, payloadHash, now, ct); await t.CommitAsync(ct); return current.Status == "Captured";
        }
        if (current.Status == "Expired")
        {
            using var expired = Command(c, t, "UPDATE billing.Payments SET Status='Reconcile',PaymentId=@Payment WHERE Id=@Id; INSERT billing.Events(UserId,Action,OccurredAt,Details) VALUES(@User,'PaymentReconciliationRequired',@Now,N'Late capture for an expired checkout; no entitlement granted.');", ("@Payment", payment.Id), ("@Id", current.Id), ("@User", current.UserId), ("@Now", now));
            await expired.ExecuteNonQueryAsync(ct);
            await StoreEvent(c, t, eventId, payloadHash, now, ct); await t.CommitAsync(ct); return false;
        }
        if (current.Status != "Created") throw new BillingException(409, "Payment requires manual reconciliation.");
        using var cmd = Command(c, t, """
            DECLARE @Quote uniqueidentifier,@User uniqueidentifier,@Price uniqueidentifier,@Coupon uniqueidentifier,@Revision int,@CouponVersion int,
              @Plan uniqueidentifier,@PlanVersion int,@Interval int,@Credit decimal(19,2),@Amount decimal(19,2),@Subscription uniqueidentifier,@Status nvarchar(20),@Start datetimeoffset(7),@End datetimeoffset(7),@Limit int;
            SELECT @Quote=p.QuoteId,@User=p.UserId,@Amount=p.Amount,@Price=q.PlanPriceId,@Coupon=q.CouponId,@Revision=q.SubscriptionRevision,
                   @CouponVersion=TRY_CONVERT(int,JSON_VALUE(q.Inputs,'$.coupon.version')),
                   @Credit=TRY_CONVERT(decimal(19,2),JSON_VALUE(q.Snapshot,'$.creditAmount')),@Subscription=q.SubscriptionId
            FROM billing.Payments p JOIN billing.Quotes q ON q.Id=p.QuoteId WHERE p.Id=@Id;
            SELECT @Status=Status,@Start=CurrentPeriodStart,@End=CurrentPeriodEnd FROM billing.Subscriptions WHERE Id=@Subscription AND UserId=@User AND Revision=@Revision;
            SELECT @Plan=PlanId,@PlanVersion=PlanVersion,@Interval=IntervalMonths FROM billing.PlanPrices WHERE Id=@Price;
            SELECT @Limit=MaxActiveSessions FROM billing.PlanVersions WHERE PlanId=@Plan AND Number=@PlanVersion;
            DECLARE @Invalid bit=0;
            IF @Status IS NULL OR @Plan IS NULL OR @Limit IS NULL OR @Credit IS NULL OR (@Status='Active' AND (@End<=@Now OR @Start IS NULL)) SET @Invalid=1;
            IF @Coupon IS NOT NULL AND NOT EXISTS(SELECT 1 FROM billing.Coupons x WHERE x.Id=@Coupon AND x.Revision=@CouponVersion AND x.IsActive=1 AND x.StartsAt<=@Now AND (x.EndsAt IS NULL OR x.EndsAt>@Now)
              AND (x.MaxRedemptions IS NULL OR (SELECT COUNT(*) FROM billing.CouponRedemptions WHERE CouponId=x.Id)<x.MaxRedemptions)
              AND (SELECT COUNT(*) FROM billing.CouponRedemptions WHERE CouponId=x.Id AND UserId=@User)<x.MaxPerUser) SET @Invalid=1;
            IF @Invalid=1
            BEGIN
                UPDATE billing.Payments SET Status='Reconcile',PaymentId=@Payment WHERE Id=@Id;
                INSERT billing.Events(UserId,Action,OccurredAt,Details) VALUES(@User,'PaymentReconciliationRequired',@Now,N'Captured payment requires manual reconciliation; no entitlement granted.');
            END
            ELSE
            BEGIN
                IF @Status<>'Active' BEGIN SET @Start=@Now; SET @End=DATEADD(month,@Interval,@Now); END;
                UPDATE billing.Subscriptions SET PlanId=@Plan,PlanVersion=@PlanVersion,Status='Active',TrialEndsAt=NULL,CurrentPeriodStart=@Start,CurrentPeriodEnd=@End,
                  CancelAtPeriodEnd=0,ScheduledPlanId=NULL,ScheduledPlanVersion=NULL,PlanPriceId=@Price,NetPaidAmount=@Amount+@Credit,
                  PaidServiceReference=@Payment,PaidCurrency='INR',PaidIntervalMonths=@Interval,ProviderSubscriptionId=NULL,Revision=Revision+1 WHERE Id=@Subscription;
                UPDATE dbo.Users SET MaxActiveSessions=@Limit WHERE Id=@User;
                IF EXISTS(SELECT 1 FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=@User AND r.Name=N'User')
                   AND (SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId=@User AND RevokedAt IS NULL AND ExpiresAt>@Now)>@Limit
                BEGIN
                    UPDATE dbo.RefreshSessions SET RevokedAt=@Now WHERE UserId=@User AND RevokedAt IS NULL;
                    UPDATE dbo.Users SET TokenVersion=TokenVersion+1 WHERE Id=@User;
                    INSERT billing.Events(UserId,Action,OccurredAt,Details) VALUES(@User,'SessionLimitReauthentication',@Now,N'Paid plan reduced the session limit; sign in again.');
                    INSERT dbo.AdminActivity(ActorId,Action,StatusCode,OccurredAt) VALUES(@User,N'BillingSessionLimitReauthentication',200,@Now);
                END;
                IF @Coupon IS NOT NULL INSERT billing.CouponRedemptions(Id,CouponId,UserId,AppliedAt) VALUES(NEWID(),@Coupon,@User,@Now);
                UPDATE billing.Payments SET Status='Captured',PaymentId=@Payment WHERE Id=@Id;
                INSERT billing.Events(UserId,Action,OccurredAt,Details) VALUES(@User,'PaymentCaptured',@Now,N'Razorpay test payment verified and entitlement activated.');
            END;
            SELECT @Invalid;
            """, ("@Id", current.Id), ("@Payment", payment.Id), ("@Now", now));
        bool invalid;
        try { invalid = (bool)(await cmd.ExecuteScalarAsync(ct))!; }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { throw new BillingException(409, "Payment has already been used."); }
        await StoreEvent(c, t, eventId, payloadHash, now, ct); await t.CommitAsync(ct);
        return !invalid;
    }
}
