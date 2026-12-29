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

        public OrderExpirationJob(ICheckoutStore store, IEventPublisherService events)
        {
            _store = store;
            _events = events;
        }

        public async Task ExpireAsync(Guid orderId)
        {
            var order = await _store.GetOrderForExpiryAsync(orderId, CancellationToken.None);
            if (order is null || order.Status != OrderStatus.Pending) return;

            foreach (var item in order.Items)
            {
                var reservation = item.Reservation;
                if (reservation is null || reservation.Status != ReservationStatus.ReservedUntilPayment) continue;
                item.Inventory.Release(reservation.QuantityReserved);
                reservation.Status = ReservationStatus.PaymentTimeOut;
            }
            order.ChangeStatus(OrderStatus.Expired);
            await _store.SaveChangesAsync(CancellationToken.None);
            await _events.PublishOrderExpirationNotification(order.ClientId!, order.Id);
        }
    }
}
