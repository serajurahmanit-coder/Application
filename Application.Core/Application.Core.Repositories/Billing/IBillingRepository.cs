using Application.Core.Models.Billing;

namespace Application.Core.Repositories.Billing;

/// <summary>
/// Data access for subscriptions. Each method is one atomic unit of work. Callbacks let the service apply business rules
/// to the locked, current rows inside the same transaction without the repository owning those rules.
/// </summary>
public interface IBillingRepository
{
    Task<BillingPlan[]> GetPlansAsync(bool admin, CancellationToken ct);
    Task<BillingAccount> GetAccountAsync(Guid user, CancellationToken ct);
    Task<BillingAccount> StartTrialAsync(Guid user, Action<BillingSubscriptionState> guard, CancellationToken ct);
    Task<BillingAccount> ScheduleDowngradeAsync(Guid user, Guid targetPlan, Action<BillingSubscriptionState, DateTimeOffset> guard, CancellationToken ct);
    Task<BillingAccount> CancelRenewalAsync(Guid user, Action<BillingSubscriptionState> guard, CancellationToken ct);
    Task<BillingQuote> CreateQuoteAsync(Guid user, Guid planPriceId, string? couponCode,
        Func<BillingQuoteInputs, DateTimeOffset, BillingQuoteDraft> price, CancellationToken ct);

    Task<BillingPlan> CreatePlanAsync(Guid actor, CreatePlanRequest request, CancellationToken ct);
    Task<BillingPlan> EditPlanAsync(Guid actor, Guid id, EditPlanRequest request, Action<BillingPlan> guard, CancellationToken ct);
    Task<BillingPlan> PublishPlanAsync(Guid actor, Guid id, int version, CancellationToken ct);
    Task<BillingPlan> SetPlanActivationAsync(Guid actor, Guid id, BillingActivationRequest request, Action<BillingPlan> guard, CancellationToken ct);
    Task<BillingPlan> AddPriceAsync(Guid actor, Guid id, CreatePriceRequest request, Action<BillingPlan> guard, CancellationToken ct);

    Task<BillingCoupon[]> GetCouponsAsync(CancellationToken ct);
    Task<BillingCoupon> SaveCouponAsync(Guid actor, Guid? id, CouponRequest request, CancellationToken ct);
    Task<BillingCoupon> SetCouponActivationAsync(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct);
    Task<BillingSubscriptionSummary[]> GetSubscriptionsAsync(int page, int pageSize, CancellationToken ct);
}
