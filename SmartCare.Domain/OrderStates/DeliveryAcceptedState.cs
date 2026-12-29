using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;

namespace SmartCare.Domain.OrderStates
{
    /// <summary>
    /// Delivery has been accepted and is being prepared.
    /// </summary>
    public class DeliveryAcceptedState : IOrderState
    {
        public void Handle(Order order, OrderStatus nextStatus)
        {
            if (order is not OnlineOrder)
                throw new InvalidOperationException("Invalid order type");

            // Ready_To_Ship: the driver released the order before collecting it.
            if (nextStatus is OrderStatus.Shipped or OrderStatus.Ready_To_Ship or OrderStatus.Cancelled)
            {
                order.SetStatus(nextStatus);
                return;
            }

            throw new InvalidOperationException("Invalid delivery transition");
        }
    }
}