using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;

namespace SmartCare.Domain.Entities
{
    /// <summary>A delivery rider. Id equals the Identity user id.</summary>
    public class Delivery
    {
        public string Id { get; set; } = null!;
        public ApplictionUser User { get; set; } = null!;
        public ICollection<OnlineOrder> Orders { get; set; } = new List<OnlineOrder>();

        public bool IsSuspended { get; private set; }
        public string? SuspensionReason { get; private set; }
        public DriverShiftStatus ShiftStatus { get; private set; } = DriverShiftStatus.Offline;

        public VehicleType VehicleType { get; set; }
        public string? VehiclePlate { get; set; }

        public double? LastLatitude { get; private set; }
        public double? LastLongitude { get; private set; }
        public DateTime? LastLocationAt { get; private set; }

        public int MaxActiveOrders { get; private set; } = 2;
        public decimal CashInHand { get; private set; }
        public decimal CashLimit { get; private set; } = 3000m;

        public DateTime? LastAssignedAt { get; set; }

        public void GoOnline()
        {
            if (IsSuspended) throw new DomainException("Suspended drivers cannot go online.");
            ShiftStatus = DriverShiftStatus.Online;
        }

        public void TakeBreak()
        {
            if (ShiftStatus != DriverShiftStatus.Online) throw new DomainException("Only online drivers can take a break.");
            ShiftStatus = DriverShiftStatus.OnBreak;
        }

        public void GoOffline(int activeOrders)
        {
            if (activeOrders > 0) throw new DomainException("Finish or release your active orders before going offline.");
            ShiftStatus = DriverShiftStatus.Offline;
        }

        public void Suspend(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A suspension reason is required.");
            IsSuspended = true;
            SuspensionReason = reason.Trim();
            ShiftStatus = DriverShiftStatus.Offline;
        }

        public void Reinstate()
        {
            IsSuspended = false;
            SuspensionReason = null;
        }

        public void UpdateLimits(int maxActiveOrders, decimal cashLimit)
        {
            if (maxActiveOrders is < 1 or > 5) throw new DomainException("Max active orders must be between 1 and 5.");
            if (cashLimit < 0) throw new DomainException("Cash limit cannot be negative.");
            MaxActiveOrders = maxActiveOrders;
            CashLimit = cashLimit;
        }

        public void UpdateLocation(double latitude, double longitude, DateTime utcNow)
        {
            if (latitude is not (>= -90 and <= 90) || longitude is not (>= -180 and <= 180))
                throw new DomainException("Invalid coordinates.");
            LastLatitude = latitude;
            LastLongitude = longitude;
            LastLocationAt = utcNow;
        }

        public void AddCash(decimal amount)
        {
            if (amount <= 0) throw new DomainException("Amount must be positive.");
            CashInHand += amount;
        }

        public void SettleCash(decimal amount)
        {
            if (amount <= 0 || amount > CashInHand)
                throw new DomainException("Settlement must be positive and not exceed the cash in hand.");
            CashInHand -= amount;
        }
    }
}
