using Application.Core.Models.Billing;

namespace Application.Core.Repositories.Billing;

public interface ICheckoutRepository
{
    Task<CheckoutReservation> ReserveAsync(Guid owner, Guid quoteId, CancellationToken ct);
    Task<CheckoutReservation> AttachOrderAsync(Guid id, string orderId, CancellationToken ct);
    Task<CheckoutReservation> FindOrderAsync(string orderId, Guid? owner, CancellationToken ct);
    Task<bool> FulfillAsync(CheckoutReservation order, CapturedPayment payment, string? eventId, byte[]? payloadHash, CancellationToken ct);
    Task RecordEventAsync(string eventId, byte[] payloadHash, CancellationToken ct);
}
