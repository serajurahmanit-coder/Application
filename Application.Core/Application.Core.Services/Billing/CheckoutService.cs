using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application.Core.Models.Billing;
using Application.Core.Repositories.Billing;

namespace Application.Core.Services.Billing;

public sealed record CreateCheckoutOrderRequest(Guid QuoteId);
public sealed record VerifyCheckoutRequest(string OrderId, string PaymentId, string Signature);
public sealed record CheckoutOrder(string OrderId, string KeyId, long Amount, string Currency);

public sealed class RazorpaySettings(string? keyId, string? keySecret, string? webhookSecret)
{
    public string? KeyId { get; } = keyId;
    public string? KeySecret { get; } = keySecret;
    public string? WebhookSecret { get; } = webhookSecret;
    public bool Enabled => KeyId is not null && Regex.IsMatch(KeyId, "^rzp_test_[A-Za-z0-9]+$")
        && !string.IsNullOrWhiteSpace(KeySecret) && KeySecret == KeySecret.Trim()
        && !string.IsNullOrWhiteSpace(WebhookSecret) && WebhookSecret == WebhookSecret.Trim();
    public void RequireEnabled()
    {
        if (!Enabled) throw new BillingException(503, "Razorpay test checkout is not configured. No payment was initiated.");
    }
}

public interface IRazorpayGateway
{
    Task<string> CreateOrderAsync(long amount, string currency, string receipt, CancellationToken ct);
    Task<CapturedPayment> FetchPaymentAsync(string paymentId, CancellationToken ct);
}

public interface ICheckoutService
{
    Task<CheckoutOrder> CreateOrderAsync(Guid owner, CreateCheckoutOrderRequest request, CancellationToken ct);
    Task<BillingAccount> VerifyAsync(Guid owner, VerifyCheckoutRequest request, CancellationToken ct);
    Task ProcessWebhookAsync(byte[] body, string signature, string eventId, CancellationToken ct);
}

public sealed class CheckoutService(ICheckoutRepository repository, IBillingRepository billing, IRazorpayGateway gateway, RazorpaySettings settings) : ICheckoutService
{
    private static readonly Regex OrderPattern = new("^order_[A-Za-z0-9]{1,90}$", RegexOptions.CultureInvariant);
    private static readonly Regex PaymentPattern = new("^pay_[A-Za-z0-9]{1,90}$", RegexOptions.CultureInvariant);
    public static bool ValidSignature(byte[] payload, string? signature, string secret)
    {
        if (signature is null || signature.Length != 64) return false;
        byte[] actual;
        try { actual = Convert.FromHexString(signature); }
        catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
    private static void ValidateIds(string? order, string? payment)
    {
        if (order is null || payment is null || !OrderPattern.IsMatch(order) || !PaymentPattern.IsMatch(payment))
            throw new BillingException(400, "Invalid payment or order identifier.");
    }
    public async Task<CheckoutOrder> CreateOrderAsync(Guid owner, CreateCheckoutOrderRequest request, CancellationToken ct)
    {
        settings.RequireEnabled();
        if (request.QuoteId == Guid.Empty) throw new BillingException(400, "A quote is required.");
        var order = await repository.ReserveAsync(owner, request.QuoteId, ct);
        if (order.OrderId.StartsWith("pending_", StringComparison.Ordinal))
        {
            var providerOrder = await gateway.CreateOrderAsync(checked((long)(order.Amount * 100)), order.Currency, order.QuoteId.ToString("N"), ct);
            if (!OrderPattern.IsMatch(providerOrder)) throw new BillingException(502, "Gateway returned an invalid order identifier; reconciliation required.");
            order = await repository.AttachOrderAsync(order.Id, providerOrder, ct);
        }
        return new(order.OrderId, settings.KeyId!, checked((long)(order.Amount * 100)), order.Currency);
    }
    public async Task<BillingAccount> VerifyAsync(Guid owner, VerifyCheckoutRequest request, CancellationToken ct)
    {
        settings.RequireEnabled(); ValidateIds(request.OrderId, request.PaymentId);
        var order = await repository.FindOrderAsync(request.OrderId, owner, ct);
        if (!ValidSignature(Encoding.UTF8.GetBytes(order.OrderId + "|" + request.PaymentId), request.Signature, settings.KeySecret!))
            throw new BillingException(400, "Invalid checkout signature.");
        var payment = await gateway.FetchPaymentAsync(request.PaymentId, ct);
        if (payment.Id != request.PaymentId) throw new BillingException(409, "Gateway payment identity does not match.");
        if (!await repository.FulfillAsync(order, payment, null, null, ct))
            throw new BillingException(409, "Payment was captured but requires manual reconciliation; no entitlement was granted.");
        return (await billing.GetAccountAsync(owner, ct)) with { PaymentsEnabled = true, PaymentMessage = BillingMessages.TestPayment };
    }
    public async Task ProcessWebhookAsync(byte[] body, string signature, string eventId, CancellationToken ct)
    {
        settings.RequireEnabled();
        if (!ValidSignature(body, signature, settings.WebhookSecret!)) throw new BillingException(400, "Invalid webhook signature.");
        if (string.IsNullOrWhiteSpace(eventId) || eventId.Length > 200) throw new BillingException(400, "A valid webhook event ID is required.");
        var hash = SHA256.HashData(body);
        try
        {
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("event", out var name) || name.ValueKind != JsonValueKind.String)
                throw new BillingException(400, "Invalid webhook event.");
            if (name.GetString() != "payment.captured") { await repository.RecordEventAsync(eventId, hash, ct); return; }
            var entity = json.RootElement.GetProperty("payload").GetProperty("payment").GetProperty("entity");
            var paymentId = entity.GetProperty("id").GetString(); var orderId = entity.GetProperty("order_id").GetString();
            ValidateIds(orderId, paymentId);
            var order = await repository.FindOrderAsync(orderId!, null, ct);
            var payment = await gateway.FetchPaymentAsync(paymentId!, ct);
            if (payment.Id != paymentId) throw new BillingException(409, "Gateway payment identity does not match.");
            await repository.FulfillAsync(order, payment, eventId, hash, ct);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new BillingException(400, "Malformed webhook payload.");
        }
    }
}
