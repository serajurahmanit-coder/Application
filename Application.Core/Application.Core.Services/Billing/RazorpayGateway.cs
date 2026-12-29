using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Application.Core.Models.Billing;

namespace Application.Core.Services.Billing;

public sealed class RazorpayGateway(HttpClient client, RazorpaySettings settings) : IRazorpayGateway
{
    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        settings.RequireEnabled();
        using var request = new HttpRequestMessage(method, new Uri("https://api.razorpay.com/v1/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.KeyId + ":" + settings.KeySecret)));
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new BillingException(502, "Razorpay test gateway rejected the request. Contact support if an order may have been created.");
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new BillingException(503, "Razorpay test gateway is unavailable. An uncertain order requires reconciliation before retrying.");
        }
    }
    public async Task<string> CreateOrderAsync(long amount, string currency, string receipt, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "orders", new { amount, currency, receipt, partial_payment = false }, ct);
        try
        {
            var root = response.RootElement;
            if (root.GetProperty("amount").GetInt64() != amount || root.GetProperty("currency").GetString() != currency || root.GetProperty("receipt").GetString() != receipt)
                throw new BillingException(502, "Gateway order details do not match the quote; reconciliation required.");
            return root.GetProperty("id").GetString() ?? throw new BillingException(502, "Gateway returned no order ID.");
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new BillingException(502, "Gateway returned an invalid order response; reconciliation required.");
        }
    }
    public async Task<CapturedPayment> FetchPaymentAsync(string paymentId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "payments/" + paymentId, null, ct);
        try
        {
            var p = response.RootElement;
            return new(p.GetProperty("id").GetString()!, p.GetProperty("order_id").GetString()!, p.GetProperty("amount").GetInt64(), p.GetProperty("currency").GetString()!, p.GetProperty("status").GetString()!, p.GetProperty("captured").GetBoolean(), p.GetProperty("amount_refunded").GetInt64());
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new BillingException(502, "Gateway returned an invalid payment response.");
        }
    }
}
