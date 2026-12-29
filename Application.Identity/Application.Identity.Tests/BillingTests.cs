using System.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Application.Core.Models.Billing;
using Application.Core.Services.Billing;
using Application.CoreAPI.Controllers;
using Application.Identity.Contracts;
using Application.Identity.Controllers;
using Application.Identity.Models;
using Application.Identity.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Application.Identity.Tests;

public sealed partial class BillingTests(SqlDatabaseFixture database) : IClassFixture<SqlDatabaseFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    // Identity owns sign-in and roles; Core owns billing. One client talks to both in-process hosts like the Angular proxy does.
    private sealed class Factory : IDisposable
    {
        private sealed class Identity(string connection, Clock clock, string signingKey) : WebApplicationFactory<AuthController>
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                builder.UseEnvironment("Development");
                builder.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock));
                builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:IdentityDatabase"] = connection,
                    ["Jwt:Issuer"] = "billing-tests",
                    ["Jwt:Audience"] = "billing-tests",
                    ["Jwt:SigningKey"] = signingKey,
                    ["DevelopmentMobileOtp:Enabled"] = "false"
                }));
            }
        }
        private sealed class Core(string connection, Clock clock, string signingKey, Identity identity, IRazorpayGateway? gateway) : WebApplicationFactory<WeatherForecastController>
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                builder.UseEnvironment("Development");
                builder.ConfigureTestServices(s =>
                {
                    s.AddSingleton<TimeProvider>(clock);
                    if (gateway is not null) s.AddSingleton(gateway);
                    s.AddHttpClient("IdentityAccount").ConfigurePrimaryHttpMessageHandler(() => identity.Server.CreateHandler());
                });
                builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:CoreDatabase"] = connection,
                    ["IdentityApi:BaseUrl"] = "https://localhost",
                    ["Jwt:Issuer"] = "billing-tests",
                    ["Jwt:Audience"] = "billing-tests",
                    ["Jwt:SigningKey"] = signingKey,
                    ["Razorpay:KeyId"] = gateway is null ? null : "rzp_test_FakeKey",
                    ["Razorpay:KeySecret"] = gateway is null ? null : "gateway-test-secret",
                    ["Razorpay:WebhookSecret"] = gateway is null ? null : "webhook-test-secret"
                }));
            }
        }
        private sealed class Router(HttpMessageHandler identity, HttpMessageHandler core) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                var isCore = path.StartsWith("/api/billing", StringComparison.Ordinal) || path.StartsWith("/api/admin/billing", StringComparison.Ordinal)
                    || path.StartsWith("/api/customers", StringComparison.Ordinal) || path.StartsWith("/api/tickets", StringComparison.Ordinal)
                    || path.StartsWith("/api/payments", StringComparison.Ordinal) || path.StartsWith("/api/reports", StringComparison.Ordinal);
                return new HttpMessageInvoker(isCore ? core : identity).SendAsync(request, cancellationToken);
            }
        }

        private readonly Identity identity;
        private readonly Core core;
        public Factory(string connection, Clock clock, IRazorpayGateway? gateway = null)
        {
            var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
            identity = new Identity(connection, clock, signingKey);
            core = new Core(connection, clock, signingKey, identity, gateway);
        }
        public HttpClient Client() => new(new Router(identity.Server.CreateHandler(), core.Server.CreateHandler()), disposeHandler: true)
        {
            BaseAddress = new Uri("https://localhost")
        };
        public void Dispose()
        {
            core.Dispose();
            identity.Dispose();
        }
    }
    private BillingStore Store(Clock clock) => BillingStore.Create(database.ConnectionString, clock);
    private async Task<T> Scalar<T>(string sql, Guid id)
    {
        await using var c = new SqlConnection(database.ConnectionString); await c.OpenAsync();
        using var command = new SqlCommand(sql, c); command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        return (T)(await command.ExecuteScalarAsync())!;
    }
    private static async Task<TokenResponse> Login(HttpClient client, IdentityUser user)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, SqlDatabaseFixture.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return tokens;
    }
    private async Task<BillingPlan> Plan(BillingStore store, string code) => (await store.Plans(true, Ct)).Single(p => p.Code == code);
    private async Task<BillingPlan> Price(BillingStore store, Guid actor, string code, decimal amount = 900m, int interval = 1)
    {
        var p = await Plan(store, code);
        return await store.AddPrice(actor, p.Id, new(interval, "INR", amount, p.Version), Ct);
    }
    private static Guid Offered(BillingPlan plan, int interval = 1) => plan.Prices.Single(p => p.IntervalMonths == interval && p.IsActive).Id;
    private async Task Paid(Guid user, string code, DateTimeOffset start, DateTimeOffset end, decimal? netPaid = 300m, int months = 1, string currency = "INR")
    {
        var clock = new Clock(); await Store(clock).Account(user, Ct);
        await using var c = new SqlConnection(database.ConnectionString); await c.OpenAsync();
        using var command = new SqlCommand("""
            UPDATE billing.Subscriptions SET PlanId=p.Id,PlanVersion=p.CurrentVersion,Status='Active',TrialEndsAt=NULL,
                CurrentPeriodStart=@Start,CurrentPeriodEnd=@End,NetPaidAmount=@Paid,PaidServiceReference='fixture-verified-settlement',PaidCurrency=@Currency,PaidIntervalMonths=@Months
            FROM billing.Subscriptions s CROSS JOIN billing.Plans p WHERE s.UserId=@User AND p.Code=@Code;
            """, c);
        command.Parameters.AddWithValue("@User", user); command.Parameters.AddWithValue("@Code", code);
        command.Parameters.AddWithValue("@Start", start); command.Parameters.AddWithValue("@End", end);
        command.Parameters.AddWithValue("@Paid", (object?)netPaid ?? DBNull.Value); command.Parameters.AddWithValue("@Currency", currency); command.Parameters.AddWithValue("@Months", months);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task ApiRequiresAuthenticationAndAuthoritativeAdminRole()
    {
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/billing/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/billing/plans")).StatusCode);
        var user = await database.CreateUserAsync(); await Login(client, user);
        foreach (var route in new[] { "plans", "coupons", "subscriptions" })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/billing/" + route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/admin/billing/plans", new { })).StatusCode);
        var admin = await database.CreateUserAsync(roleName: "Admin"); await Login(client, admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/billing/plans")).StatusCode);
        var superAdmin = await database.CreateUserAsync(roleName: "Super Admin"); await Login(client, superAdmin);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/admin/billing/plans")).StatusCode);
        await database.ExecuteAsync("DELETE ur FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.Id=ur.RoleId WHERE ur.UserId=@Id AND r.Name='Super Admin'", superAdmin.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/admin/billing/plans")).StatusCode);
    }

    [Fact]
    public async Task FreeProvisioningIsRaceSafeAndCatalogueNeverInventsPaidPrices()
    {
        var clock = new Clock(); var store = Store(clock); var user = await database.CreateUserAsync();
        var accounts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.Account(user.Id, Ct)));
        Assert.All(accounts, a => { Assert.Equal("Free", a.Status); Assert.Equal(1, a.MaxActiveSessions); Assert.False(a.PaymentsEnabled); });
        Assert.Single(accounts.Select(a => a.SubscriptionId).Distinct());
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Subscriptions WHERE UserId=@Id", user.Id));
        // Migration seeds retain null unpublished price placeholders, never zero or invented paid offers.
        Assert.Equal(12, await Scalar<int>("SELECT COUNT(*) FROM billing.PlanPrices WHERE Amount IS NULL AND IsActive=0", user.Id));
        var catalog = await store.Plans(false, Ct);
        Assert.Contains(catalog, p => p.Code == "FREE"); Assert.Contains(catalog, p => p.Code == "PROFESSIONAL");
        Assert.All(catalog, p => Assert.Equal("Published", p.Status));
    }

    [Fact]
    public async Task AuthorizedTrialIs503AndDoesNotConsumeClaimThenConcurrentNoCardClaimsHaveOneWinner()
    {
        var clock = new Clock(); using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        var user = await database.CreateUserAsync(); await Login(client, user);
        var disabled = await client.PostAsJsonAsync("/api/billing/trial", new { withPaymentMethod = true });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, disabled.StatusCode);
        Assert.Contains("No trial claim", await disabled.Content.ReadAsStringAsync());
        Assert.Equal(0, await Scalar<int>("SELECT COUNT(*) FROM billing.TrialClaims WHERE UserId=@Id", user.Id));
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.PostAsJsonAsync("/api/billing/trial", new { withPaymentMethod = false })));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var account = (await responses.Single(r => r.StatusCode == HttpStatusCode.OK).Content.ReadFromJsonAsync<BillingAccount>())!;
        Assert.Equal("PROFESSIONAL", account.PlanCode); Assert.Equal("Trialing", account.Status);
        Assert.Equal(clock.Now.AddDays(7), account.TrialEndsAt); Assert.Equal(2, account.MaxActiveSessions); Assert.False(account.TrialAvailable);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.TrialClaims WHERE UserId=@Id", user.Id));
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Events WHERE UserId=@Id AND Action='BillingTrialStarted'", user.Id));
    }

    [Fact]
    public async Task ExpiryAtExactBoundaryReturnsFreeNeverResetsTrialAndReauthenticatesOverLimitSessions()
    {
        var clock = new Clock(); var store = Store(clock); var user = await database.CreateUserAsync();
        var trial = await store.Trial(user.Id, false, Ct);
        await database.ExecuteAsync("INSERT dbo.RefreshSessions(Id,UserId,ExpiresAt,AccessTokenExpiresAt) VALUES(NEWID(),@Id,DATEADD(day,10,SYSDATETIMEOFFSET()),SYSDATETIMEOFFSET()),(NEWID(),@Id,DATEADD(day,10,SYSDATETIMEOFFSET()),SYSDATETIMEOFFSET())", user.Id);
        clock.Now = trial.TrialEndsAt!.Value.AddTicks(-1);
        Assert.Equal("Trialing", (await store.Account(user.Id, Ct)).Status);
        clock.Now = clock.Now.AddTicks(1);
        var account = await store.Account(user.Id, Ct);
        Assert.Equal("Free", account.Status); Assert.Equal(1, account.MaxActiveSessions); Assert.False(account.TrialAvailable);
        Assert.Equal(0, await Scalar<int>("SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId=@Id AND RevokedAt IS NULL", user.Id));
        Assert.Equal(1, await Scalar<int>("SELECT TokenVersion FROM dbo.Users WHERE Id=@Id", user.Id));
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Trial(user.Id, false, Ct))).StatusCode);
        await store.Account(user.Id, Ct);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Events WHERE UserId=@Id AND Action='EntitlementExpired'", user.Id));
    }

    [Fact]
    public async Task SignInExpiresTrialBeforeAdmissionAndRefreshMaterializesExpiryEvenWhenRejected()
    {
        var clock = new Clock(); var store = Store(clock); var user = await database.CreateUserAsync();
        await store.Trial(user.Id, false, Ct);
        using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        var first = await Login(client, user);
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET TrialEndsAt=DATEADD(day,-1,SYSDATETIMEOFFSET()) WHERE UserId=@Id", user.Id);
        // A too-early refresh still must persist entitlement expiry, not roll it back with token rejection.
        var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Equal("Free", await Scalar<string>("SELECT Status FROM billing.Subscriptions WHERE UserId=@Id", user.Id));
        Assert.Equal(1, await Scalar<int>("SELECT MaxActiveSessions FROM dbo.Users WHERE Id=@Id", user.Id));
        var other = await database.CreateUserAsync(); await store.Trial(other.Id, false, Ct);
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET TrialEndsAt=DATEADD(day,-1,SYSDATETIMEOFFSET()) WHERE UserId=@Id", other.Id);
        await Login(client, other);
        Assert.Equal("Free", await Scalar<string>("SELECT Status FROM billing.Subscriptions WHERE UserId=@Id", other.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(other.UserId, SqlDatabaseFixture.Password))).StatusCode);
    }

    [Fact]
    public async Task TrialSessionAllowanceUsesExistingConcurrentSessionAdmission()
    {
        var clock = new Clock(); var user = await database.CreateUserAsync(); await Store(clock).Trial(user.Id, false, Ct);
        using var factory = new Factory(database.ConnectionString, clock); using var client = factory.Client();
        await Login(client, user); await Login(client, user);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.UserId, SqlDatabaseFixture.Password))).StatusCode);
        Assert.Equal(2, await Scalar<int>("SELECT COUNT(*) FROM dbo.RefreshSessions WHERE UserId=@Id AND RevokedAt IS NULL", user.Id));
    }

    [Fact]
    public async Task PlanDraftPublishStaleRevisionPriceImmutabilityAndExistingEntitlementSnapshot()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        var trial = await store.Trial(user.Id, false, Ct); var pro = await Plan(store, "PROFESSIONAL");
        var draft = await store.EditPlan(admin.Id, pro.Id, new("Professional revised", "Versioned entitlement", 20, 7, 3, true, pro.Version), Ct);
        Assert.Equal("Draft", draft.Status);
        Assert.Equal(2, (await store.Account(user.Id, Ct)).MaxActiveSessions);
        Assert.Equal(2, (await store.Plans(false, Ct)).Single(p => p.Id == pro.Id).MaxActiveSessions);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.PublishPlan(admin.Id, pro.Id, pro.Version, Ct))).StatusCode);
        var published = await store.PublishPlan(admin.Id, pro.Id, draft.Version, Ct);
        Assert.Equal("Published", published.Status); Assert.Equal(3, (await store.Plans(false, Ct)).Single(p => p.Id == pro.Id).MaxActiveSessions);
        Assert.Equal(2, (await store.Account(user.Id, Ct)).MaxActiveSessions);
        var priced = await store.AddPrice(admin.Id, pro.Id, new(1, "INR", 900, published.Version), Ct); var old = Offered(priced);
        var repriced = await store.AddPrice(admin.Id, pro.Id, new(1, "INR", 950, priced.Version), Ct);
        Assert.Equal(900, repriced.Prices.Single(p => p.Id == old).Amount); Assert.False(repriced.Prices.Single(p => p.Id == old).IsActive);
        Assert.Equal(950, repriced.Prices.Single(p => p.IsActive).Amount); Assert.NotEqual(old, Offered(repriced));
        Assert.Equal("Trialing", (await store.Account(user.Id, Ct)).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(old, null), Ct))).StatusCode);
        var restore = await store.EditPlan(admin.Id, pro.Id, new("Professional", "Initial configurable concurrent-session entitlement", 20, 7, 2, true, repriced.Version), Ct);
        await store.PublishPlan(admin.Id, pro.Id, restore.Version, Ct);
    }

    [Fact]
    public async Task NewTierIsDraftAndFreeDefaultCannotBeHiddenDeactivatedDuplicatedOrPriced()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin");
        var code = "EXTRA_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        var draft = await store.CreatePlan(admin.Id, new(code, "Extra", "Draft only", 60, 0, 3, true), Ct);
        Assert.Equal("Draft", draft.Status); Assert.DoesNotContain(await store.Plans(false, Ct), p => p.Id == draft.Id);
        var published = await store.PublishPlan(admin.Id, draft.Id, draft.Version, Ct);
        Assert.Contains(await store.Plans(false, Ct), p => p.Id == published.Id);
        var free = await Plan(store, "FREE");
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.ActivatePlan(admin.Id, free.Id, new(false, free.Version), Ct))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.AddPrice(admin.Id, free.Id, new(1, "INR", 10, free.Version), Ct))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.EditPlan(admin.Id, free.Id, new("Free", "Default", 0, 0, 1, false, free.Version), Ct))).StatusCode);
    }

    [Fact]
    public async Task QuotesPersistImmutableInputsAndDiscountSnapshotsWithoutActivationOrRedemptions()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        var price = await Price(store, admin.Id, "BUSINESS", 900);
        var coupon = await store.SaveCoupon(admin.Id, null, new("SAVE_" + Guid.NewGuid().ToString("N"), "Percentage", 10, null, clock.Now.AddMinutes(-1), clock.Now.AddDays(1), 5, 1), Ct);
        coupon = await store.ActivateCoupon(admin.Id, coupon.Id, new(true, coupon.Version), Ct);
        var quote = await store.Quote(user.Id, new(Offered(price), coupon.Code), Ct);
        Assert.Equal(0, quote.CreditAmount); Assert.Equal(900, quote.ChargeAmount); Assert.Equal(90, quote.DiscountAmount); Assert.Equal(810, quote.TotalAmount);
        Assert.Null(quote.TaxAmount); Assert.False(quote.PaymentAvailable); Assert.Equal(clock.Now.AddMinutes(15), quote.ExpiresAt);
        Assert.Equal("Free", (await store.Account(user.Id, Ct)).Status);
        var snapshot = await Scalar<string>("SELECT Snapshot FROM billing.Quotes WHERE Id=@Id", quote.Id);
        var inputs = await Scalar<string>("SELECT Inputs FROM billing.Quotes WHERE Id=@Id", quote.Id);
        using (var json = JsonDocument.Parse(inputs)) Assert.Equal(900, json.RootElement.GetProperty("targetAmount").GetDecimal());
        await Price(store, admin.Id, "BUSINESS", 1200);
        await store.SaveCoupon(admin.Id, coupon.Id, new(coupon.Code, "Percentage", 20, null, coupon.StartsAt, coupon.EndsAt, 5, 1, coupon.Version), Ct);
        Assert.Equal(snapshot, await Scalar<string>("SELECT Snapshot FROM billing.Quotes WHERE Id=@Id", quote.Id));
        Assert.Equal(inputs, await Scalar<string>("SELECT Inputs FROM billing.Quotes WHERE Id=@Id", quote.Id));
        Assert.Equal(0, await Scalar<int>("SELECT COUNT(*) FROM billing.CouponRedemptions WHERE UserId=@Id", user.Id));
    }

    [Fact]
    public async Task PaidQuotesUseActualNetPaidAndClockPrecisionAndRejectCurrencyCycleAndDowngrade()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        var target = await Price(store, admin.Id, "BUSINESS", 900);
        var start = clock.Now.AddDays(-10).AddTicks(-1); var end = clock.Now.AddDays(21);
        await Paid(user.Id, "BASIC", start, end, 240);
        var quote = await store.Quote(user.Id, new(Offered(target), null), Ct);
        var expected = BillingStore.Prorate(900, 240, start, end, clock.Now);
        Assert.Equal(expected.Credit, quote.CreditAmount); Assert.Equal(expected.Charge, quote.ChargeAmount); Assert.Equal(expected.Charge - expected.Credit, quote.TotalAmount);
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET NetPaidAmount=NULL WHERE UserId=@Id", user.Id);
        Assert.Equal(0, (await store.Quote(user.Id, new(Offered(target), null), Ct)).CreditAmount);
        var quarterly = await Price(store, admin.Id, "BUSINESS", 2400, 3);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(quarterly, 3), null), Ct))).StatusCode);
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET PaidCurrency='USD' WHERE UserId=@Id", user.Id);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(target), null), Ct))).StatusCode);
        var basic = await Price(store, admin.Id, "BASIC", 100);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(basic), null), Ct))).StatusCode);
    }

    [Fact]
    public async Task TrialQuoteNeverCreditsUnearnedTimeAndDoesNotActivateEvenAtZeroTotal()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        await store.Trial(user.Id, false, Ct); var p = await Price(store, admin.Id, "BUSINESS", 999);
        var coupon = await store.SaveCoupon(admin.Id, null, new("ALL_" + Guid.NewGuid().ToString("N"), "Percentage", 100, null, clock.Now.AddMinutes(-1), null, null, 1), Ct);
        coupon = await store.ActivateCoupon(admin.Id, coupon.Id, new(true, coupon.Version), Ct);
        var quote = await store.Quote(user.Id, new(Offered(p), coupon.Code), Ct);
        Assert.Equal(999, quote.ChargeAmount); Assert.Equal(0, quote.CreditAmount); Assert.Equal(0, quote.TotalAmount); Assert.Null(quote.TaxAmount); Assert.False(quote.PaymentAvailable);
        Assert.Equal("Trialing", (await store.Account(user.Id, Ct)).Status);
    }

    [Fact]
    public async Task DowngradeAndCancellationRequireEligiblePeriodAndDoNotGrantUnpaidTargets()
    {
        var clock = new Clock(); var store = Store(clock); var user = await database.CreateUserAsync(); var basic = await Plan(store, "BASIC"); var business = await Plan(store, "BUSINESS"); var free = await Plan(store, "FREE");
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Downgrade(user.Id, free.Id, Ct))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Cancel(user.Id, Ct))).StatusCode);
        await Paid(user.Id, "PROFESSIONAL", clock.Now.AddDays(-5), clock.Now.AddDays(25));
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Downgrade(user.Id, business.Id, Ct))).StatusCode);
        var scheduled = await store.Downgrade(user.Id, basic.Id, Ct);
        Assert.Equal("Basic", scheduled.ScheduledPlanName); Assert.Equal("PROFESSIONAL", scheduled.PlanCode); Assert.False(scheduled.CancelAtPeriodEnd);
        var cancelled = await store.Cancel(user.Id, Ct); Assert.True(cancelled.CancelAtPeriodEnd); Assert.Null(cancelled.ScheduledPlanName); Assert.Equal("PROFESSIONAL", cancelled.PlanCode);
        clock.Now = cancelled.CurrentPeriodEnd!.Value; Assert.Equal("Free", (await store.Account(user.Id, Ct)).Status);
        await Paid(user.Id, "PROFESSIONAL", clock.Now.AddDays(-5), clock.Now.AddDays(25));
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET ProviderSubscriptionId='external-reference' WHERE UserId=@Id", user.Id);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Cancel(user.Id, Ct))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Downgrade(user.Id, free.Id, Ct))).StatusCode);
    }

    [Fact]
    public async Task CouponValidationCapsWindowsStaleRevisionAndRedeemedCommitmentsAreSafe()
    {
        var clock = new Clock(); var store = Store(clock); var admin = await database.CreateUserAsync(roleName: "Admin"); var user = await database.CreateUserAsync();
        var plan = await Price(store, admin.Id, "ENTERPRISE", 1500); var code = "CAP_" + Guid.NewGuid().ToString("N");
        var request = new CouponRequest(code, "FixedAmount", 100, "INR", clock.Now, clock.Now.AddHours(1), 1, 1);
        var coupon = await store.SaveCoupon(admin.Id, null, request, Ct);
        Assert.False(coupon.IsActive);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(plan), code), Ct))).StatusCode);
        coupon = await store.ActivateCoupon(admin.Id, coupon.Id, new(true, coupon.Version), Ct);
        Assert.Equal(100, (await store.Quote(user.Id, new(Offered(plan), code.ToLowerInvariant()), Ct)).DiscountAmount);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.ActivateCoupon(admin.Id, coupon.Id, new(false, 1), Ct))).StatusCode);
        clock.Now = coupon.EndsAt!.Value;
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(plan), code), Ct))).StatusCode);
        clock.Now = coupon.StartsAt.AddTicks(-1);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(plan), code), Ct))).StatusCode);
        clock.Now = coupon.StartsAt;
        await database.ExecuteAsync($"INSERT billing.CouponRedemptions(Id,CouponId,UserId,AppliedAt) VALUES(NEWID(),'{coupon.Id}',@Id,SYSDATETIMEOFFSET())", user.Id);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.Quote(user.Id, new(Offered(plan), code), Ct))).StatusCode);
        Assert.Equal(409, (await Assert.ThrowsAsync<BillingException>(() => store.SaveCoupon(admin.Id, coupon.Id, request with { Value = 101, Version = coupon.Version }, Ct))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<BillingException>(() => store.SaveCoupon(admin.Id, null, request with { Code = "INVALID", DiscountType = "Percentage", Value = 101, Currency = null }, Ct))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<BillingException>(() => store.SaveCoupon(admin.Id, null, request with { Code = "INVALID", EndsAt = request.StartsAt }, Ct))).StatusCode);
        Assert.Equal(400, (await Assert.ThrowsAsync<BillingException>(() => store.SaveCoupon(admin.Id, null, request with { Code = "INVALID", MaxPerUser = 2 }, Ct))).StatusCode);
    }

    [Theory]
    [InlineData(2, "INR", 100)]
    [InlineData(1, "USD", 100)]
    [InlineData(1, "INR", 0)]
    [InlineData(1, "INR", -1)]
    [InlineData(1, "INR", 1.001)]
    public async Task InvalidPricesAreRejected(int months, string currency, decimal amount)
    {
        var store = Store(new Clock()); var admin = await database.CreateUserAsync(roleName: "Admin"); var plan = await Plan(store, "BASIC");
        Assert.Equal(400, (await Assert.ThrowsAsync<BillingException>(() => store.AddPrice(admin.Id, plan.Id, new(months, currency, amount, plan.Version), Ct))).StatusCode);
    }

    [Theory]
    [InlineData(1, 31)]
    [InlineData(3, 89)]
    [InlineData(12, 365)]
    public void CalendarPeriodsAndProrationUseActualBoundaries(int months, int expectedDays)
    {
        var start = new DateTimeOffset(2027, 1, 31, 0, 0, 0, TimeSpan.Zero); var end = start.AddMonths(months);
        // One month from Jan 31 is Feb 28, not a hardcoded thirty days.
        if (months == 1) Assert.Equal(28, (end - start).TotalDays);
        else Assert.Equal(expectedDays, (end - start).TotalDays);
        var midpoint = start.AddTicks((end - start).Ticks / 2);
        Assert.Equal((150m, 450m), BillingStore.Prorate(900, 300, start, end, midpoint));
        Assert.Equal((0m, 450m), BillingStore.Prorate(900, null, start, end, midpoint));
        Assert.Throws<BillingException>(() => BillingStore.Prorate(900, 300, start, end, end));
    }

    [Fact]
    public void CouponPercentageFixedCurrencyAndPerUserBoundaries()
    {
        var now = DateTimeOffset.UtcNow;
        var coupon = new BillingCoupon(Guid.NewGuid(), "TEST", "Percentage", 25, null, now, now.AddDays(1), 10, 1, true, 1);
        Assert.Equal(25, BillingStore.CouponDiscount(coupon, "INR", 100, now, 0, 0));
        Assert.Throws<BillingException>(() => BillingStore.CouponDiscount(coupon, "INR", 100, now, 0, 1));
        Assert.Throws<BillingException>(() => BillingStore.CouponDiscount(coupon, "INR", 100, now, 10, 0));
        var fixedCoupon = coupon with { DiscountType = "FixedAmount", Value = 500, Currency = "INR" };
        Assert.Equal(100, BillingStore.CouponDiscount(fixedCoupon, "INR", 100, now, 0, 0));
        Assert.Throws<BillingException>(() => BillingStore.CouponDiscount(fixedCoupon, "USD", 100, now, 0, 0));
        Assert.Equal(1.01m, BillingStore.RoundMoney(1.005m));
    }
}
