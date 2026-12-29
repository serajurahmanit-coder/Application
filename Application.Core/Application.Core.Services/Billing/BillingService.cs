using System.Text.RegularExpressions;
using Application.Core.Models.Billing;
using Application.Core.Repositories.Billing;

namespace Application.Core.Services.Billing;

public sealed class BillingService(IBillingRepository repository, RazorpaySettings? settings = null) : IBillingService
{
    private bool PaymentsEnabled => settings?.Enabled == true;
    private BillingAccount WithCapability(BillingAccount account) => account with { PaymentsEnabled = PaymentsEnabled, PaymentMessage = PaymentsEnabled ? BillingMessages.TestPayment : BillingMessages.Payment };
    public async Task<BillingCatalog> GetCatalogAsync(CancellationToken ct) =>
        new(await repository.GetPlansAsync(false, ct), PaymentsEnabled, PaymentsEnabled ? BillingMessages.TestPayment : BillingMessages.Payment);

    public Task<BillingPlan[]> GetPlansAsync(bool admin, CancellationToken ct) => repository.GetPlansAsync(admin, ct);

    public async Task<BillingAccount> GetAccountAsync(Guid user, CancellationToken ct) => WithCapability(await repository.GetAccountAsync(user, ct));

    public async Task<BillingAccount> StartTrialAsync(Guid user, bool withPaymentMethod, CancellationToken ct)
    {
        if (withPaymentMethod)
            throw new BillingException(503, "Card/UPI authorized trials are unavailable. No trial claim has been consumed.");
        return WithCapability(await repository.StartTrialAsync(user, state =>
        {
            if (state.Status != "Free" || state.TrialClaimed)
                throw new BillingException(409, "The once-per-account trial is unavailable or has already been used.");
        }, ct));
    }

    public async Task<BillingQuote> CreateQuoteAsync(Guid user, QuoteRequest request, CancellationToken ct)
    {
        if (request.CouponCode?.Length > 50) throw new BillingException(400, "Coupon code must be at most 50 characters.");
        var quote = await repository.CreateQuoteAsync(user, request.PlanPriceId, request.CouponCode,
            (inputs, now) => BillingCalculator.Price(inputs, request.CouponCode, now), ct);
        var payable = PaymentsEnabled && quote.TotalAmount > 0;
        var message = payable ? BillingMessages.TestPayment : PaymentsEnabled ? "Zero-value quotes cannot be checked out or activated automatically." : quote.Message;
        return quote with { PaymentAvailable = payable, Message = message };
    }

    public async Task<BillingAccount> ScheduleDowngradeAsync(Guid user, Guid targetPlan, CancellationToken ct) =>
        WithCapability(await repository.ScheduleDowngradeAsync(user, targetPlan, (s, now) =>
        {
            if (s.Status != "Active" || s.Start > now || s.End <= now)
                throw new BillingException(409, "A current paid service period is required to schedule a downgrade.");
            if (s.Provider is not null)
                throw new BillingException(409, "Gateway-linked changes require provider reconciliation, which is not configured.");
        }, ct));

    public async Task<BillingAccount> CancelRenewalAsync(Guid user, CancellationToken ct) =>
        WithCapability(await repository.CancelRenewalAsync(user, s =>
        {
            if (s.Provider is not null)
                throw new BillingException(409, "Provider cancellation is not configured. No external mandate or subscription has been cancelled.");
            if (s.Status == "Free") throw new BillingException(409, "Free has no renewal to cancel.");
        }, ct));

