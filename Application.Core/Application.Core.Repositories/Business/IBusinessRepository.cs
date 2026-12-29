using Application.Core.Models.Business;

namespace Application.Core.Repositories.Business;

public interface IBusinessRepository
{
    Task<Customer[]> Customers(CancellationToken ct);
    Task<Customer?> Customer(Guid id, CancellationToken ct);
    Task<Customer> SaveCustomer(Guid? id, CustomerRequest request, CancellationToken ct);
    Task DeleteCustomer(Guid id, CancellationToken ct);
    Task<Ticket[]> Tickets(Guid? owner, CancellationToken ct);
    Task<Ticket> CreateTicket(Guid owner, CreateTicketRequest request, CancellationToken ct);
    Task<Ticket> ResolveTicket(Guid id, UpdateTicketRequest request, CancellationToken ct);
    Task<Payment[]> Payments(CancellationToken ct);
}
