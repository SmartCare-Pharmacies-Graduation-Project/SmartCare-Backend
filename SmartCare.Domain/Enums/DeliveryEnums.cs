namespace SmartCare.Domain.Enums
{
    public enum DriverShiftStatus { Offline = 0, Online = 1, OnBreak = 2 }

    public enum VehicleType { Motorcycle = 0, Bicycle = 1, Car = 2 }

    /// <summary>Values up to ArrivedAtCustomer are "active"; a filtered unique index depends on this order.</summary>
    public enum AssignmentStatus
    {
        Offered = 0, Accepted = 1, ArrivedAtStore = 2, PickedUp = 3, ArrivedAtCustomer = 4,
        Delivered = 5, Rejected = 6, Expired = 7, Cancelled = 8, Failed = 9, Returned = 10
    }

    public enum CashEntryType { Collected = 0, Settlement = 1 }

    public enum DeliveryFailureReason { CustomerUnreachable = 0, CustomerRefused = 1, WrongAddress = 2, DamagedPackage = 3, Other = 4 }
}
