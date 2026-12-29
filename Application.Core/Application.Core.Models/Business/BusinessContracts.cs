using System.ComponentModel.DataAnnotations;

namespace Application.Core.Models.Business;

public sealed record Customer(Guid Id, string Name, string Contact, Guid UserId);
public sealed record CustomerRequest([Required, StringLength(150)] string Name, [Required, StringLength(200)] string Contact, [Required] Guid UserId);
public sealed record Ticket(Guid Id, Guid CustomerId, string Subject, string Description, string Status, string? Resolution, DateTimeOffset CreatedAt);
public sealed record CreateTicketRequest([Required, StringLength(200)] string Subject, [Required, StringLength(4000)] string Description, Guid? CustomerId = null);
public sealed record UpdateTicketRequest([Required, StringLength(20)] string Status, [StringLength(4000)] string? Resolution);
public sealed record Payment(Guid Id, Guid UserId, string OrderId, string? PaymentId, decimal Amount, string Currency, string Status, DateTimeOffset CreatedAt);
