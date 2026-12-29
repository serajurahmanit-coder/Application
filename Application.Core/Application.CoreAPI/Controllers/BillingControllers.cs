using Application.Core.Models.Billing;
using Application.Core.Services.Billing;
using Application.CoreAPI.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Application.CoreAPI.Controllers;

public sealed class BillingProblemFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not BillingException exception) return;
        context.Result = new ObjectResult(new ProblemDetails { Status = exception.StatusCode, Title = exception.Message }) { StatusCode = exception.StatusCode };
        context.ExceptionHandled = true;
    }
}

[ApiController, Authorize, Route("api/billing"), ServiceFilter(typeof(BillingProblemFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(16384)]
public sealed class BillingController(IBillingService billing, ICheckoutService checkout) : ControllerBase
{
    private Guid Owner => Guid.Parse(User.FindFirst("sub")!.Value);

    [HttpGet("catalog")]
    public Task<BillingCatalog> Catalog(CancellationToken ct) => billing.GetCatalogAsync(ct);

    [HttpGet("me")]
    public Task<BillingAccount> Me(CancellationToken ct) => billing.GetAccountAsync(Owner, ct);

    [HttpPost("trial")]
    public Task<BillingAccount> Trial(TrialRequest request, CancellationToken ct) => billing.StartTrialAsync(Owner, request.WithPaymentMethod, ct);

    [HttpPost("quotes")]
    public Task<BillingQuote> Quote(QuoteRequest request, CancellationToken ct) => billing.CreateQuoteAsync(Owner, request, ct);

    [HttpPost("checkout/orders"), Authorize(Policy = CoreAuthorization.UserPolicy)]
    public Task<CheckoutOrder> CreateOrder(CreateCheckoutOrderRequest request, CancellationToken ct) => checkout.CreateOrderAsync(Owner, request, ct);

    [HttpPost("checkout/verify"), Authorize(Policy = CoreAuthorization.UserPolicy)]
    public Task<BillingAccount> VerifyPayment(VerifyCheckoutRequest request, CancellationToken ct) => checkout.VerifyAsync(Owner, request, ct);

    [HttpPost("downgrade")]
    public Task<BillingAccount> Downgrade(DowngradeRequest request, CancellationToken ct) => billing.ScheduleDowngradeAsync(Owner, request.PlanId, ct);

    [HttpPost("cancel")]
    public Task<BillingAccount> Cancel(CancellationToken ct) => billing.CancelRenewalAsync(Owner, ct);
}

[ApiController, Authorize(Policy = CoreAuthorization.AdminPolicy), Route("api/admin/billing"), ServiceFilter(typeof(BillingProblemFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(16384)]
public sealed class AdminBillingController(IBillingService billing) : ControllerBase
{
    private Guid Actor => Guid.Parse(User.FindFirst("sub")!.Value);

    [HttpGet("plans")]
    public Task<BillingPlan[]> Plans(CancellationToken ct) => billing.GetPlansAsync(true, ct);

    [HttpPost("plans")]
    public Task<BillingPlan> Create(CreatePlanRequest request, CancellationToken ct) => billing.CreatePlanAsync(Actor, request, ct);

    [HttpPut("plans/{id:guid}")]
    public Task<BillingPlan> Edit(Guid id, EditPlanRequest request, CancellationToken ct) => billing.EditPlanAsync(Actor, id, request, ct);

    [HttpPost("plans/{id:guid}/publish")]
    public Task<BillingPlan> Publish(Guid id, BillingVersionRequest request, CancellationToken ct) => billing.PublishPlanAsync(Actor, id, request.Version, ct);

    [HttpPost("plans/{id:guid}/activation")]
    public Task<BillingPlan> Activate(Guid id, BillingActivationRequest request, CancellationToken ct) => billing.ActivatePlanAsync(Actor, id, request, ct);

    [HttpPost("plans/{id:guid}/prices")]
    public Task<BillingPlan> Price(Guid id, CreatePriceRequest request, CancellationToken ct) => billing.AddPriceAsync(Actor, id, request, ct);

    [HttpGet("coupons")]
    public Task<BillingCoupon[]> Coupons(CancellationToken ct) => billing.GetCouponsAsync(ct);

    [HttpPost("coupons")]
    public Task<BillingCoupon> CreateCoupon(CouponRequest request, CancellationToken ct) => billing.SaveCouponAsync(Actor, null, request, ct);

    [HttpPut("coupons/{id:guid}")]
    public Task<BillingCoupon> EditCoupon(Guid id, CouponRequest request, CancellationToken ct) => billing.SaveCouponAsync(Actor, id, request, ct);

    [HttpPost("coupons/{id:guid}/activation")]
    public Task<BillingCoupon> ActivateCoupon(Guid id, BillingActivationRequest request, CancellationToken ct) => billing.ActivateCouponAsync(Actor, id, request, ct);

    [HttpGet("subscriptions")]
    public Task<BillingSubscriptionSummary[]> Subscriptions([FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        billing.GetSubscriptionsAsync(page, pageSize, ct);
}
