using Application.Core.Models.Billing;
using Application.Core.Models.Business;
using Application.Core.Repositories.Business;

namespace Application.Core.Services.Business;

public interface IBusinessService
{
    Task<Customer[]> Customers(CancellationToken ct);
    Task<Customer> Customer(Guid id, CancellationToken ct);
    Task<Customer> SaveCustomer(Guid? id, CustomerRequest request, CancellationToken ct);
    Task DeleteCustomer(Guid id, CancellationToken ct);
    Task<Ticket[]> Tickets(Guid? owner, CancellationToken ct);
    Task<Ticket> CreateTicket(Guid owner, CreateTicketRequest request, CancellationToken ct);
    Task<Ticket> ResolveTicket(Guid id, UpdateTicketRequest request, CancellationToken ct);
    Task<Payment[]> Payments(CancellationToken ct);
}

public sealed class BusinessService(IBusinessRepository repository) : IBusinessService
{
    public Task<Customer[]> Customers(CancellationToken ct) => repository.Customers(ct);
    public async Task<Customer> Customer(Guid id, CancellationToken ct) => await repository.Customer(id, ct) ?? throw new BillingException(404, "Customer not found.");
    public Task<Customer> SaveCustomer(Guid? id, CustomerRequest request, CancellationToken ct)
    {
        if (request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 150 || string.IsNullOrWhiteSpace(request.Contact) || request.Contact.Length > 200)
            throw new BillingException(400, "A name, contact and existing Identity user are required.");
        return repository.SaveCustomer(id, request, ct);
    }
    public Task DeleteCustomer(Guid id, CancellationToken ct) => repository.DeleteCustomer(id, ct);
    public Task<Ticket[]> Tickets(Guid? owner, CancellationToken ct) => repository.Tickets(owner, ct);
    public Task<Ticket> CreateTicket(Guid owner, CreateTicketRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Subject) || request.Subject.Length > 200 || string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 4000)
            throw new BillingException(400, "A subject and description are required.");
        return repository.CreateTicket(owner, request, ct);
    }
    public Task<Ticket> ResolveTicket(Guid id, UpdateTicketRequest request, CancellationToken ct)
    {
        if (request.Status is not ("Open" or "InProgress" or "Resolved") || request.Resolution?.Length > 4000
            || (request.Status == "Resolved" && string.IsNullOrWhiteSpace(request.Resolution)))
            throw new BillingException(400, "Choose Open, InProgress or Resolved; resolved tickets require a resolution.");
        return repository.ResolveTicket(id, request with { Resolution = request.Status == "Resolved" ? request.Resolution!.Trim() : null }, ct);
    }
    public Task<Payment[]> Payments(CancellationToken ct) => repository.Payments(ct);
}
