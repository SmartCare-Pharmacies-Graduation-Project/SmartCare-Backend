using SmartCare.Application.Features.Payments.Services;
using SmartCare.Application.IServices;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Checkout.Engines
{
    public interface IOrderExpirationJob
    {
        Task ExpireAsync(Guid orderId);
    }

    /// <summary>Releases the stock of an order that was never paid.</summary>
    public class OrderExpirationJob : IOrderExpirationJob
    {
        private readonly ICheckoutStore _store;
        private readonly IEventPublisherService _events;
        private readonly IPaymentSessionService _sessions;
        private readonly TimeProvider _clock;

        public OrderExpirationJob(ICheckoutStore store, IEventPublisherService events, IPaymentSessionService sessions, TimeProvider clock)
        {
            _store = store;
            _events = events;
            _sessions = sessions;
            _clock = clock;
        }

        public async Task ExpireAsync(Guid orderId)
        {
            var order = await _store.GetOrderForExpiryAsync(orderId, CancellationToken.None);
            if (order is null || order.Status != OrderStatus.Pending) return;

            // Opening a payment page extends the hold and schedules a later check, so this early one does nothing.
            var now = _clock.GetUtcNow().UtcDateTime;
            if (order.Items.Any(i => i.Reservation is { Status: ReservationStatus.ReservedUntilPayment } r && r.ExpiredAt > now)) return;

            foreach (var item in order.Items)
            {
                var reservation = item.Reservation;
                if (reservation is null || reservation.Status != ReservationStatus.ReservedUntilPayment) continue;
                item.Inventory.Release(reservation.QuantityReserved);
                reservation.Status = ReservationStatus.PaymentTimeOut;
            }
            order.ChangeStatus(OrderStatus.Expired);
            await _store.SaveChangesAsync(CancellationToken.None);
            // Without this a card could still be charged for an order that no longer exists.
            await _sessions.CancelOpenSessionAsync(order.Id, CancellationToken.None);
            await _events.PublishOrderExpirationNotification(order.ClientId!, order.Id);
        }
    }
}
