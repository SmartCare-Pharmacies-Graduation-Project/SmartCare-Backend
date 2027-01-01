using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;

namespace SmartCare.Domain.IRepositories
{
    public record PaymentCustomer(string Id, string FirstName, string LastName, string? Email, string? Phone)
    {
        public string FullName => $"{FirstName} {LastName}".Trim();
    }

    /// <summary>Persistence needed by the payment flow. Everything returned is tracked.</summary>
    public interface IPaymentStore
    {
        /// <summary>Order with its payment, items, inventory and reservations.</summary>
        Task<Order?> GetOrderAsync(Guid orderId, CancellationToken ct);
        Task<PaymentCustomer?> GetCustomerAsync(string clientId, CancellationToken ct);
        Task<List<Payment>> GetByStatusAsync(PaymentStatus status, int max, CancellationToken ct);
        void Add(Payment payment);
        /// <exception cref="Exceptions.ConcurrencyConflictException">Someone changed the same payment or stock row.</exception>
        Task SaveChangesAsync(CancellationToken ct);
    }
}
