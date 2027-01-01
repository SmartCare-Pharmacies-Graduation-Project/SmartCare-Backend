using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SmartCare.Domain.Enums
{
    public enum PaymentStatus
    {
        Pending, Completed, Failed , Refunded , Cancelled,
        /// <summary>Money was received for an order that can no longer be fulfilled. Must be refunded.</summary>
        RefundRequired
    }
}