    private static void ValidatePlan(string name, string description, int tier, int trial, int limit)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || string.IsNullOrWhiteSpace(description) || description.Length > 1000
            || tier < 0 || tier > 100000 || trial is not (0 or 7) || limit is < 1 or > 1000)
            throw new BillingException(400, "Invalid plan: bounded name/description, tier 0–100000, trial 0 or 7 days and concurrent sessions 1–1000 are required.");
    }

    public Task<BillingPlan> CreatePlanAsync(Guid actor, CreatePlanRequest request, CancellationToken ct)
    {
        ValidatePlan(request.Name, request.Description, request.TierOrder, request.TrialDays, request.MaxActiveSessions);
        if (!Regex.IsMatch(request.Code ?? "", "^[A-Z][A-Z0-9_]{1,49}$") || request.Code == "FREE" || request.TierOrder == 0)
            throw new BillingException(400, "Use a unique uppercase tier code and positive tier order. Free is reserved.");
        if (request.TrialDays != 0) throw new BillingException(400, "Only the Professional tier supports the once-per-account trial.");
        return repository.CreatePlanAsync(actor, request, ct);
    }

    public Task<BillingPlan> EditPlanAsync(Guid actor, Guid id, EditPlanRequest request, CancellationToken ct)
    {
        ValidatePlan(request.Name, request.Description, request.TierOrder, request.TrialDays, request.MaxActiveSessions);
        return repository.EditPlanAsync(actor, id, request, plan =>
        {
            if (plan.Code == "FREE" && (request.TierOrder != 0 || request.TrialDays != 0 || !request.IsPublic))
                throw new BillingException(409, "The Free default must remain public, trial-free and tier zero.");
            if (plan.Code != "FREE" && request.TierOrder == 0) throw new BillingException(400, "Tier zero is reserved for Free.");
            if (plan.Code != "PROFESSIONAL" && request.TrialDays != 0) throw new BillingException(400, "Only Professional supports a trial.");
        }, ct);
    }

    public Task<BillingPlan> PublishPlanAsync(Guid actor, Guid id, int version, CancellationToken ct) =>
        repository.PublishPlanAsync(actor, id, version, ct);

    public Task<BillingPlan> ActivatePlanAsync(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct) =>
        repository.SetPlanActivationAsync(actor, id, request, plan =>
        {
            if (plan.Code == "FREE" && !request.IsActive) throw new BillingException(409, "The default Free plan cannot be deactivated.");
        }, ct);

    public Task<BillingPlan> AddPriceAsync(Guid actor, Guid id, CreatePriceRequest request, CancellationToken ct)
    {
        if (request.IntervalMonths is not (1 or 3 or 12) || request.Currency != "INR" || request.Amount <= 0 || request.Amount > 1000000000m || decimal.Round(request.Amount, 2) != request.Amount)
            throw new BillingException(400, "Prices require a 1/3/12 calendar-month interval, INR, and a positive amount up to 1000000000 with at most two decimals.");
        return repository.AddPriceAsync(actor, id, request, plan =>
        {
            if (plan.Code == "FREE") throw new BillingException(409, "Free cannot have recurring paid prices.");
        }, ct);
    }

    public Task<BillingCoupon[]> GetCouponsAsync(CancellationToken ct) => repository.GetCouponsAsync(ct);

    public static void ValidateCoupon(CouponRequest r)
    {
        if (!Regex.IsMatch(r.Code ?? "", "^[a-zA-Z0-9_-]{1,50}$"))
            throw new BillingException(400, "Coupon code must contain 1-50 letters, numbers, underscores or hyphens.");
        if (r.DiscountType is not ("Percentage" or "FixedAmount"))
            throw new BillingException(400, "Select Percentage or Fixed INR amount as the discount type.");
        if (r.Value <= 0 || r.Value > 1000000000m || decimal.Round(r.Value, 2) != r.Value)
            throw new BillingException(400, "Discount value must be positive, no greater than 1000000000, with at most two decimal places.");
        if (r.DiscountType == "Percentage" && (r.Value > 100 || r.Currency is not null))
            throw new BillingException(400, "Percentage discount must not exceed 100 and must not specify a currency.");
        if (r.DiscountType == "FixedAmount" && r.Currency != "INR")
            throw new BillingException(400, "Fixed amount coupons require INR currency.");
        if (r.MaxPerUser is < 1 or > 1000)
            throw new BillingException(400, "Maximum uses per user must be a whole number between 1 and 1000.");
        if (r.MaxRedemptions is <= 0 or > 1000000000)
            throw new BillingException(400, "Overall redemption limit must be a whole number between 1 and 1000000000, or left blank.");
        if (r.MaxRedemptions is { } maximum && r.MaxPerUser > maximum)
            throw new BillingException(400, "Maximum uses per user cannot exceed the overall redemption limit. Increase the overall limit or leave it blank.");
        if (r.StartsAt == default || r.EndsAt <= r.StartsAt)
            throw new BillingException(400, "Enter valid coupon dates; end must be after start.");
    }

    public Task<BillingCoupon> SaveCouponAsync(Guid actor, Guid? id, CouponRequest request, CancellationToken ct)
    {
        ValidateCoupon(request);
        return repository.SaveCouponAsync(actor, id, request, ct);
    }

    public Task<BillingCoupon> ActivateCouponAsync(Guid actor, Guid id, BillingActivationRequest request, CancellationToken ct) =>
        repository.SetCouponActivationAsync(actor, id, request, ct);

    public Task<BillingSubscriptionSummary[]> GetSubscriptionsAsync(int page, int pageSize, CancellationToken ct)
    {
        if (page is < 1 or > 100000 || pageSize is < 1 or > 100) throw new BillingException(400, "page must be 1–100000; pageSize 1–100.");
        return repository.GetSubscriptionsAsync(page, pageSize, ct);
    }
}
