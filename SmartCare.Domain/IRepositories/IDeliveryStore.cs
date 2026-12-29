using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;

namespace SmartCare.Domain.IRepositories
{
    /// <summary>
    /// Persistence needed by the delivery flow. Returned entities are tracked; assignments and orders come
    /// with items, inventory, store, reservation, payment and address loaded.
    /// </summary>
    public interface IDeliveryStore
    {
        Task<Delivery?> GetDriverAsync(string driverId, CancellationToken ct);
        Task<List<Delivery>> GetDriversAsync(DriverShiftStatus? status, CancellationToken ct);
        Task<DeliveryAssignment?> GetAssignmentAsync(Guid assignmentId, CancellationToken ct);
        Task<List<DeliveryAssignment>> GetActiveAssignmentsAsync(string? driverId, CancellationToken ct);
        Task<List<DeliveryAssignment>> GetAssignmentsForOrderAsync(Guid orderId, CancellationToken ct);
        Task<List<DeliveryAssignment>> GetDeliveredAsync(string driverId, DateTime fromUtc, DateTime toUtc, CancellationToken ct);
        Task<OnlineOrder?> GetOrderAsync(Guid orderId, CancellationToken ct);
        Task<List<OnlineOrder>> GetOrdersAwaitingDriverAsync(int max, CancellationToken ct);
        Task<DriverShift?> GetOpenShiftAsync(string driverId, CancellationToken ct);
        void Add(object entity);
        /// <exception cref="Exceptions.ConcurrencyConflictException">Someone else changed the same data.</exception>
        Task SaveChangesAsync(CancellationToken ct);
    }
}
