using Microsoft.Extensions.Options;
using SmartCare.Domain.Dispatch;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Deliveries
{
    public interface IDispatchService
    {
        /// <summary>Expires stale offers, then offers every waiting order to the best driver.</summary>
        Task<int> RunAsync(CancellationToken ct = default);
        /// <summary>Returns the new assignment, or null when no driver is eligible.</summary>
        Task<DeliveryAssignment?> OfferAsync(OnlineOrder order, string? forcedDriverId, CancellationToken ct = default);
    }

    public class DispatchService : IDispatchService
    {
        private static readonly TimeSpan ExpiredCooldown = TimeSpan.FromMinutes(10);

        private readonly IDeliveryStore _store;
        private readonly DeliveryOptions _options;
        private readonly TimeProvider _clock;

        public DispatchService(IDeliveryStore store, IOptions<DeliveryOptions> options, TimeProvider clock)
        {
            _store = store;
            _options = options.Value;
            _clock = clock;
        }

        private DateTime Now => _clock.GetUtcNow().UtcDateTime;

        public async Task<int> RunAsync(CancellationToken ct = default)
        {
            await CleanUpAsync(ct);

            var offered = 0;
            foreach (var order in await _store.GetOrdersAwaitingDriverAsync(50, ct))
            {
                try
                {
                    if (await OfferAsync(order, null, ct) is not null) offered++;
                }
                catch (DomainException ex)
                {
                    // One order with bad data must not block every order queued behind it.
                    System.Diagnostics.Trace.TraceWarning($"Dispatch skipped order {order.Id}: {ex.Message}");
                }
                catch (ConcurrencyConflictException)
                {
                    // Another instance changed the data, so everything loaded so far is stale.
                    // Stop here; the next run starts clean.
                    break;
                }
            }
            return offered;
        }

        private async Task CleanUpAsync(CancellationToken ct)
        {
            var changed = false;
            foreach (var a in await _store.GetActiveAssignmentsAsync(null, ct))
            {
                if (a.Order.Status is OrderStatus.Cancelled or OrderStatus.Expired
                    && a.Status <= AssignmentStatus.ArrivedAtStore)
                {
                    a.Cancel(Now, "Order cancelled");
                    changed = true;
                }
                else if (a.Status == AssignmentStatus.Offered && a.OfferExpiresAt < Now)
                {
                    a.Expire(Now);
                    changed = true;
                }
            }
            if (changed) await _store.SaveChangesAsync(ct);
        }

        public async Task<DeliveryAssignment?> OfferAsync(OnlineOrder order, string? forcedDriverId, CancellationToken ct = default)
        {
            if (order.Status != OrderStatus.Ready_To_Ship)
                throw new DomainException($"Order is {order.Status}, not ready to ship.");

            var pickup = order.Items.Select(i => i.Inventory?.Store).FirstOrDefault(s => s is not null)
                         ?? throw new DomainException("Order has no pickup store.");

            if (order.Address is null)
                throw new DomainException("Order has no delivery address.");

            var history = await _store.GetAssignmentsForOrderAsync(order.Id, ct);
            if (history.Any(a => a.IsActive))
                throw new DomainException("Order already has an active assignment.");

            var excluded = forcedDriverId is not null
                ? new HashSet<string>()
                : history.Where(a => a.Status is AssignmentStatus.Rejected or AssignmentStatus.Cancelled
                                     || (a.Status == AssignmentStatus.Expired && a.ClosedAt > Now - ExpiredCooldown))
                         .Select(a => a.DriverId)
                         .ToHashSet();

            var cash = OrderFulfillment.IsCashDue(order) ? order.TotalPrice : 0;
            var drivers = await _store.GetDriversAsync(DriverShiftStatus.Online, ct);
            if (forcedDriverId is not null) drivers = drivers.Where(d => d.Id == forcedDriverId).ToList();

            var active = await _store.GetActiveAssignmentsAsync(null, ct);
            var best = DispatchPolicy
                .Rank(drivers, active, excluded, pickup.Latitude, pickup.Longitude, cash, Now, _options)
                .FirstOrDefault();
            if (best is null) return null;

            var km = (decimal)Math.Round(GeoMath.DistanceKm(
                pickup.Latitude, pickup.Longitude, order.Address.Latitude, order.Address.Longitude), 2);

            var assignment = new DeliveryAssignment
            {
                OrderId = order.Id,
                Order = order,
                DriverId = best.Driver.Id,
                Driver = best.Driver,
                DistanceKm = km,
                DriverEarning = Math.Round(_options.BaseEarning + _options.EarningPerKm * km, 2),
                CashToCollect = cash,
                OfferedAt = Now,
                OfferExpiresAt = Now.AddSeconds(_options.OfferTimeoutSeconds)
            };
            best.Driver.LastAssignedAt = Now;
            _store.Add(assignment);
            await _store.SaveChangesAsync(ct);
            return assignment;
        }
    }
}
