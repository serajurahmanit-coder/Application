using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Core.Models.Billing;

namespace Application.Identity.Tests;

public sealed partial class BillingTests
{
    [Fact]
    public async Task AdminApiSupportsDraftPublishActivationImmutablePricesAndBoundedSubscriptionArray()
    {
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        var admin = await database.CreateUserAsync(roleName: "Super Admin"); await Login(client, admin);
        var create = await client.PostAsJsonAsync("/api/admin/billing/plans", new { code = "API_" + Guid.NewGuid().ToString("N").ToUpperInvariant(), name = "API plan", description = "Contract test", tierOrder = 60, trialDays = 0, maxActiveSessions = 4, isPublic = true });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var plan = (await create.Content.ReadFromJsonAsync<BillingPlan>())!; Assert.Equal("Draft", plan.Status);
        using (var json = JsonDocument.Parse(await create.Content.ReadAsStringAsync()))
        {
            Assert.Equal(4, json.RootElement.GetProperty("maxActiveSessions").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("MaxActiveSessions", out _));
        }
        var edited = await client.PutAsJsonAsync($"/api/admin/billing/plans/{plan.Id}", new { name = "API revised", description = "New immutable snapshot", tierOrder = 60, trialDays = 0, maxActiveSessions = 5, isPublic = true, version = plan.Version });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode); var draft = (await edited.Content.ReadFromJsonAsync<BillingPlan>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/admin/billing/plans/{plan.Id}/publish", new { version = plan.Version })).StatusCode);
        var offer = await client.PostAsJsonAsync($"/api/admin/billing/plans/{plan.Id}/prices", new { intervalMonths = 12, currency = "INR", amount = 12000, version = draft.Version });
        Assert.Equal(HttpStatusCode.OK, offer.StatusCode); draft = (await offer.Content.ReadFromJsonAsync<BillingPlan>())!;
        var catalog = (await client.GetFromJsonAsync<BillingCatalog>("/api/billing/catalog"))!;
        Assert.DoesNotContain(catalog.Plans, p => p.Id == plan.Id); Assert.False(catalog.PaymentsEnabled);
        var publish = await client.PostAsJsonAsync($"/api/admin/billing/plans/{plan.Id}/publish", new { version = draft.Version });
        Assert.Equal(HttpStatusCode.OK, publish.StatusCode); var published = (await publish.Content.ReadFromJsonAsync<BillingPlan>())!;
        Assert.Equal("Published", published.Status);
        Assert.Contains((await client.GetFromJsonAsync<BillingCatalog>("/api/billing/catalog"))!.Plans, p => p.Id == plan.Id && p.Prices.Length == 1);
        var deactivate = await client.PostAsJsonAsync($"/api/admin/billing/plans/{plan.Id}/activation", new { isActive = false, version = published.Version });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        Assert.DoesNotContain((await client.GetFromJsonAsync<BillingCatalog>("/api/billing/catalog"))!.Plans, p => p.Id == plan.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/admin/billing/plans/{plan.Id}/activation", new { isActive = true, version = published.Version })).StatusCode);
        var summaries = await client.GetFromJsonAsync<BillingSubscriptionSummary[]>("/api/admin/billing/subscriptions?page=1&pageSize=1");
        Assert.NotNull(summaries); Assert.Single(summaries);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/admin/billing/subscriptions?pageSize=101")).StatusCode);
    }

    [Fact]
    public async Task CouponApiPreviewUsesAuthenticatedOwnerAndDoesNotRedeemOrActivate()
    {
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var adminClient = factory.Client(); using var member = factory.Client();
        var admin = await database.CreateUserAsync(roleName: "Super Admin"); var owner = await database.CreateUserAsync(); var other = await database.CreateUserAsync();
        await Login(adminClient, admin); await Login(member, owner);
        var price = await Price(Store(clock), admin.Id, "BUSINESS", 600);
        var code = "API_" + Guid.NewGuid().ToString("N");
        var request = new CouponRequest(code, "FixedAmount", 50, "INR", clock.Now.AddMinutes(-1), clock.Now.AddHours(1), 5, 1);
        var create = await adminClient.PostAsJsonAsync("/api/admin/billing/coupons", request);
        Assert.Equal(HttpStatusCode.OK, create.StatusCode); var coupon = (await create.Content.ReadFromJsonAsync<BillingCoupon>())!;
        Assert.False(coupon.IsActive);
        var edit = await adminClient.PutAsJsonAsync($"/api/admin/billing/coupons/{coupon.Id}", request with { Value = 60, Version = coupon.Version });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode); coupon = (await edit.Content.ReadFromJsonAsync<BillingCoupon>())!;
        Assert.Equal(HttpStatusCode.Conflict, (await adminClient.PutAsJsonAsync($"/api/admin/billing/coupons/{coupon.Id}", request with { Version = 1 })).StatusCode);
        var activate = await adminClient.PostAsJsonAsync($"/api/admin/billing/coupons/{coupon.Id}/activation", new { isActive = true, version = coupon.Version });
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        var quoteResponse = await member.PostAsJsonAsync("/api/billing/quotes", new { planPriceId = Offered(price), couponCode = code, userId = other.Id });
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode); var quote = (await quoteResponse.Content.ReadFromJsonAsync<BillingQuote>())!;
        Assert.Equal(540, quote.TotalAmount); Assert.Null(quote.TaxAmount); Assert.False(quote.PaymentAvailable);
        Assert.Equal(owner.Id, await Scalar<Guid>("SELECT UserId FROM billing.Quotes WHERE Id=@Id", quote.Id));
        Assert.Equal("Free", (await member.GetFromJsonAsync<BillingAccount>("/api/billing/me"))!.Status);
        Assert.Equal(0, await Scalar<int>("SELECT COUNT(*) FROM billing.CouponRedemptions WHERE UserId=@Id", owner.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsJsonAsync("/api/billing/checkouts", new { quoteId = quote.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await adminClient.PostAsJsonAsync("/api/admin/billing/coupons", request with { Code = "BAD", Currency = "USD" })).StatusCode);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(6, true)]
    public async Task FixedInrCouponAcceptsTwentyWithSixUsesAndReportsInvalidCaps(int? overallLimit, bool hasEnd)
    {
        var clock = new Clock();
        using var factory = new Factory(database.ConnectionString, clock);
        using var client = factory.Client();
        var admin = await database.CreateUserAsync(roleName: "Super Admin");
        await Login(client, admin);
        var request = new CouponRequest("NEWYEAR_" + Guid.NewGuid().ToString("N"), "FixedAmount", 20m, "INR",
            clock.Now, hasEnd ? clock.Now.AddDays(1) : null, overallLimit, 6);
        var create = await client.PostAsJsonAsync("/api/admin/billing/coupons", request);
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        var coupon = (await create.Content.ReadFromJsonAsync<BillingCoupon>())!;
        Assert.Equal(20m, coupon.Value);
        Assert.Equal("FixedAmount", coupon.DiscountType);
        Assert.Equal("INR", coupon.Currency);
        Assert.Equal(6, coupon.MaxPerUser);
        Assert.Equal(overallLimit, coupon.MaxRedemptions);
        Assert.Equal(request.EndsAt, coupon.EndsAt);
        var invalid = await client.PutAsJsonAsync($"/api/admin/billing/coupons/{coupon.Id}",
            request with { MaxRedemptions = 5, Version = coupon.Version });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var error = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync());
        Assert.Equal("Maximum uses per user cannot exceed the overall redemption limit. Increase the overall limit or leave it blank.",
            error.RootElement.GetProperty("title").GetString());
        var update = await client.PutAsJsonAsync($"/api/admin/billing/coupons/{coupon.Id}",
            request with { Value = 20.50m, Version = coupon.Version });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(20.50m, (await update.Content.ReadFromJsonAsync<BillingCoupon>())!.Value);
    }

