using System.ComponentModel.DataAnnotations;

namespace Application.Core.Models.Billing;

public sealed record BillingCatalog(BillingPlan[] Plans, bool PaymentsEnabled, string PaymentMessage);
public sealed record BillingPlan(Guid Id, string Code, string Name, string Description, int TierOrder, bool IsActive, bool IsPublic, int Version, int TrialDays, int MaxActiveSessions, BillingPrice[] Prices, string Status = "Published");
public sealed record BillingPrice(Guid Id, int IntervalMonths, string Currency, decimal Amount, bool IsActive);
public sealed record BillingAccount(Guid SubscriptionId, Guid PlanId, string PlanCode, string PlanName, string Status, DateTimeOffset? TrialEndsAt, DateTimeOffset? CurrentPeriodStart, DateTimeOffset? CurrentPeriodEnd, bool CancelAtPeriodEnd, int MaxActiveSessions, bool TrialAvailable, string? ScheduledPlanName, bool PaymentsEnabled, string PaymentMessage);
public sealed record BillingQuote(Guid Id, string PlanName, string Currency, decimal CreditAmount, decimal ChargeAmount, decimal DiscountAmount, decimal? TaxAmount, decimal TotalAmount, DateTimeOffset ExpiresAt, bool PaymentAvailable, string Message);
public sealed record BillingCoupon(Guid Id, string Code, string DiscountType, decimal Value, string? Currency, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, int? MaxRedemptions, int MaxPerUser, bool IsActive, int Version);
public sealed record BillingSubscriptionSummary(Guid UserId, string DisplayName, string PlanName, string Status, DateTimeOffset? TrialEndsAt, DateTimeOffset? CurrentPeriodEnd);
public sealed record TrialRequest(bool WithPaymentMethod);
public sealed record QuoteRequest(Guid PlanPriceId, [StringLength(50)] string? CouponCode);
public sealed record DowngradeRequest(Guid PlanId);
public sealed record BillingVersionRequest([Range(1, int.MaxValue)] int Version);
public sealed record BillingActivationRequest(bool IsActive, [Range(1, int.MaxValue)] int Version);
public sealed record CreatePlanRequest(
    [Required, RegularExpression("^[A-Z][A-Z0-9_]{1,49}$")] string Code,
    [Required, StringLength(100)] string Name,
    [Required, StringLength(1000)] string Description,
    [Range(1, 100000)] int TierOrder,
    [Range(0, 7)] int TrialDays,
    [Range(1, 1000)] int MaxActiveSessions, bool IsPublic);
public sealed record EditPlanRequest(
    [Required, StringLength(100)] string Name,
    [Required, StringLength(1000)] string Description,
    [Range(0, 100000)] int TierOrder,
    [Range(0, 7)] int TrialDays,
    [Range(1, 1000)] int MaxActiveSessions, bool IsPublic,
    [Range(1, int.MaxValue)] int Version);
public sealed record CreatePriceRequest(int IntervalMonths,
    [Required, StringLength(3)] string Currency, decimal Amount,
    [Range(1, int.MaxValue)] int Version);
public sealed record CouponRequest(
    [Required, RegularExpression("^[a-zA-Z0-9_-]{1,50}$")] string Code,
    [Required] string DiscountType, decimal Value,
    [StringLength(3)] string? Currency, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    int? MaxRedemptions, int MaxPerUser, int? Version = null);

/// <summary>Current subscription row as read inside a repository transaction.</summary>
public sealed record BillingSubscriptionState(Guid Id, Guid PlanId, int PlanVersion, string Status, DateTimeOffset? TrialEnd,
    DateTimeOffset? Start, DateTimeOffset? End, bool Cancel, Guid? ScheduledPlanId, decimal? NetPaid,
    string? Currency, int? Interval, string? Provider, int Revision, bool TrialClaimed);

/// <summary>Facts a repository gathers so the service can price a quote without touching storage.</summary>
public sealed record BillingQuoteInputs(BillingSubscriptionState Subscription, Guid PlanId, int PlanVersion, string PlanName,
    int TierOrder, int IntervalMonths, string Currency, decimal Amount, int CurrentTierOrder,
    BillingCoupon? Coupon, int CouponTotalUses, int CouponUserUses);

/// <summary>Priced result persisted by the repository together with the inputs used.</summary>
public sealed record BillingQuoteDraft(decimal Credit, decimal Charge, decimal Discount, decimal Total);

public sealed class BillingException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
