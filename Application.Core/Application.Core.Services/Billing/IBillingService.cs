using Application.Core.Models.Billing;

namespace Application.Core.Services.Billing;

public interface IBillingService
{
    Task<BillingCatalog> GetCatalogAsync(CancellationToken ct);
    Task<BillingPlan[]> GetPlansAsync(bool admin, CancellationToken ct);
    Task<BillingAccount> GetAccountAsync(Guid user, CancellationToken ct);
    Task<BillingAccount> StartTrialAsync(Guid user, bool withPaymentMethod, CancellationToken ct);
    Task<BillingQuote> CreateQuoteAsync(Guid user, QuoteRequest request, CancellationToken ct);
    Task<BillingAccount> ScheduleDowngradeAsync(Guid user, Guid targetPlan, CancellationToken ct);
    Task<BillingAccount> CancelRenewalAsync(Guid user, CancellationToken ct);

    Task<BillingPlan> CreatePlanAsync(Guid actor, CreatePlanRequest request, CancellationToken ct);
    Task<BillingPlan> EditPlanAsync(Guid actor, Guid id, EditPlanRequest request, CancellationToken ct);
    Task<BillingPlan> PublishPlanAsync(Guid actor, Guid id, int version, CancellationToken ct);
    Task<BillingPlan> ActivatePlanAsync(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct);
    Task<BillingPlan> AddPriceAsync(Guid actor, Guid id, CreatePriceRequest request, CancellationToken ct);

    Task<BillingCoupon[]> GetCouponsAsync(CancellationToken ct);
    Task<BillingCoupon> SaveCouponAsync(Guid actor, Guid? id, CouponRequest request, CancellationToken ct);
    Task<BillingCoupon> ActivateCouponAsync(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct);
    Task<BillingSubscriptionSummary[]> GetSubscriptionsAsync(int page, int pageSize, CancellationToken ct);
}
