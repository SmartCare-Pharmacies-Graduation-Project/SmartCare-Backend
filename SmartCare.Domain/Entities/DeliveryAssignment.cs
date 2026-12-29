using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;

namespace SmartCare.Domain.Entities
{
    /// <summary>One attempt by one driver to deliver one order.</summary>
    public class DeliveryAssignment
    {
        public const int MaxCodeAttempts = 5;

        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid OrderId { get; set; }
        public OnlineOrder Order { get; set; } = null!;
        public string DriverId { get; set; } = null!;
        public Delivery Driver { get; set; } = null!;

        public AssignmentStatus Status { get; private set; } = AssignmentStatus.Offered;
        public decimal DistanceKm { get; set; }
        public decimal DriverEarning { get; set; }
        public decimal CashToCollect { get; set; }

        public DateTime OfferedAt { get; set; }
        public DateTime OfferExpiresAt { get; set; }
        public DateTime? AcceptedAt { get; private set; }
        public DateTime? ArrivedAtStoreAt { get; private set; }
        public DateTime? PickedUpAt { get; private set; }
        public DateTime? ArrivedAtCustomerAt { get; private set; }
        public DateTime? ClosedAt { get; private set; }

        public int CodeAttempts { get; private set; }
        public DeliveryFailureReason? FailureReason { get; private set; }
        public string? Note { get; private set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        public bool IsActive => Status <= AssignmentStatus.ArrivedAtCustomer;
        public bool IsCodeLocked => CodeAttempts >= MaxCodeAttempts;

        public void Accept(DateTime now)
        {
            Require(AssignmentStatus.Offered);
            if (now > OfferExpiresAt) throw new DomainException("This offer has expired.");
            Status = AssignmentStatus.Accepted;
            AcceptedAt = now;
        }

        public void Reject(DateTime now, string? note)
        {
            Require(AssignmentStatus.Offered);
            Close(AssignmentStatus.Rejected, now, note);
        }

        public void Expire(DateTime now)
        {
            Require(AssignmentStatus.Offered);
            Close(AssignmentStatus.Expired, now, null);
        }

        public void ArriveAtStore(DateTime now)
        {
            Require(AssignmentStatus.Accepted);
            Status = AssignmentStatus.ArrivedAtStore;
            ArrivedAtStoreAt = now;
        }

        public void PickUp(DateTime now)
        {
            Require(AssignmentStatus.ArrivedAtStore);
            Status = AssignmentStatus.PickedUp;
            PickedUpAt = now;
        }

        public void ArriveAtCustomer(DateTime now)
        {
            Require(AssignmentStatus.PickedUp);
            Status = AssignmentStatus.ArrivedAtCustomer;
            ArrivedAtCustomerAt = now;
        }

        public void RegisterWrongCode()
        {
            Require(AssignmentStatus.ArrivedAtCustomer);
            CodeAttempts++;
        }

        /// <summary>Operations override after verifying the customer's identity.</summary>
        public void ResetCodeAttempts()
        {
            Require(AssignmentStatus.ArrivedAtCustomer);
            CodeAttempts = 0;
        }

        public void Deliver(DateTime now)
        {
            Require(AssignmentStatus.ArrivedAtCustomer);
            Close(AssignmentStatus.Delivered, now, null);
        }

        public void Fail(DateTime now, DeliveryFailureReason reason, string? note)
        {
            Require(AssignmentStatus.PickedUp, AssignmentStatus.ArrivedAtCustomer);
            FailureReason = reason;
            Close(AssignmentStatus.Failed, now, note);
        }

        public void ConfirmReturned(DateTime now)
        {
            Require(AssignmentStatus.Failed);
            Close(AssignmentStatus.Returned, now, Note);
        }

        /// <summary>Allowed only while the goods are still in the store.</summary>
        public void Cancel(DateTime now, string? note)
        {
            Require(AssignmentStatus.Offered, AssignmentStatus.Accepted, AssignmentStatus.ArrivedAtStore);
            Close(AssignmentStatus.Cancelled, now, note);
        }

        private void Close(AssignmentStatus status, DateTime now, string? note)
        {
            Status = status;
            ClosedAt = now;
            Note = note;
        }

        private void Require(params AssignmentStatus[] allowed)
        {
            if (!allowed.Contains(Status))
                throw new DomainException($"Action not allowed while the assignment is {Status}.");
        }
    }

    public class CashEntry
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string DriverId { get; set; } = null!;
        public Guid? AssignmentId { get; set; }
        public CashEntryType Type { get; set; }
        public decimal Amount { get; set; }
        public string? RecordedBy { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class DriverShift
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string DriverId { get; set; } = null!;
        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
    }

    public class DriverLocationPing
    {
        public long Id { get; set; }
        public string DriverId { get; set; } = null!;
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public DateTime RecordedAt { get; set; }
    }
}
