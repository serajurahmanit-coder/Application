using Application.Core.Models.Billing;
using Application.Core.Models.Business;
using Application.Core.Services.Billing;
using Application.Core.Services.Business;
using Application.CoreAPI.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Application.CoreAPI.Controllers;

[ApiController, Authorize(Policy = CoreAuthorization.CustomersPolicy), Route("api/customers"), ServiceFilter(typeof(BillingProblemFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(16384)]
public sealed class CustomersController(IBusinessService service) : ControllerBase
{
    [HttpGet] public Task<Customer[]> List(CancellationToken ct) => service.Customers(ct);
    [HttpGet("{id:guid}")] public Task<Customer> Get(Guid id, CancellationToken ct) => service.Customer(id, ct);
    [HttpPost] public Task<Customer> Create(CustomerRequest request, CancellationToken ct) => service.SaveCustomer(null, request, ct);
    [HttpPut("{id:guid}")] public Task<Customer> Update(Guid id, CustomerRequest request, CancellationToken ct) => service.SaveCustomer(id, request, ct);
    [HttpDelete("{id:guid}")] public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await service.DeleteCustomer(id, ct); return NoContent(); }
}

[ApiController, Authorize(Policy = CoreAuthorization.TicketsPolicy), Route("api/tickets"), ServiceFilter(typeof(BillingProblemFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(16384)]
public sealed class TicketsController(IBusinessService service, IAuthorizationService authorization) : ControllerBase
{
    private Guid Owner => Guid.Parse(User.FindFirst("sub")!.Value);
    [HttpGet] public async Task<Ticket[]> List(CancellationToken ct)
    {
        var all = await authorization.AuthorizeAsync(User, HttpContext, CoreAuthorization.ResolveTicketsPolicy);
        return await service.Tickets(all.Succeeded ? null : Owner, ct);
    }
    [HttpPost, Authorize(Policy = CoreAuthorization.UserPolicy)]
    public async Task<Ticket> Create(CreateTicketRequest request, CancellationToken ct)
    {
        var superAdmin = await authorization.AuthorizeAsync(User, HttpContext, CoreAuthorization.AdminPolicy);
        return await service.CreateTicket(Owner, superAdmin.Succeeded ? request : request with { CustomerId = null }, ct);
    }
    [HttpPut("{id:guid}"), Authorize(Policy = CoreAuthorization.ResolveTicketsPolicy)]
    public Task<Ticket> Resolve(Guid id, UpdateTicketRequest request, CancellationToken ct) => service.ResolveTicket(id, request, ct);
}

[ApiController, Authorize(Policy = CoreAuthorization.ReportsPolicy), Route("api"), ServiceFilter(typeof(BillingProblemFilter))]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReportsController(IBusinessService service, IBillingService billing) : ControllerBase
{
    [HttpGet("payments")] public Task<Payment[]> Payments(CancellationToken ct) => service.Payments(ct);
    [HttpGet("reports/subscriptions")] public Task<BillingSubscriptionSummary[]> Subscriptions([FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) => billing.GetSubscriptionsAsync(page, pageSize, ct);
}
