using System.Security.Cryptography;
using System.Text;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;

namespace SmartCare.Domain.Dispatch
{
    public class DeliveryOptions
    {
        public double MaxPickupRadiusKm { get; set; } = 10;
        public int LocationFreshnessMinutes { get; set; } = 5;
        public int OfferTimeoutSeconds { get; set; } = 60;
        public decimal BaseEarning { get; set; } = 15m;
        public decimal EarningPerKm { get; set; } = 4m;
        public double ArrivalRadiusMeters { get; set; } = 200;
        /// <summary>HMAC secret for the hand-over code. At least 32 characters.</summary>
        public string CodeSecret { get; set; } = string.Empty;
    }

    public static class GeoMath
    {
        public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
        {
            static double Rad(double d) => d * Math.PI / 180;
            var dLat = Rad(lat2 - lat1);
            var dLon = Rad(lon2 - lon1);
            var a = Math.Pow(Math.Sin(dLat / 2), 2) +
                    Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(dLon / 2), 2);
            return 6371 * 2 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
        }
    }

    public record DriverCandidate(Delivery Driver, double DistanceKm, int ActiveOrders);

    public static class DispatchPolicy
    {
        /// <summary>Eligible drivers, best first. Lower score wins.</summary>
        public static IReadOnlyList<DriverCandidate> Rank(
            IEnumerable<Delivery> drivers,
            IReadOnlyCollection<DeliveryAssignment> activeAssignments,
            IReadOnlySet<string> excludedDriverIds,
            double storeLat, double storeLng,
            decimal cashToCollect,
            DateTime now,
            DeliveryOptions options)
        {
            var oldestAllowed = now.AddMinutes(-options.LocationFreshnessMinutes);
            var byDriver = activeAssignments.ToLookup(a => a.DriverId);

            return drivers
                .Where(d => !d.IsSuspended
                            && d.ShiftStatus == DriverShiftStatus.Online
                            && !excludedDriverIds.Contains(d.Id)
                            && d.LastLatitude is not null && d.LastLongitude is not null
                            && d.LastLocationAt >= oldestAllowed
                            // cash already promised to open jobs counts against the limit too
                            && (cashToCollect == 0 ||
                                d.CashInHand + byDriver[d.Id].Sum(a => a.CashToCollect) + cashToCollect <= d.CashLimit))
                .Select(d => new DriverCandidate(d,
                    GeoMath.DistanceKm(d.LastLatitude!.Value, d.LastLongitude!.Value, storeLat, storeLng),
                    byDriver[d.Id].Count()))
                .Where(c => c.ActiveOrders < c.Driver.MaxActiveOrders && c.DistanceKm <= options.MaxPickupRadiusKm)
                // one already-active order weighs like 3 extra km
                .OrderBy(c => c.DistanceKm + 3 * c.ActiveOrders)
                .ThenBy(c => c.Driver.LastAssignedAt ?? DateTime.MinValue)
                .ThenBy(c => c.Driver.Id, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// Hand-over code the customer reads to the driver. Derived with HMAC, so nothing secret is stored
    /// and the customer can be shown it again.
    /// </summary>
    public static class DeliveryCode
    {
        public static string Generate(Guid assignmentId, string secret)
        {
            if (secret is null || secret.Length < 32)
                throw new DomainException("Delivery:CodeSecret must be at least 32 characters.");

            var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), assignmentId.ToByteArray());
            var number = BitConverter.ToUInt32(hash, 0) % 1_000_000;
            return number.ToString("D6");
        }

        public static bool Verify(string? input, Guid assignmentId, string secret) =>
            CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(input?.Trim() ?? string.Empty),
                Encoding.UTF8.GetBytes(Generate(assignmentId, secret)));
    }

    /// <summary>Every stock and cash-payment change caused by the delivery flow.</summary>
    public static class OrderFulfillment
    {
        public static bool IsCashDue(Order order) =>
            order.Payment is null ||
            (order.Payment.Method == PaymentMethod.Cash && order.Payment.Status != PaymentStatus.Completed);

        public static bool IsPrepaid(Order order) => order.Payment?.Status == PaymentStatus.Completed;

        /// <summary>Cash orders still hold a reservation; prepaid orders were deducted at payment time.</summary>
        public static void CompleteDelivery(Order order)
        {
            var cash = IsCashDue(order);
            order.ChangeStatus(OrderStatus.Completed);
            if (!cash) return;

            foreach (var item in order.Items)
            {
                Loaded(item).Confirm(item.Quantity);
                if (item.Reservation is not null) item.Reservation.Status = ReservationStatus.Completed;
            }
            order.Payment?.MarkCompleted();
        }

        /// <returns>True when the customer had prepaid and is owed a refund.</returns>
        public static bool ReturnToStore(Order order)
        {
            var prepaid = IsPrepaid(order);
            order.ChangeStatus(OrderStatus.Returned);

            foreach (var item in order.Items)
            {
                var inventory = Loaded(item);
                if (prepaid) inventory.StockQuantity += item.Quantity;
                else inventory.Release(item.Quantity);
                if (item.Reservation is not null) item.Reservation.Status = ReservationStatus.Realesed;
            }
            if (!prepaid && order.Payment is not null) order.Payment.Status = PaymentStatus.Cancelled;
            return prepaid;
        }

        // Fail loudly: silently skipping an unloaded navigation is how stock drifts.
        private static Inventory Loaded(OrderItem item) =>
            item.Inventory ?? throw new DomainException("Order item inventory was not loaded.");
    }
}
