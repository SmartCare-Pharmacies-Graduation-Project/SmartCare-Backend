using Microsoft.Extensions.Options;
using SmartCare.Application.ExternalServiceInterfaces;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Ordering;

namespace SmartCare.Application.Features.Checkout.Engines
{
    public record PricedParcel(Parcel Parcel, decimal Subtotal, decimal DeliveryFee);

    public record Quote(FulfillmentPlan Plan, IReadOnlyList<PricedParcel> Parcels)
    {
        public decimal Subtotal => Parcels.Sum(p => p.Subtotal);
        public decimal DeliveryFees => Parcels.Sum(p => p.DeliveryFee);
        public decimal Total => Subtotal + DeliveryFees;
    }

    public interface IQuoteEngine
    {
        /// <param name="destination">Null when only pickup is wanted.</param>
        Task<IReadOnlyList<Quote>> QuoteAsync(Basket basket, GeoPoint? destination, GeoPoint? pickupFrom,
            Guid? pickupStoreId, CancellationToken ct);
    }

    /// <summary>
    /// Step 2: combine stock, store selection and pricing. Options and order placement both use it,
    /// so the price a customer sees is computed exactly like the price they pay.
    /// </summary>
    public class QuoteEngine : IQuoteEngine
    {
        private readonly ICheckoutStore _store;
        private readonly IMapService _map;
        private readonly OrderingOptions _options;

        public QuoteEngine(ICheckoutStore store, IMapService map, IOptions<OrderingOptions> options)
        {
            _store = store;
            _map = map;
            _options = options.Value;
        }

        public async Task<IReadOnlyList<Quote>> QuoteAsync(Basket basket, GeoPoint? destination, GeoPoint? pickupFrom,
            Guid? pickupStoreId, CancellationToken ct)
        {
            var stock = await _store.GetStockAsync(basket.Quantities.Keys.ToList(), ct);

            var plans = new List<FulfillmentPlan>();
            if (destination is not null)
                plans.AddRange(StoreSelectionEngine.ForDelivery(basket.Quantities, stock, destination, _options));
            plans.AddRange(StoreSelectionEngine.ForPickup(
                basket.Quantities, stock, pickupFrom ?? destination, _options, pickupStoreId));

            return plans.Select(plan => new Quote(plan, plan.Parcels.Select(p => new PricedParcel(
                    p,
                    p.Lines.Sum(l => basket.PriceOf(l.ProductId, l.Quantity)),
                    plan.Type == FulfillmentType.Pickup
                        ? 0
                        : Math.Round(_map.GetDeliveryFee(p.DistanceKm ?? 0), 2)))
                .ToList())).ToList();
        }
    }
}