    [Fact]
    public async Task UserApiCancellationPreservesOriginalTrialBoundaryAndIgnoresSpoofedOwner()
    {
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        var owner = await database.CreateUserAsync(); var other = await database.CreateUserAsync(); await Login(client, owner);
        var trial = await client.PostAsJsonAsync("/api/billing/trial", new { withPaymentMethod = false, userId = other.Id });
        Assert.Equal(HttpStatusCode.OK, trial.StatusCode); var original = (await trial.Content.ReadFromJsonAsync<BillingAccount>())!;
        var cancel = await client.PostAsJsonAsync("/api/billing/cancel", new { });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode); var account = (await cancel.Content.ReadFromJsonAsync<BillingAccount>())!;
        Assert.True(account.CancelAtPeriodEnd); Assert.Equal("Trialing", account.Status); Assert.Equal(original.TrialEndsAt, account.TrialEndsAt);
        Assert.Equal("Free", (await Store(clock).Account(other.Id, Ct)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/billing/downgrade", new { planId = original.PlanId })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/billing/trial", new { withPaymentMethod = false })).StatusCode);
    }

    [Fact]
    public async Task LatestPublishedPolicyCannotResurrectOldTrialOrOldLowerTier()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        var pro = await Plan(store, "PROFESSIONAL");
        var disabled = await store.EditPlan(admin.Id, pro.Id, new(pro.Name, pro.Description, 20, 0, 2, true, pro.Version), Ct);
        disabled = await store.PublishPlan(admin.Id, pro.Id, disabled.Version, Ct);
        try
        {
            Assert.False((await store.Account(user.Id, Ct)).TrialAvailable);
            Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Trial(user.Id, false, Ct))).StatusCode);
        }
        finally
        {
            var restore = await store.EditPlan(admin.Id, pro.Id, new("Professional", pro.Description, 20, 7, 2, true, disabled.Version), Ct);
            await store.PublishPlan(admin.Id, pro.Id, restore.Version, Ct);
        }
        var lower = await store.CreatePlan(admin.Id, new("POLICY_" + Guid.NewGuid().ToString("N").ToUpperInvariant(), "Former lower", "Version test", 5, 0, 1, true), Ct);
        lower = await store.PublishPlan(admin.Id, lower.Id, lower.Version, Ct);
        lower = await store.EditPlan(admin.Id, lower.Id, new("Now higher", "Version test", 99, 0, 1, true, lower.Version), Ct);
        lower = await store.PublishPlan(admin.Id, lower.Id, lower.Version, Ct);
        await Paid(user.Id, "BUSINESS", clock.Now.AddDays(-1), clock.Now.AddDays(29));
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Downgrade(user.Id, lower.Id, Ct))).StatusCode);
    }

    [Fact]
    public async Task PaidCreditNeedsSettlementEvidenceAndScheduledUnpaidTargetFallsBackToFree()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        var target = await Price(store, admin.Id, "BUSINESS", 900);
        await Paid(user.Id, "PROFESSIONAL", clock.Now.AddDays(-10), clock.Now.AddDays(20), 300);
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET PaidServiceReference=NULL WHERE UserId=@Id", user.Id);
        Assert.Equal(0, (await store.Quote(user.Id, new(Offered(target), null), Ct)).CreditAmount);
        var basic = await Plan(store, "BASIC"); var scheduled = await store.Downgrade(user.Id, basic.Id, Ct);
        clock.Now = scheduled.CurrentPeriodEnd!.Value;
        Assert.Equal("Free", (await store.Account(user.Id, Ct)).Status);
        Assert.Equal(1, await Scalar<int>("SELECT MaxActiveSessions FROM dbo.Users WHERE Id=@Id", user.Id));
    }

    [Fact]
    public async Task DatabaseRejectsMutationOfIssuedQuotesPricesPublishedVersionsAndTrialClaims()
    {
        var clock = new Clock();
        var store = Store(clock);
        var admin = await database.CreateUserAsync(roleName: "Admin");
        var user = await database.CreateUserAsync();
        var plan = await Price(store, admin.Id, "BUSINESS", 750);
        var quote = await store.Quote(user.Id, new(Offered(plan), null), Ct);
        var quoteError = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => database.ExecuteAsync("UPDATE billing.Quotes SET ExpiresAt=DATEADD(day,1,ExpiresAt) WHERE Id=@Id", quote.Id));
        Assert.Equal(50012, quoteError.Number);
        var priceError = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => database.ExecuteAsync("UPDATE billing.PlanPrices SET Amount=1 WHERE Id=@Id", Offered(plan)));
        Assert.Equal(50013, priceError.Number);
        var versionError = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => database.ExecuteAsync("UPDATE billing.PlanVersions SET MaxActiveSessions=99 WHERE PlanId=@Id AND PublishedAt IS NOT NULL", plan.Id));
        Assert.Equal(50014, versionError.Number);
        await store.Trial(user.Id, false, Ct);
        var trialError = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => database.ExecuteAsync("DELETE billing.TrialClaims WHERE UserId=@Id", user.Id));
        Assert.Equal(50015, trialError.Number);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.TrialClaims WHERE UserId=@Id", user.Id));
    }
}
