using System.Text.Json;
using Application.Core.Models.Billing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Application.Core.Repositories.Billing;

public sealed class SqlBillingRepository(ICoreSqlConnectionFactory connections, TimeProvider clock, ILogger<SqlBillingRepository> logger) : IBillingRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<T> Run<T>(Guid? userId, Func<SqlConnection, SqlTransaction, DateTimeOffset, Task<T>> action, CancellationToken ct)
    {
        await using var connection = connections.Create();
        await connection.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        if (userId is { } id) await BillingLifecycle.EnsureAsync(connection, transaction, id, now, ct);
        else
        {
            using var command = Command(connection, transaction, """
                DECLARE @Result int;
                EXEC @Result=sys.sp_getapplock @Resource=N'Identity.BillingCatalogue',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
                IF @Result<0 THROW 50011,'Billing catalogue busy. Retry shortly.',1;
                """);
            await command.ExecuteNonQueryAsync(ct);
        }
        var result = await action(connection, transaction, now);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static SqlCommand Command(SqlConnection c, SqlTransaction t, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = new SqlCommand(sql, c, t);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    private static async Task Exec(SqlConnection c, SqlTransaction t, string sql, CancellationToken ct, params (string, object?)[] p)
    {
        using var command = Command(c, t, sql, p);
        await command.ExecuteNonQueryAsync(ct);
    }
    private static async Task<T?> Scalar<T>(SqlConnection c, SqlTransaction t, string sql, CancellationToken ct, params (string, object?)[] p)
    {
        using var command = Command(c, t, sql, p);
        var value = await command.ExecuteScalarAsync(ct);
        return value is null or DBNull ? default : (T)value;
    }
    private async Task Audit(SqlConnection c, SqlTransaction t, Guid actor, Guid? user, string action, string details, DateTimeOffset now, CancellationToken ct)
    {
        await Exec(c, t, """
            INSERT billing.Events(UserId,ActorId,Action,OccurredAt,Details) VALUES(@User,@Actor,@Action,@Now,@Details);
            INSERT dbo.AdminActivity(ActorId,TargetUserId,Action,StatusCode,OccurredAt) VALUES(@Actor,@User,@Action,200,@Now);
            """, ct, ("@User", user), ("@Actor", actor), ("@Action", "Billing" + action), ("@Now", now), ("@Details", details));
        logger.LogInformation("Billing {Action} by {ActorId} for {UserId}", action, actor, user);
    }
    private static DateTimeOffset? Date(SqlDataReader r, int n) => r.IsDBNull(n) ? null : r.GetFieldValue<DateTimeOffset>(n);

    // ---- Catalogue reads ----

    private static async Task<BillingPlan[]> ReadPlans(SqlConnection c, SqlTransaction t, bool admin, CancellationToken ct)
    {
        var list = new List<BillingPlan>();
        using (var command = Command(c, t, """
            SELECT p.Id,p.Code,v.Name,v.Description,v.TierOrder,p.IsActive,v.IsPublic,p.Revision,v.TrialDays,v.MaxActiveSessions,v.PublishedAt
            FROM billing.Plans p CROSS APPLY(SELECT TOP(1) * FROM billing.PlanVersions pv WHERE pv.PlanId=p.Id
                AND ((@Admin=1 AND pv.Number=p.CurrentVersion) OR (@Admin=0 AND pv.PublishedAt IS NOT NULL)) ORDER BY pv.Number DESC) v
            WHERE @Admin=1 OR (p.IsActive=1 AND v.IsPublic=1) ORDER BY v.TierOrder,p.Code;
            """, ("@Admin", admin)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                list.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), [], reader.IsDBNull(10) ? "Draft" : "Published"));
        }
        for (var index = 0; index < list.Count; index++)
        {
            var prices = new List<BillingPrice>();
            using var command = Command(c, t, """
                SELECT q.Id,q.IntervalMonths,q.Currency,q.Amount,q.IsActive FROM billing.PlanPrices q
                WHERE q.PlanId=@Id AND q.PlanVersion=(SELECT TOP(1) Number FROM billing.PlanVersions WHERE PlanId=@Id
                  AND ((@Admin=1 AND Number=(SELECT CurrentVersion FROM billing.Plans WHERE Id=@Id)) OR (@Admin=0 AND PublishedAt IS NOT NULL)) ORDER BY Number DESC)
                  AND q.Amount IS NOT NULL AND (@Admin=1 OR q.IsActive=1) ORDER BY q.IntervalMonths,q.CreatedAt,q.Id;
                """, ("@Id", list[index].Id), ("@Admin", admin));
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) prices.Add(new(reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2), reader.GetDecimal(3), reader.GetBoolean(4)));
            list[index] = list[index] with { Prices = prices.ToArray() };
        }
        return list.ToArray();
    }

    public Task<BillingPlan[]> GetPlansAsync(bool admin, CancellationToken ct) => Run(null, (c, t, _) => ReadPlans(c, t, admin, ct), ct);

    private static async Task<BillingSubscriptionState> ReadSubscription(SqlConnection c, SqlTransaction t, Guid id, CancellationToken ct)
    {
        using var command = Command(c, t, """
            SELECT Id,PlanId,PlanVersion,Status,TrialEndsAt,CurrentPeriodStart,CurrentPeriodEnd,CancelAtPeriodEnd,ScheduledPlanId,
                CASE WHEN PaidServiceReference IS NOT NULL THEN NetPaidAmount ELSE NULL END,PaidCurrency,PaidIntervalMonths,ProviderSubscriptionId,Revision,
                CAST(CASE WHEN EXISTS(SELECT 1 FROM billing.TrialClaims WHERE UserId=@Id) THEN 1 ELSE 0 END AS bit)
            FROM billing.Subscriptions WHERE UserId=@Id;
            """, ("@Id", id));
        await using var r = await command.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new BillingException(409, "Subscription unavailable.");
        return new(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetString(3), Date(r, 4), Date(r, 5), Date(r, 6), r.GetBoolean(7), r.IsDBNull(8) ? null : r.GetGuid(8),
            r.IsDBNull(9) ? null : r.GetDecimal(9), r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetInt32(11), r.IsDBNull(12) ? null : r.GetString(12), r.GetInt32(13), r.GetBoolean(14));
    }

    private static async Task<BillingAccount> ReadAccount(SqlConnection c, SqlTransaction t, Guid id, CancellationToken ct)
    {
        using var command = Command(c, t, """
            SELECT s.Id,s.PlanId,p.Code,v.Name,s.Status,s.TrialEndsAt,s.CurrentPeriodStart,s.CurrentPeriodEnd,s.CancelAtPeriodEnd,v.MaxActiveSessions,
              CAST(CASE WHEN s.Status='Free' AND NOT EXISTS(SELECT 1 FROM billing.TrialClaims WHERE UserId=@Id)
                AND EXISTS(SELECT 1 FROM billing.Plans tp JOIN billing.PlanVersions tv ON tv.PlanId=tp.Id WHERE tp.Code='PROFESSIONAL' AND tp.IsActive=1 AND tv.PublishedAt IS NOT NULL AND tv.TrialDays=7 AND tv.IsPublic=1 AND tv.Number=(SELECT MAX(Number) FROM billing.PlanVersions WHERE PlanId=tp.Id AND PublishedAt IS NOT NULL)) THEN 1 ELSE 0 END AS bit),sv.Name
            FROM billing.Subscriptions s JOIN billing.Plans p ON p.Id=s.PlanId
            JOIN billing.PlanVersions v ON v.PlanId=s.PlanId AND v.Number=s.PlanVersion
            LEFT JOIN billing.PlanVersions sv ON sv.PlanId=s.ScheduledPlanId AND sv.Number=s.ScheduledPlanVersion WHERE s.UserId=@Id;
            """, ("@Id", id));
        await using var r = await command.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new BillingException(409, "Subscription unavailable.");
        return new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), Date(r, 5), Date(r, 6), Date(r, 7), r.GetBoolean(8), r.GetInt32(9), r.GetBoolean(10), r.IsDBNull(11) ? null : r.GetString(11), false, BillingMessages.Payment);
    }

    public Task<BillingAccount> GetAccountAsync(Guid user, CancellationToken ct) => Run(user, (c, t, _) => ReadAccount(c, t, user, ct), ct);

    // ---- Customer subscription changes ----

    public Task<BillingAccount> StartTrialAsync(Guid user, Action<BillingSubscriptionState> guard, CancellationToken ct) => Run(user, async (c, t, now) =>
    {
        var subscription = await ReadSubscription(c, t, user, ct);
        guard(subscription);
        using var command = Command(c, t, """
            SELECT TOP(1) p.Id,v.Number,v.MaxActiveSessions FROM billing.Plans p JOIN billing.PlanVersions v ON v.PlanId=p.Id
            WHERE p.Code='PROFESSIONAL' AND p.IsActive=1 AND v.IsPublic=1 AND v.PublishedAt IS NOT NULL AND v.TrialDays=7 AND v.Number=(SELECT MAX(Number) FROM billing.PlanVersions WHERE PlanId=p.Id AND PublishedAt IS NOT NULL) ORDER BY v.Number DESC;
            """);
        Guid plan; int version; int limit;
        await using (var r = await command.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw new BillingException(409, "Professional trial is not currently offered.");
            plan = r.GetGuid(0); version = r.GetInt32(1); limit = r.GetInt32(2);
        }
        await Exec(c, t, """
            INSERT billing.TrialClaims(UserId,SubscriptionId,ClaimedAt,EndsAt) VALUES(@User,@Subscription,@Now,@End);
            UPDATE billing.Subscriptions SET PlanId=@Plan,PlanVersion=@Version,Status='Trialing',TrialEndsAt=@End,Revision=Revision+1 WHERE UserId=@User;
            UPDATE dbo.Users SET MaxActiveSessions=@Limit WHERE Id=@User;
            """, ct, ("@User", user), ("@Subscription", subscription.Id), ("@Now", now), ("@End", now.AddDays(7)), ("@Plan", plan), ("@Version", version), ("@Limit", limit));
        await Audit(c, t, user, user, "TrialStarted", "Seven-day Professional trial; no payment authorization or automatic charging.", now, ct);
        return await ReadAccount(c, t, user, ct);
    }, ct);

    public Task<BillingAccount> ScheduleDowngradeAsync(Guid user, Guid targetPlan, Action<BillingSubscriptionState, DateTimeOffset> guard, CancellationToken ct) => Run(user, async (c, t, now) =>
    {
        var s = await ReadSubscription(c, t, user, ct);
        guard(s, now);
        var currentTier = await Scalar<int>(c, t, "SELECT TierOrder FROM billing.PlanVersions WHERE PlanId=@Id AND Number=@Version", ct, ("@Id", s.PlanId), ("@Version", s.PlanVersion));
        var version = await Scalar<int>(c, t, """
            SELECT TOP(1) v.Number FROM billing.Plans p JOIN billing.PlanVersions v ON v.PlanId=p.Id
            WHERE p.Id=@Id AND p.Id<>@Current AND p.IsActive=1 AND v.IsPublic=1 AND v.PublishedAt IS NOT NULL AND v.TierOrder<@Tier AND v.Number=(SELECT MAX(Number) FROM billing.PlanVersions WHERE PlanId=p.Id AND PublishedAt IS NOT NULL) ORDER BY v.Number DESC;
            """, ct, ("@Id", targetPlan), ("@Current", s.PlanId), ("@Tier", currentTier));
        if (version == 0) throw new BillingException(409, "Select a different, lower, active published plan.");
        await Exec(c, t, "UPDATE billing.Subscriptions SET ScheduledPlanId=@Plan,ScheduledPlanVersion=@Version,CancelAtPeriodEnd=0,Revision=Revision+1 WHERE UserId=@User", ct, ("@Plan", targetPlan), ("@Version", version), ("@User", user));
        await Audit(c, t, user, user, "DowngradeScheduled", "Lower-plan intent recorded for paid-period end; paid target requires settlement, otherwise Free fallback.", now, ct);
        return await ReadAccount(c, t, user, ct);
    }, ct);

    public Task<BillingAccount> CancelRenewalAsync(Guid user, Action<BillingSubscriptionState> guard, CancellationToken ct) => Run(user, async (c, t, now) =>
    {
        var s = await ReadSubscription(c, t, user, ct);
        guard(s);
        if (!s.Cancel || s.ScheduledPlanId is not null)
        {
            await Exec(c, t, "UPDATE billing.Subscriptions SET CancelAtPeriodEnd=1,ScheduledPlanId=NULL,ScheduledPlanVersion=NULL,Revision=Revision+1 WHERE UserId=@User", ct, ("@User", user));
            await Audit(c, t, user, user, "RenewalCancelled", "Local renewal disabled; access retained until existing trial/paid boundary. No provider operation occurred.", now, ct);
        }
        return await ReadAccount(c, t, user, ct);
    }, ct);

    public Task<BillingQuote> CreateQuoteAsync(Guid user, Guid planPriceId, string? couponCode,
        Func<BillingQuoteInputs, DateTimeOffset, BillingQuoteDraft> price, CancellationToken ct) => Run(user, async (c, t, now) =>
    {
        var s = await ReadSubscription(c, t, user, ct);
        Guid plan; int version; string name; int tier; int interval; string currency; decimal amount;
        using (var command = Command(c, t, """
            SELECT q.PlanId,q.PlanVersion,v.Name,v.TierOrder,q.IntervalMonths,q.Currency,q.Amount
            FROM billing.PlanPrices q JOIN billing.Plans p ON p.Id=q.PlanId
            JOIN billing.PlanVersions v ON v.PlanId=q.PlanId AND v.Number=q.PlanVersion
            WHERE q.Id=@Id AND q.IsActive=1 AND q.Amount IS NOT NULL AND p.IsActive=1 AND p.IsFree=0
                AND v.IsPublic=1 AND v.PublishedAt IS NOT NULL
                AND v.Number=(SELECT MAX(Number) FROM billing.PlanVersions WHERE PlanId=p.Id AND PublishedAt IS NOT NULL);
            """, ("@Id", planPriceId)))
        {
            await using var r = await command.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new BillingException(409, "Selected price is not an active published offer.");
            plan = r.GetGuid(0); version = r.GetInt32(1); name = r.GetString(2); tier = r.GetInt32(3); interval = r.GetInt32(4); currency = r.GetString(5); amount = r.GetDecimal(6);
        }
        var currentTier = await Scalar<int>(c, t, "SELECT TierOrder FROM billing.PlanVersions WHERE PlanId=@Plan AND Number=@Version", ct, ("@Plan", s.PlanId), ("@Version", s.PlanVersion));
        BillingCoupon? coupon = null; int totalUses = 0, userUses = 0;
        if (!string.IsNullOrWhiteSpace(couponCode))
        {
            var code = couponCode.Trim().ToUpperInvariant();
            coupon = (await ReadCoupons(c, t, ct)).SingleOrDefault(x => x.Code == code);
            if (coupon is not null)
            {
                totalUses = await Scalar<int>(c, t, "SELECT COUNT(*) FROM billing.CouponRedemptions WHERE CouponId=@Id", ct, ("@Id", coupon.Id));
                userUses = await Scalar<int>(c, t, "SELECT COUNT(*) FROM billing.CouponRedemptions WHERE CouponId=@Id AND UserId=@User", ct, ("@Id", coupon.Id), ("@User", user));
            }
        }
        var inputs = new BillingQuoteInputs(s, plan, version, name, tier, interval, currency, amount, currentTier, coupon, totalUses, userUses);
        var draft = price(inputs, now);
        var quote = new BillingQuote(Guid.NewGuid(), name, currency, draft.Credit, draft.Charge, draft.Discount, null, draft.Total, now.AddMinutes(15), false,
            BillingMessages.Payment + " No payment, tax liability, entitlement or coupon redemption is created.");
        var snapshot = new
        {
            calculationVersion = 1, calculatedAt = now, subscription = s, targetPlanId = plan, targetPlanVersion = version, targetPriceId = planPriceId,
            targetAmount = amount, currency, intervalMonths = interval, coupon,
            rounding = "INR two decimals, midpoint away from zero; separate credit/debit lines; discount on nonnegative net service subtotal"
        };
        await Exec(c, t, """
            INSERT billing.Quotes(Id,UserId,SubscriptionId,SubscriptionRevision,PlanPriceId,CouponId,CreatedAt,ExpiresAt,Snapshot,Inputs)
                VALUES(@Id,@User,@Subscription,@Revision,@Price,@Coupon,@Now,@Expiry,@Snapshot,@Inputs);
            """, ct, ("@Id", quote.Id), ("@User", user), ("@Subscription", s.Id), ("@Revision", s.Revision), ("@Price", planPriceId), ("@Coupon", coupon?.Id), ("@Now", now), ("@Expiry", quote.ExpiresAt),
            ("@Snapshot", JsonSerializer.Serialize(quote, Json)), ("@Inputs", JsonSerializer.Serialize(snapshot, Json)));
        await Audit(c, t, user, user, "QuoteCreated", $"Estimate {quote.Id}; no payment or redemption at quote creation.", now, ct);
        return quote;
    }, ct);

    // ---- Administration: plans ----

    private static async Task<BillingPlan> AdminPlan(SqlConnection c, SqlTransaction t, Guid id, CancellationToken ct) =>
        (await ReadPlans(c, t, true, ct)).SingleOrDefault(p => p.Id == id) ?? throw new BillingException(404, "Plan not found.");

    private static async Task CheckRevision(SqlConnection c, SqlTransaction t, Guid id, int revision, CancellationToken ct)
    {
        var actual = await Scalar<int>(c, t, "SELECT Revision FROM billing.Plans WITH(UPDLOCK,HOLDLOCK) WHERE Id=@Id", ct, ("@Id", id));
        if (actual == 0) throw new BillingException(404, "Plan not found.");
        if (actual != revision) throw new BillingException(409, "The plan changed. Reload the current version and retry.");
    }

    public Task<BillingPlan> CreatePlanAsync(Guid actor, CreatePlanRequest request, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        if (await Scalar<int>(c, t, "SELECT COUNT(*) FROM billing.Plans WHERE Code=@Code", ct, ("@Code", request.Code)) != 0) throw new BillingException(409, "Plan code already exists.");
        var id = Guid.NewGuid();
        await Exec(c, t, """
            INSERT billing.Plans(Id,Code,IsFree,IsActive) VALUES(@Id,@Code,0,1);
            INSERT billing.PlanVersions(PlanId,Number,Name,Description,TierOrder,TrialDays,MaxActiveSessions,IsPublic)
            VALUES(@Id,1,@Name,@Description,@Tier,@Trial,@Limit,@Public);
            """, ct, ("@Id", id), ("@Code", request.Code), ("@Name", request.Name.Trim()), ("@Description", request.Description.Trim()), ("@Tier", request.TierOrder), ("@Trial", request.TrialDays), ("@Limit", request.MaxActiveSessions), ("@Public", request.IsPublic));
        await Audit(c, t, actor, null, "PlanCreated", $"Draft plan {id}.", now, ct);
        return await AdminPlan(c, t, id, ct);
    }, ct);

    public Task<BillingPlan> EditPlanAsync(Guid actor, Guid id, EditPlanRequest request, Action<BillingPlan> guard, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        await CheckRevision(c, t, id, request.Version, ct);
        guard(await AdminPlan(c, t, id, ct));
        // Every edit appends a draft snapshot, including edits to an earlier draft. Existing agreements keep their version.
        await Exec(c, t, """
            DECLARE @Next int=(SELECT MAX(Number)+1 FROM billing.PlanVersions WHERE PlanId=@Id);
            INSERT billing.PlanVersions(PlanId,Number,Name,Description,TierOrder,TrialDays,MaxActiveSessions,IsPublic)
            VALUES(@Id,@Next,@Name,@Description,@Tier,@Trial,@Limit,@Public);
            UPDATE billing.Plans SET CurrentVersion=@Next,Revision=Revision+1 WHERE Id=@Id;
            """, ct, ("@Id", id), ("@Name", request.Name.Trim()), ("@Description", request.Description.Trim()), ("@Tier", request.TierOrder), ("@Trial", request.TrialDays), ("@Limit", request.MaxActiveSessions), ("@Public", request.IsPublic));
        await Audit(c, t, actor, null, "PlanVersionCreated", $"New draft entitlement version for {id}; old subscribers unchanged. Prices must be explicitly offered for this version.", now, ct);
        return await AdminPlan(c, t, id, ct);
    }, ct);

    public Task<BillingPlan> PublishPlanAsync(Guid actor, Guid id, int version, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        await CheckRevision(c, t, id, version, ct);
        var published = await Scalar<int>(c, t, "SELECT COUNT(*) FROM billing.PlanVersions WHERE PlanId=@Id AND Number=(SELECT CurrentVersion FROM billing.Plans WHERE Id=@Id) AND PublishedAt IS NOT NULL", ct, ("@Id", id));
        if (published != 0) throw new BillingException(409, "This entitlement version is already published.");
        await Exec(c, t, """
            UPDATE billing.PlanVersions SET PublishedAt=@Now WHERE PlanId=@Id AND Number=(SELECT CurrentVersion FROM billing.Plans WHERE Id=@Id) AND PublishedAt IS NULL;
            UPDATE billing.Plans SET Revision=Revision+1 WHERE Id=@Id;
            """, ct, ("@Id", id), ("@Now", now));
        await Audit(c, t, actor, null, "PlanPublished", $"Plan {id} draft published; no subscription activated.", now, ct);
        return await AdminPlan(c, t, id, ct);
    }, ct);

    public Task<BillingPlan> SetPlanActivationAsync(Guid actor, Guid id, BillingActivationRequest request, Action<BillingPlan> guard, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        await CheckRevision(c, t, id, request.Version, ct);
        guard(await AdminPlan(c, t, id, ct));
        await Exec(c, t, "UPDATE billing.Plans SET IsActive=@Active,Revision=Revision+1 WHERE Id=@Id", ct, ("@Active", request.IsActive), ("@Id", id));
        await Audit(c, t, actor, null, "PlanActivationChanged", $"Plan {id} active={request.IsActive}; existing subscribers unaffected.", now, ct);
        return await AdminPlan(c, t, id, ct);
    }, ct);

    public Task<BillingPlan> AddPriceAsync(Guid actor, Guid id, CreatePriceRequest request, Action<BillingPlan> guard, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        await CheckRevision(c, t, id, request.Version, ct);
        guard(await AdminPlan(c, t, id, ct));
        await Exec(c, t, """
            DECLARE @Version int=(SELECT CurrentVersion FROM billing.Plans WHERE Id=@Id);
            UPDATE billing.PlanPrices SET IsActive=0 WHERE PlanId=@Id AND PlanVersion=@Version AND IntervalMonths=@Interval AND Currency=@Currency AND IsActive=1;
            INSERT billing.PlanPrices(Id,PlanId,PlanVersion,IntervalMonths,Currency,Amount,IsActive)
                VALUES(@Price,@Id,@Version,@Interval,@Currency,@Amount,1);
            UPDATE billing.Plans SET Revision=Revision+1 WHERE Id=@Id;
            """, ct, ("@Id", id), ("@Price", Guid.NewGuid()), ("@Interval", request.IntervalMonths), ("@Currency", request.Currency), ("@Amount", request.Amount));
        await Audit(c, t, actor, null, "PriceOffered", $"New immutable INR price for plan {id}. Superseded price retained.", now, ct);
        return await AdminPlan(c, t, id, ct);
    }, ct);

    // ---- Administration: coupons and reporting ----

    private static async Task<BillingCoupon[]> ReadCoupons(SqlConnection c, SqlTransaction t, CancellationToken ct)
    {
        using var command = Command(c, t, "SELECT Id,Code,DiscountType,Value,Currency,StartsAt,EndsAt,MaxRedemptions,MaxPerUser,IsActive,Revision FROM billing.Coupons ORDER BY Code");
        await using var r = await command.ExecuteReaderAsync(ct);
        var result = new List<BillingCoupon>();
        while (await r.ReadAsync(ct)) result.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), Date(r, 6), r.IsDBNull(7) ? null : r.GetInt32(7), r.GetInt32(8), r.GetBoolean(9), r.GetInt32(10)));
        return result.ToArray();
    }

    public Task<BillingCoupon[]> GetCouponsAsync(CancellationToken ct) => Run(null, (c, t, _) => ReadCoupons(c, t, ct), ct);

    public Task<BillingCoupon> SaveCouponAsync(Guid actor, Guid? id, CouponRequest request, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        var code = request.Code.ToUpperInvariant();
        var coupons = await ReadCoupons(c, t, ct);
        var current = id is { } key ? coupons.SingleOrDefault(x => x.Id == key) : null;
        if (id is not null && current is null) throw new BillingException(404, "Coupon not found.");
        if (current is not null && current.Version != request.Version) throw new BillingException(409, "Coupon changed. Reload and retry.");
        if (coupons.Any(x => x.Code == code && x.Id != id)) throw new BillingException(409, "Coupon code already exists.");
        if (current is not null && await Scalar<int>(c, t, "SELECT COUNT(*) FROM billing.CouponRedemptions WHERE CouponId=@Id", ct, ("@Id", id)) > 0)
            throw new BillingException(409, "Redeemed coupon commitments cannot be rewritten. Create a new coupon.");
        var couponId = id ?? Guid.NewGuid();
        await Exec(c, t, current is null ? """
            INSERT billing.Coupons(Id,Code,DiscountType,Value,Currency,StartsAt,EndsAt,MaxRedemptions,MaxPerUser)
            VALUES(@Id,@Code,@Type,@Value,@Currency,@Start,@End,@Max,@PerUser);
            """ : """
            UPDATE billing.Coupons SET Code=@Code,DiscountType=@Type,Value=@Value,Currency=@Currency,StartsAt=@Start,EndsAt=@End,
              MaxRedemptions=@Max,MaxPerUser=@PerUser,Revision=Revision+1 WHERE Id=@Id;
            """, ct, ("@Id", couponId), ("@Code", code), ("@Type", request.DiscountType), ("@Value", request.Value), ("@Currency", request.Currency),
            ("@Start", request.StartsAt.ToUniversalTime()), ("@End", request.EndsAt?.ToUniversalTime()), ("@Max", request.MaxRedemptions), ("@PerUser", request.MaxPerUser));
        await Audit(c, t, actor, null, current is null ? "CouponCreated" : "CouponEdited", $"Coupon {couponId}; new coupons default inactive. Quotes never consume redemptions.", now, ct);
        return (await ReadCoupons(c, t, ct)).Single(x => x.Id == couponId);
    }, ct);

    public Task<BillingCoupon> SetCouponActivationAsync(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        var current = (await ReadCoupons(c, t, ct)).SingleOrDefault(x => x.Id == id) ?? throw new BillingException(404, "Coupon not found.");
        if (current.Version != request.Version) throw new BillingException(409, "Coupon changed. Reload and retry.");
        await Exec(c, t, "UPDATE billing.Coupons SET IsActive=@Active,Revision=Revision+1 WHERE Id=@Id", ct, ("@Id", id), ("@Active", request.IsActive));
        await Audit(c, t, actor, null, "CouponActivationChanged", $"Coupon {id} active={request.IsActive}; no existing commitment rewritten.", now, ct);
        return (await ReadCoupons(c, t, ct)).Single(x => x.Id == id);
    }, ct);

    public Task<BillingSubscriptionSummary[]> GetSubscriptionsAsync(int page, int pageSize, CancellationToken ct) => Run(null, async (c, t, now) =>
    {
        // Reporting is time-correct without taking every user's entitlement lock. The next user request materializes expiry.
        using var command = Command(c, t, """
            SELECT u.Id,COALESCE(NULLIF(CONCAT_WS(' ',u.FirstName,u.MiddleName,u.LastName),''),u.UserId),
                CASE WHEN s.UserId IS NULL OR (s.Status='Trialing' AND s.TrialEndsAt<=@Now) OR (s.Status='Active' AND s.CurrentPeriodEnd<=@Now) THEN N'Free' ELSE v.Name END,
                CASE WHEN s.UserId IS NULL OR (s.Status='Trialing' AND s.TrialEndsAt<=@Now) OR (s.Status='Active' AND s.CurrentPeriodEnd<=@Now) THEN N'Free' ELSE s.Status END,
                s.TrialEndsAt,s.CurrentPeriodEnd
            FROM dbo.Users u LEFT JOIN billing.Subscriptions s ON s.UserId=u.Id
            LEFT JOIN billing.PlanVersions v ON v.PlanId=s.PlanId AND v.Number=s.PlanVersion
            ORDER BY u.Id OFFSET @Offset ROWS FETCH NEXT @Size ROWS ONLY;
            """, ("@Now", now), ("@Offset", (page - 1) * pageSize), ("@Size", pageSize));
        await using var r = await command.ExecuteReaderAsync(ct);
        var result = new List<BillingSubscriptionSummary>();
        while (await r.ReadAsync(ct)) result.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), Date(r, 4), Date(r, 5)));
        return result.ToArray();
    }, ct);
}
