using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Core.Models.Billing;
using Application.Core.Services.Billing;
using Microsoft.Data.SqlClient;

namespace Application.Identity.Tests;

public sealed partial class BillingTests
{
    private sealed class GatewayHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }
    private sealed class FakeGateway : IRazorpayGateway
    {
        public Dictionary<string, CapturedPayment> Payments { get; } = new();
        public int OrdersCreated { get; private set; }
        public long LastAmount { get; private set; }
        public Task<string> CreateOrderAsync(long amount, string currency, string receipt, CancellationToken ct)
        {
            OrdersCreated++; LastAmount = amount; return Task.FromResult("order_" + Guid.NewGuid().ToString("N"));
        }
        public Task<CapturedPayment> FetchPaymentAsync(string paymentId, CancellationToken ct) => Task.FromResult(Payments[paymentId]);
    }
    private async Task ApplyRazorpayMigration()
    {
        await ApplyBusinessMigration();
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Database", "013_Razorpay.sql"));
        await using var connection = new SqlConnection(database.ConnectionString); await connection.OpenAsync();
        using var cmd = new SqlCommand(sql, connection); await cmd.ExecuteNonQueryAsync(); await cmd.ExecuteNonQueryAsync();
    }
    private static string Sign(string text, string secret) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static HttpRequestMessage Webhook(string body, string eventId, string signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/billing/checkout/webhook") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Razorpay-Signature", signature); request.Headers.Add("X-Razorpay-Event-Id", eventId); return request;
    }

    [Fact]
    public async Task RazorpayCheckoutRequiresSignatureCaptureOwnerAndFulfillsOnlyOnce()
    {
        await ApplyRazorpayMigration();
        var clock = new Clock(); var fake = new FakeGateway(); using var factory = new Factory(database.ConnectionString, clock, fake);
        using var owner = factory.Client(); using var other = factory.Client();
        var user = await database.CreateUserAsync(); var stranger = await database.CreateUserAsync(); var actor = await database.CreateUserAsync(roleName: "Super Admin");
        await Login(owner, user); await Login(other, stranger);
        var plan = await Price(Store(clock), actor.Id, "BUSINESS", 600);
        Assert.True((await owner.GetFromJsonAsync<BillingCatalog>("/api/billing/catalog"))!.PaymentsEnabled);
        var quoted = await owner.PostAsJsonAsync("/api/billing/quotes", new { planPriceId = Offered(plan) });
        var quote = (await quoted.Content.ReadFromJsonAsync<BillingQuote>())!; Assert.True(quote.PaymentAvailable);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = quote.Id, amount = 1 })).StatusCode);
        var create = await owner.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = quote.Id, amount = 1 });
        Assert.Equal(HttpStatusCode.OK, create.StatusCode); var order = (await create.Content.ReadFromJsonAsync<CheckoutOrder>())!;
        Assert.Equal(60000, order.Amount); Assert.Equal(order.Amount, fake.LastAmount); Assert.StartsWith("rzp_test_", order.KeyId);
        var repeat = (await (await owner.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = quote.Id })).Content.ReadFromJsonAsync<CheckoutOrder>())!;
        Assert.Equal(order.OrderId, repeat.OrderId); Assert.Equal(1, fake.OrdersCreated);
        var paymentId = "pay_" + Guid.NewGuid().ToString("N");
        fake.Payments[paymentId] = new(paymentId, order.OrderId, order.Amount, "INR", "authorized", false, 0);
        var signature = Sign(order.OrderId + "|" + paymentId, "gateway-test-secret");
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature = new string('0', 64) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature })).StatusCode);
        Assert.Equal("Free", (await owner.GetFromJsonAsync<BillingAccount>("/api/billing/me"))!.Status);
        fake.Payments[paymentId] = fake.Payments[paymentId] with { Status = "captured", Captured = true, Amount = order.Amount - 1 };
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature })).StatusCode);
        fake.Payments[paymentId] = fake.Payments[paymentId] with { Amount = order.Amount };
        var hookBody = "{\"event\":\"payment.captured\",\"payload\":{\"payment\":{\"entity\":{\"id\":\"" + paymentId + "\",\"order_id\":\"" + order.OrderId + "\"}}}}";
        var concurrent = await Task.WhenAll(owner.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature }),
            owner.SendAsync(Webhook(hookBody, "evt_" + Guid.NewGuid().ToString("N"), Sign(hookBody, "webhook-test-secret"))));
        Assert.All(concurrent, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var account = (await concurrent[0].Content.ReadFromJsonAsync<BillingAccount>())!;
        Assert.Equal("Active", account.Status); Assert.Equal("BUSINESS", account.PlanCode); Assert.Equal(5, account.MaxActiveSessions);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature })).StatusCode);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Payments WHERE UserId=@Id AND Status='Captured'", user.Id));
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Events WHERE UserId=@Id AND Action='PaymentCaptured'", user.Id));
    }

    [Fact]
    public async Task RazorpayWebhookVerifiesRawPayloadDeduplicatesAndHandlesChangedSubscription()
    {
        await ApplyRazorpayMigration();
        var clock = new Clock(); var fake = new FakeGateway(); using var factory = new Factory(database.ConnectionString, clock, fake); using var client = factory.Client();
        var user = await database.CreateUserAsync(); var actor = await database.CreateUserAsync(roleName: "Super Admin"); await Login(client, user);
        var plan = await Price(Store(clock), actor.Id, "BASIC", 300);
        var quote = (await (await client.PostAsJsonAsync("/api/billing/quotes", new { planPriceId = Offered(plan) })).Content.ReadFromJsonAsync<BillingQuote>())!;
        var order = (await (await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = quote.Id })).Content.ReadFromJsonAsync<CheckoutOrder>())!;
        var paymentId = "pay_" + Guid.NewGuid().ToString("N"); fake.Payments[paymentId] = new(paymentId, order.OrderId, order.Amount, "INR", "captured", true, 0);
        var body = "{\"event\":\"payment.captured\",\"payload\":{\"payment\":{\"entity\":{\"id\":\"" + paymentId + "\",\"order_id\":\"" + order.OrderId + "\"}}}}";
        var signature = Sign(body, "webhook-test-secret"); var eventId = "evt_" + Guid.NewGuid().ToString("N");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Webhook(body + " ", eventId, signature))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Webhook(body, eventId, signature))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Webhook(body, eventId, signature))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Webhook(body + " ", eventId, Sign(body + " ", "webhook-test-secret")))).StatusCode);
        Assert.Equal("BASIC", (await client.GetFromJsonAsync<BillingAccount>("/api/billing/me"))!.PlanCode);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Events WHERE UserId=@Id AND Action='PaymentCaptured'", user.Id));
    }

    [Fact]
    public async Task RazorpayProviderClientUsesFixedEndpointBasicAuthAndValidatesResponses()
    {
        using var http = new HttpClient(new GatewayHandler(async request =>
        {
            Assert.Equal("api.razorpay.com", request.RequestUri!.Host);
            Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
            Assert.Equal("rzp_test_abc:secret", Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization.Parameter!)));
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/v1/orders", request.RequestUri.AbsolutePath);
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(12345, json.RootElement.GetProperty("amount").GetInt64());
                Assert.False(json.RootElement.GetProperty("partial_payment").GetBoolean());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"order_abc\",\"amount\":12345,\"currency\":\"INR\",\"receipt\":\"receipt\"}") };
            }
            Assert.Equal("/v1/payments/pay_abc", request.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"pay_abc\",\"order_id\":\"order_abc\",\"amount\":12345,\"currency\":\"INR\",\"status\":\"captured\",\"captured\":true,\"amount_refunded\":0}") };
        }));
        var gateway = new RazorpayGateway(http, new RazorpaySettings("rzp_test_abc", "secret", "webhook"));
        Assert.Equal("order_abc", await gateway.CreateOrderAsync(12345, "INR", "receipt", Ct));
        var payment = await gateway.FetchPaymentAsync("pay_abc", Ct);
        Assert.Equal(12345, payment.Amount); Assert.True(payment.Captured);
    }

    [Fact]
    public async Task RazorpayStaleCapturedCheckoutIsRecordedForReconciliationWithoutAccess()
    {
        await ApplyRazorpayMigration();
        var clock = new Clock(); var fake = new FakeGateway(); using var factory = new Factory(database.ConnectionString, clock, fake); using var client = factory.Client();
        var user = await database.CreateUserAsync(); var actor = await database.CreateUserAsync(roleName: "Super Admin"); await Login(client, user);
        var plan = await Price(Store(clock), actor.Id, "BASIC", 450);
        var quote = (await (await client.PostAsJsonAsync("/api/billing/quotes", new { planPriceId = Offered(plan) })).Content.ReadFromJsonAsync<BillingQuote>())!;
        var order = (await (await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = quote.Id })).Content.ReadFromJsonAsync<CheckoutOrder>())!;
        await database.ExecuteAsync("UPDATE billing.Subscriptions SET Revision=Revision+1 WHERE UserId=@Id", user.Id);
        var paymentId = "pay_" + Guid.NewGuid().ToString("N"); fake.Payments[paymentId] = new(paymentId, order.OrderId, order.Amount, "INR", "captured", true, 0);
        var signature = Sign(order.OrderId + "|" + paymentId, "gateway-test-secret");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = order.OrderId, paymentId, signature })).StatusCode);
        Assert.Equal("Free", (await client.GetFromJsonAsync<BillingAccount>("/api/billing/me"))!.Status);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Payments WHERE UserId=@Id AND Status='Reconcile'", user.Id));
        Assert.Equal(0, await Scalar<int>("SELECT COUNT(*) FROM billing.Events WHERE UserId=@Id AND Action='PaymentCaptured'", user.Id));
    }

    [Fact]
    public async Task RazorpayExpiredOrderCanBeReplacedAndLateCaptureRequiresReconciliation()
    {
        await ApplyRazorpayMigration();
        var clock = new Clock(); var fake = new FakeGateway(); using var factory = new Factory(database.ConnectionString, clock, fake); using var client = factory.Client();
        var user = await database.CreateUserAsync(); var actor = await database.CreateUserAsync(roleName: "Super Admin"); await Login(client, user);
        var plan = await Price(Store(clock), actor.Id, "BASIC", 450);
        async Task<BillingQuote> Quote() => (await (await client.PostAsJsonAsync("/api/billing/quotes", new { planPriceId = Offered(plan) })).Content.ReadFromJsonAsync<BillingQuote>())!;
        var oldQuote = await Quote();
        var oldOrder = (await (await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = oldQuote.Id })).Content.ReadFromJsonAsync<CheckoutOrder>())!;
        clock.Now = oldQuote.ExpiresAt.AddSeconds(1);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = oldQuote.Id })).StatusCode);
        var next = await Quote(); var response = await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = next.Id });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal(2, fake.OrdersCreated);
        var paymentId = "pay_" + Guid.NewGuid().ToString("N"); fake.Payments[paymentId] = new(paymentId, oldOrder.OrderId, oldOrder.Amount, "INR", "captured", true, 0);
        var body = "{\"event\":\"payment.captured\",\"payload\":{\"payment\":{\"entity\":{\"id\":\"" + paymentId + "\",\"order_id\":\"" + oldOrder.OrderId + "\"}}}}";
        var evt = "evt_" + Guid.NewGuid().ToString("N"); var signature = Sign(body, "webhook-test-secret");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Webhook(body, evt, signature))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Webhook(body, evt, signature))).StatusCode);
        Assert.Equal("Free", (await client.GetFromJsonAsync<BillingAccount>("/api/billing/me"))!.Status);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.Payments WHERE UserId=@Id AND Status='Reconcile'", user.Id));
    }

    [Fact]
    public async Task RazorpayConcurrentLimitedCouponCapturesRedeemAtMostOnce()
    {
        await ApplyRazorpayMigration();
        var clock = new Clock(); var fake = new FakeGateway(); using var factory = new Factory(database.ConnectionString, clock, fake);
        using var first = factory.Client(); using var second = factory.Client();
        var one = await database.CreateUserAsync(); var two = await database.CreateUserAsync(); var actor = await database.CreateUserAsync(roleName: "Super Admin");
        await Login(first, one); await Login(second, two); var store = Store(clock);
        var plan = await Price(store, actor.Id, "BUSINESS", 500);
        var coupon = await store.SaveCoupon(actor.Id, null, new("ONE_" + Guid.NewGuid().ToString("N"), "FixedAmount", 100, "INR", clock.Now.AddHours(-1), clock.Now.AddHours(1), 1, 1), Ct);
        coupon = await store.ActivateCoupon(actor.Id, coupon.Id, new(true, coupon.Version), Ct);
        async Task<(CheckoutOrder Order, string Payment)> Prepare(HttpClient client)
        {
            var quoteResponse = await client.PostAsJsonAsync("/api/billing/quotes", new { planPriceId = Offered(plan), couponCode = coupon.Code });
            var quote = (await quoteResponse.Content.ReadFromJsonAsync<BillingQuote>())!; Assert.Equal(400, quote.TotalAmount);
            var order = (await (await client.PostAsJsonAsync("/api/billing/checkout/orders", new { quoteId = quote.Id })).Content.ReadFromJsonAsync<CheckoutOrder>())!;
            var payment = "pay_" + Guid.NewGuid().ToString("N"); fake.Payments[payment] = new(payment, order.OrderId, order.Amount, "INR", "captured", true, 0);
            return (order, payment);
        }
        var a = await Prepare(first); var b = await Prepare(second);
        Task<HttpResponseMessage> Settle(HttpClient c, (CheckoutOrder Order, string Payment) x) => c.PostAsJsonAsync("/api/billing/checkout/verify", new { orderId = x.Order.OrderId, paymentId = x.Payment, signature = Sign(x.Order.OrderId + "|" + x.Payment, "gateway-test-secret") });
        var results = await Task.WhenAll(Settle(first, a), Settle(second, b));
        Assert.Single(results, x => x.StatusCode == HttpStatusCode.OK); Assert.Single(results, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, await Scalar<int>("SELECT COUNT(*) FROM billing.CouponRedemptions WHERE CouponId=@Id", coupon.Id));
        var active = new[] { (await first.GetFromJsonAsync<BillingAccount>("/api/billing/me"))!, (await second.GetFromJsonAsync<BillingAccount>("/api/billing/me"))! };
        Assert.Single(active, x => x.Status == "Active");
    }

    [Fact]
    public void TestModeConfigurationAndSignatureAreStrict()
    {
        Assert.False(new RazorpaySettings("rzp_live_abc", "secret", "webhook").Enabled);
        Assert.False(new RazorpaySettings("rzp_test_abc", "secret", null).Enabled);
        Assert.True(new RazorpaySettings("rzp_test_abc", "secret", "webhook").Enabled);
        Assert.True(CheckoutService.ValidSignature(Encoding.UTF8.GetBytes("raw"), Sign("raw", "secret"), "secret"));
        Assert.False(CheckoutService.ValidSignature(Encoding.UTF8.GetBytes("raw "), Sign("raw", "secret"), "secret"));
        Assert.False(CheckoutService.ValidSignature(Encoding.UTF8.GetBytes("raw"), new string('x', 64), "secret"));
    }
}
