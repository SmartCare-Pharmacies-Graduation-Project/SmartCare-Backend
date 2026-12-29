using NetTopologySuite.Index.HPRtree;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;

namespace SmartCare.Domain.OrderStates
{
    /// <summary>
    /// Order is currently out for delivery.
    /// </summary>
    public class ShippedState : IOrderState
    {
        public void Handle(Order order, OrderStatus nextStatus)
        {
            if (nextStatus is OrderStatus.Completed or OrderStatus.Returned)
            {
                order.SetStatus(nextStatus);
                return;
            }

            throw new InvalidOperationException("Invalid Shipped transition");
        }
    }
}