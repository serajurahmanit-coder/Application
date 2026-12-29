namespace Application.Core.Models.Billing;

public sealed record CheckoutReservation(Guid Id, Guid UserId, Guid QuoteId, string OrderId, decimal Amount, string Currency, string Status, string? PaymentId);
public sealed record CapturedPayment(string Id, string OrderId, long Amount, string Currency, string Status, bool Captured, long AmountRefunded);
