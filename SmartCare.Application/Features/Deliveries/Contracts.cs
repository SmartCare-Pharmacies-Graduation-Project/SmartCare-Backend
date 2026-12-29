using MediatR;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;

namespace SmartCare.Application.Features.Deliveries
{
    // ── Driver ─────────────────────────────────────────────
    public record SetShiftCommand(string DriverId, DriverShiftStatus Status) : IRequest<Response<DriverDto>>;
    public record UpdateLocationCommand(string DriverId, double Latitude, double Longitude) : IRequest<Response<bool>>;
    public record GetDriverProfileQuery(string DriverId) : IRequest<Response<DriverDto>>;
    public record GetMyAssignmentsQuery(string DriverId) : IRequest<Response<List<AssignmentDto>>>;
    public record GetEarningsQuery(string DriverId, DateTime FromUtc, DateTime ToUtc) : IRequest<Response<EarningsDto>>;

    public enum DriverAction { Accept, Reject, ArrivedAtStore, PickedUp, ArrivedAtCustomer, Release }
    public record DriverActionCommand(string DriverId, Guid AssignmentId, DriverAction Action, string? Note = null)
        : IRequest<Response<AssignmentDto>>;
    public record CompleteDeliveryCommand(string DriverId, Guid AssignmentId, string Code, decimal CashCollected)
        : IRequest<Response<AssignmentDto>>;
    public record FailDeliveryCommand(string DriverId, Guid AssignmentId, DeliveryFailureReason Reason, string? Note)
        : IRequest<Response<AssignmentDto>>;

    // ── Operations (admin / pharmacist) ────────────────────
    public record GetFleetQuery(DriverShiftStatus? Status) : IRequest<Response<List<DriverDto>>>;
    public record SuspendDriverCommand(string DriverId, string Reason) : IRequest<Response<DriverDto>>;
    public record ReinstateDriverCommand(string DriverId) : IRequest<Response<DriverDto>>;
    public record UpdateDriverLimitsCommand(string DriverId, int MaxActiveOrders, decimal CashLimit) : IRequest<Response<DriverDto>>;
    public record SettleCashCommand(string DriverId, decimal Amount, string AdminId) : IRequest<Response<DriverDto>>;
    public record AssignDriverCommand(Guid OrderId, string? DriverId) : IRequest<Response<Guid>>;
    public record UnassignOrderCommand(Guid OrderId, string Reason) : IRequest<Response<bool>>;
    public record UnlockDeliveryCodeCommand(Guid AssignmentId) : IRequest<Response<bool>>;
    public record GetUnassignedOrdersQuery() : IRequest<Response<List<PendingOrderDto>>>;
    /// <param name="StoreId">The pharmacist's store; null for dashboard admins.</param>
    public record ConfirmReturnCommand(Guid AssignmentId, Guid? StoreId) : IRequest<Response<ReturnDto>>;

    // ── Customer ───────────────────────────────────────────
    public record TrackOrderQuery(Guid OrderId, string ClientId) : IRequest<Response<TrackingDto>>;

    // ── DTOs ───────────────────────────────────────────────
    public record DriverDto(string Id, string Name, string? Phone, string Shift, bool IsSuspended, string? SuspensionReason,
        double? Latitude, double? Longitude, DateTime? LocationAt, int ActiveOrders, int MaxActiveOrders,
        decimal CashInHand, decimal CashLimit);

    public record AssignmentDto(Guid Id, Guid OrderId, string Status, decimal DistanceKm, decimal Earning,
        decimal CashToCollect, DateTime OfferExpiresAt, string? StoreName, string? StoreAddress,
        double? StoreLatitude, double? StoreLongitude, string? CustomerName, string? CustomerPhone,
        string? Address, string? AddressNotes, double? Latitude, double? Longitude, List<AssignmentItemDto> Items);

    public record AssignmentItemDto(string Name, int Quantity);
    public record EarningsDto(int Deliveries, decimal Earnings, decimal CashCollected, decimal DistanceKm);
    public record PendingOrderDto(Guid OrderId, DateTime CreatedAt, decimal Total, string? StoreName, int PreviousAttempts);
    public record ReturnDto(Guid OrderId, bool RefundRequired);
    public record TrackingDto(Guid OrderId, string OrderStatus, string? DriverName, string? DriverPhone,
        double? DriverLatitude, double? DriverLongitude, DateTime? LocationAt, int? EtaMinutes, string? DeliveryCode);

    public static class DeliveryMapping
    {
        public static DriverDto ToDto(this Delivery d, int activeOrders) => new(
            d.Id, $"{d.User?.FirstName} {d.User?.LastName}".Trim(), d.User?.PhoneNumber, d.ShiftStatus.ToString(),
            d.IsSuspended, d.SuspensionReason, d.LastLatitude, d.LastLongitude, d.LastLocationAt,
            activeOrders, d.MaxActiveOrders, d.CashInHand, d.CashLimit);

        /// <summary>Customer details are only revealed while the driver has accepted and still holds the job.</summary>
        public static AssignmentDto ToDto(this DeliveryAssignment a)
        {
            var order = a.Order;
            var store = order.Items.Select(i => i.Inventory?.Store).FirstOrDefault(s => s is not null);
            var reveal = a.Status is >= AssignmentStatus.Accepted and <= AssignmentStatus.ArrivedAtCustomer;
            var user = reveal ? order.Client?.User : null;
            var address = reveal ? order.Address : null;

            return new AssignmentDto(
                a.Id, a.OrderId, a.Status.ToString(), a.DistanceKm, a.DriverEarning, a.CashToCollect, a.OfferExpiresAt,
                store?.Name, store?.Address, store?.Latitude, store?.Longitude,
                user is null ? null : $"{user.FirstName} {user.LastName}".Trim(), user?.PhoneNumber,
                address?.AddressLine, address?.AdditionalInfo, address?.Latitude, address?.Longitude,
                order.Items.Select(i => new AssignmentItemDto(i.Product?.NameEn ?? "Item", i.Quantity)).ToList());
        }
    }
}
