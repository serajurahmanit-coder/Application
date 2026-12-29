using Application.Core.Models.Billing;
using Application.Core.Repositories;
using Application.Core.Repositories.Billing;
using Application.Core.Services.Billing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Application.Identity.Tests;

/// <summary>Test-only entry point over the Core billing service so tests can seed state and drive the same layers the API uses.</summary>
public sealed class BillingStore(BillingService service)
{
    public static BillingStore Create(string connectionString, TimeProvider clock)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:CoreDatabase"] = connectionString
        }).Build();
        var repository = new SqlBillingRepository(new CoreSqlConnectionFactory(configuration), clock, NullLogger<SqlBillingRepository>.Instance);
        return new BillingStore(new BillingService(repository));
    }

    public static decimal RoundMoney(decimal amount) => BillingCalculator.RoundMoney(amount);
    public static (decimal Credit, decimal Charge) Prorate(decimal target, decimal? netPaid, DateTimeOffset start, DateTimeOffset end, DateTimeOffset now) =>
        BillingCalculator.Prorate(target, netPaid, start, end, now);
    public static decimal CouponDiscount(BillingCoupon coupon, string currency, decimal subtotal, DateTimeOffset now, int totalUses, int userUses) =>
        BillingCalculator.CouponDiscount(coupon, currency, subtotal, now, totalUses, userUses);

    public Task<BillingPlan[]> Plans(bool admin, CancellationToken ct) => service.GetPlansAsync(admin, ct);
    public Task<BillingAccount> Account(Guid user, CancellationToken ct) => service.GetAccountAsync(user, ct);
    public Task<BillingAccount> Trial(Guid user, bool withPaymentMethod, CancellationToken ct) => service.StartTrialAsync(user, withPaymentMethod, ct);
    public Task<BillingQuote> Quote(Guid user, QuoteRequest request, CancellationToken ct) => service.CreateQuoteAsync(user, request, ct);
    public Task<BillingAccount> Downgrade(Guid user, Guid target, CancellationToken ct) => service.ScheduleDowngradeAsync(user, target, ct);
    public Task<BillingAccount> Cancel(Guid user, CancellationToken ct) => service.CancelRenewalAsync(user, ct);
    public Task<BillingPlan> CreatePlan(Guid actor, CreatePlanRequest request, CancellationToken ct) => service.CreatePlanAsync(actor, request, ct);
    public Task<BillingPlan> EditPlan(Guid actor, Guid id, EditPlanRequest request, CancellationToken ct) => service.EditPlanAsync(actor, id, request, ct);
    public Task<BillingPlan> PublishPlan(Guid actor, Guid id, int version, CancellationToken ct) => service.PublishPlanAsync(actor, id, version, ct);
    public Task<BillingPlan> ActivatePlan(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct) => service.ActivatePlanAsync(actor, id, request, ct);
    public Task<BillingPlan> AddPrice(Guid actor, Guid id, CreatePriceRequest request, CancellationToken ct) => service.AddPriceAsync(actor, id, request, ct);
    public Task<BillingCoupon[]> Coupons(CancellationToken ct) => service.GetCouponsAsync(ct);
    public Task<BillingCoupon> SaveCoupon(Guid actor, Guid? id, CouponRequest request, CancellationToken ct) => service.SaveCouponAsync(actor, id, request, ct);
    public Task<BillingCoupon> ActivateCoupon(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct) => service.ActivateCouponAsync(actor, id, request, ct);
    public Task<BillingSubscriptionSummary[]> Subscriptions(int page, int pageSize, CancellationToken ct) => service.GetSubscriptionsAsync(page, pageSize, ct);
}
