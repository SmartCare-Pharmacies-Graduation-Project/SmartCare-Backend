using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using SmartCare.Application.commens;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Ordering;

namespace SmartCare.Application.Features.Checkout.Engines
{
    public record CreatedOrder(Order Order, PricedParcel Parcel, IReadOnlyList<OrderItem> Items, string? PickupCode);

    public interface IReservationEngine
    {
        /// <summary>Creates one order per parcel and reserves its stock, all or nothing.</summary>
        /// <exception cref="ConcurrencyConflictException">Stock ran out since the quote.</exception>
        Task<IReadOnlyList<CreatedOrder>> CreateAsync(Basket basket, Quote quote, Guid checkoutId,
            Guid? addressId, CancellationToken ct);
    }

    /// <summary>Step 3: lock stock rows, re-check, create orders and reservations, save once.</summary>
    public class ReservationEngine : IReservationEngine
    {
        private readonly ICheckoutStore _store;
        private readonly ISqlLockManager _locks;
        private readonly TimeProvider _clock;
        private readonly TimeSpan _holdFor;

        public ReservationEngine(ICheckoutStore store, ISqlLockManager locks, TimeProvider clock, IConfiguration configuration)
        {
            _store = store;
            _locks = locks;
            _clock = clock;
            var minutes = configuration.GetValue<int>("ReservationTimes:ForOrderExpirationMinutes");
            _holdFor = TimeSpan.FromMinutes(minutes > 0 ? minutes : 15);
        }

        public async Task<IReadOnlyList<CreatedOrder>> CreateAsync(Basket basket, Quote quote, Guid checkoutId,
            Guid? addressId, CancellationToken ct)
        {
            var inventoryIds = quote.Parcels.SelectMany(p => p.Parcel.Lines).Select(l => l.InventoryId)
                .Distinct().OrderBy(id => id).ToList(); // one global lock order, so no deadlocks

            var held = new List<IAsyncDisposable>();
            try
            {
                foreach (var id in inventoryIds)
                    held.Add(await _locks.AcquireLockAsync($"InventoryRow-{id}", "Exclusive", 10000));

                var rows = (await _store.GetInventoriesForUpdateAsync(inventoryIds, ct)).ToDictionary(i => i.Id);
                var now = _clock.GetUtcNow().UtcDateTime;
                var created = quote.Parcels
                    .Select(p => Build(basket, quote.Plan.Type, p, rows, checkoutId, addressId, now))
                    .ToList();

                await _store.SaveChangesAsync(ct);
                return created;
            }
            finally
            {
                for (var i = held.Count - 1; i >= 0; i--)
                    await held[i].DisposeAsync();
            }
        }

        private CreatedOrder Build(Basket basket, FulfillmentType type, PricedParcel priced,
            IReadOnlyDictionary<Guid, SmartCare.Domain.Entities.Inventory> rows, Guid checkoutId, Guid? addressId, DateTime now)
        {
            Order order;
            string? pickupCode = null;
            if (type == FulfillmentType.Pickup)
            {
                var pickUp = PickUpOrder.Create(basket.Client.Id, priced.Subtotal, priced.Parcel.Store.Id);
                pickupCode = RandomNumberGenerator.GetInt32(0, 10_000_000).ToString("D7");
                pickUp.AddPickUpCode(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pickupCode))));
                order = pickUp;
            }
            else
            {
                var online = OnlineOrder.Create(basket.Client.Id, priced.Subtotal,
                    addressId ?? throw new DomainException("A delivery address is required."));
                online.DeleiveryFees = priced.DeliveryFee;
                online.TotalPrice = online.GetTotalFees();
                order = online;
            }
            order.Id = Guid.NewGuid();
            order.CheckoutId = checkoutId;
            _store.Add(order);

            var items = new List<OrderItem>();
            var reservations = new List<Reservation>();
            foreach (var line in priced.Parcel.Lines)
            {
                if (!rows.TryGetValue(line.InventoryId, out var inventory) || !inventory.Reserve(line.Quantity))
                    throw new ConcurrencyConflictException($"'{line.ProductName}' just sold out. Request new options.");

                var item = new OrderItem
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, ProductId = line.ProductId,
                    InvetoryId = line.InventoryId, Quantity = line.Quantity,
                    UnitPrice = basket.UnitPrices[line.ProductId],
                    SubTotal = basket.PriceOf(line.ProductId, line.Quantity)
                };
                var reservation = new Reservation
                {
                    Id = Guid.NewGuid(), OrderItemId = item.Id, ProductId = line.ProductId,
                    InventoryId = line.InventoryId, QuantityReserved = line.Quantity,
                    ReservedAt = now, ExpiredAt = now.Add(_holdFor),
                    Status = ReservationStatus.ReservedUntilPayment
                };
                item.ReservationId = reservation.Id;
                items.Add(item);
                reservations.Add(reservation);
            }

            items.ForEach(_store.Add);
            reservations.ForEach(_store.Add);
            return new CreatedOrder(order, priced, items, pickupCode);
        }
    }
}
