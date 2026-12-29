using Application.Core.Services.Billing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Application.CoreAPI.Controllers;

[ApiController, AllowAnonymous, Route("api/billing/checkout/webhook"), ServiceFilter(typeof(BillingProblemFilter))]
[RequestSizeLimit(65536), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RazorpayWebhookController(ICheckoutService checkout) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192]; int count;
        while ((count = await Request.Body.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + count > 65536) return StatusCode(413);
            buffer.Write(chunk, 0, count);
        }
        await checkout.ProcessWebhookAsync(buffer.ToArray(), Request.Headers["X-Razorpay-Signature"].ToString(), Request.Headers["X-Razorpay-Event-Id"].ToString(), ct);
        return Ok();
    }
}
