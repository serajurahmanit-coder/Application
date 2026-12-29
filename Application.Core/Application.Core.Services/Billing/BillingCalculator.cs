using Application.Core.Models.Billing;

namespace Application.Core.Services.Billing;

/// <summary>Pure pricing rules: no storage, clock or configuration access.</summary>
public static class BillingCalculator
{
    public static decimal RoundMoney(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    public static (decimal Credit, decimal Charge) Prorate(decimal targetAmount, decimal? netPaid, DateTimeOffset start, DateTimeOffset end, DateTimeOffset now)
    {
        if (end <= start || now < start || now >= end) throw new BillingException(409, "A valid current paid period is required for proration.");
        var fraction = (decimal)(end - now).Ticks / (end - start).Ticks;
        return (RoundMoney((netPaid ?? 0m) * fraction), RoundMoney(targetAmount * fraction));
    }

    public static decimal CouponDiscount(BillingCoupon coupon, string currency, decimal subtotal, DateTimeOffset now, int totalUses, int userUses)
    {
        if (!coupon.IsActive || now < coupon.StartsAt || coupon.EndsAt <= now
            || (coupon.MaxRedemptions is { } maximum && totalUses >= maximum) || userUses >= coupon.MaxPerUser)
            throw new BillingException(409, "Coupon is inactive, outside its validity window, or its redemption limit has been reached.");
        if (subtotal <= 0) throw new BillingException(409, "Coupon requires a positive eligible service subtotal.");
        if (coupon.DiscountType == "Percentage" && coupon.Value is > 0 and <= 100 && coupon.Currency is null)
            return Math.Min(subtotal, RoundMoney(subtotal * coupon.Value / 100m));
        if (coupon.DiscountType == "FixedAmount" && coupon.Value > 0 && coupon.Currency == currency)
            return Math.Min(subtotal, RoundMoney(coupon.Value));
        throw new BillingException(409, "Coupon type, amount or currency is not eligible for this quote.");
    }

    public static BillingQuoteDraft Price(BillingQuoteInputs inputs, string? couponCode, DateTimeOffset now)
    {
        var s = inputs.Subscription;
        if (inputs.Currency != "INR" || inputs.IntervalMonths is not (1 or 3 or 12))
            throw new BillingException(409, "Only INR monthly, quarterly or yearly offers are supported.");
        decimal credit = 0, charge = inputs.Amount;
        if (s.Status == "Active")
        {
            if (inputs.PlanId == s.PlanId || inputs.TierOrder <= inputs.CurrentTierOrder)
                throw new BillingException(409, "Quotes for a paid period support higher-tier upgrades only. Schedule a downgrade instead.");
            if (s.Currency != inputs.Currency || s.Interval != inputs.IntervalMonths)
                throw new BillingException(409, "Immediate upgrade requires the same currency and calendar-month billing interval as the current paid period.");
            (credit, charge) = Prorate(inputs.Amount, s.NetPaid, s.Start!.Value, s.End!.Value, now);
        }
        // Trials have no paid-service credit and start a new full paid period only after future verified settlement.
        if (credit > charge) throw new BillingException(409, "This quote would require an unimplemented credit-balance/refund policy.");
        var subtotal = RoundMoney(charge - credit);
        decimal discount = 0;
        if (!string.IsNullOrWhiteSpace(couponCode))
        {
            var coupon = inputs.Coupon ?? throw new BillingException(409, "Coupon not found or ineligible.");
            discount = CouponDiscount(coupon, inputs.Currency, subtotal, now, inputs.CouponTotalUses, inputs.CouponUserUses);
        }
        return new(credit, charge, discount, RoundMoney(subtotal - discount));
    }
}
