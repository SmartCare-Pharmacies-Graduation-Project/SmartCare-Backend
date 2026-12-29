using NetTopologySuite.Index.HPRtree;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;

namespace SmartCare.Domain.OrderStates
{
    /// <summary>
    /// Order is ready for customer pickup.
    /// </summary>
    public class WaitingForPickupState : IOrderState
    {
        public void Handle(Order order, OrderStatus nextStatus)
        {
            if (order is not PickUpOrder)
                throw new InvalidOperationException("Invalid order type");

            if (nextStatus is OrderStatus.Completed or OrderStatus.Cancelled or OrderStatus.Expired)
            {
                order.SetStatus(nextStatus);
                return;
            }

            throw new InvalidOperationException("Invalid pickup transition");
        }
    }
}