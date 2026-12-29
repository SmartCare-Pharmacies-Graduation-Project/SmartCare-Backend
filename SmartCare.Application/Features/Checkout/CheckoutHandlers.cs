using System.Net;
using MediatR;
using SmartCare.Application.commens;
using SmartCare.Application.Features.Checkout.Engines;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Ordering;

namespace SmartCare.Application.Features.Checkout
{
    public class GetCheckoutOptionsHandler : IRequestHandler<GetCheckoutOptionsQuery, Response<CheckoutOptionsDto>>
    {
        private readonly ICheckoutStore _store;
        private readonly IBasketEngine _baskets;
        private readonly IQuoteEngine _quotes;
        private readonly IResponseHandler _respond;

        public GetCheckoutOptionsHandler(ICheckoutStore store, IBasketEngine baskets, IQuoteEngine quotes, IResponseHandler respond)
        {
            _store = store;
            _baskets = baskets;
            _quotes = quotes;
            _respond = respond;
        }

        public async Task<Response<CheckoutOptionsDto>> Handle(GetCheckoutOptionsQuery r, CancellationToken ct)
        {
            var (basket, error) = await _baskets.LoadAsync(r.ClientId, r.CartId, ct);
            if (basket is null) return _respond.BadRequest<CheckoutOptionsDto>(error!);

            GeoPoint? destination = null;
            if (r.AddressId is not null)
            {
                var address = await _store.GetAddressAsync(r.AddressId.Value, ct);
                if (address is null || address.IsDeleted || address.ClientId != r.ClientId)
                    return _respond.BadRequest<CheckoutOptionsDto>("Delivery address not found.");
                destination = new GeoPoint(address.Latitude, address.Longitude);
            }

            var from = r.Latitude is not null && r.Longitude is not null
                ? new GeoPoint(r.Latitude.Value, r.Longitude.Value)
                : null;

            var quotes = await _quotes.QuoteAsync(basket, destination, from, null, ct);
                        return _respond.Success(new CheckoutOptionsDto(Guid.NewGuid(), quotes.Select(q => ToDto(q, basket)).ToList()),
                quotes.Count == 0
                    ? "No pharmacy can currently supply this basket. Try removing an item."
                    : "Choose how to receive your order.");
        }

        private static CheckoutOptionDto ToDto(Quote q, Basket basket) => new(
            q.Plan.Type.ToString(),
            q.Plan.Type == FulfillmentType.Pickup ? q.Parcels[0].Parcel.Store.Id : null,
            q.Parcels.Select(p => new ParcelDto(
                p.Parcel.Store.Id, p.Parcel.Store.Name,
                p.Parcel.DistanceKm is null ? null : Math.Round(p.Parcel.DistanceKm.Value, 2),
                p.Parcel.Lines.Select(l => new ParcelLineDto(l.ProductId, l.ProductName, l.Quantity,
                    basket.UnitPrices[l.ProductId])).ToList(),
                p.Subtotal, p.DeliveryFee)).ToList(),
            q.Plan.MissingProductIds.ToList(), q.Subtotal, q.DeliveryFees, q.Total);
    }

    public class PlaceOrderHandler : IRequestHandler<PlaceOrderCommand, Response<CheckoutResultDto>>
    {
        private readonly ICheckoutStore _store;
        private readonly IBasketEngine _baskets;
        private readonly IQuoteEngine _quotes;
        private readonly IReservationEngine _reservations;
        private readonly IPostOrderEngine _after;
        private readonly ISqlLockManager _locks;
        private readonly IResponseHandler _respond;

        public PlaceOrderHandler(ICheckoutStore store, IBasketEngine baskets, IQuoteEngine quotes,
            IReservationEngine reservations, IPostOrderEngine after, ISqlLockManager locks, IResponseHandler respond)
        {
            _store = store;
            _baskets = baskets;
            _quotes = quotes;
            _reservations = reservations;
            _after = after;
            _locks = locks;
            _respond = respond;
        }

        public async Task<Response<CheckoutResultDto>> Handle(PlaceOrderCommand r, CancellationToken ct)
        {
            if (r.CheckoutId == Guid.Empty)
                return _respond.BadRequest<CheckoutResultDto>("checkoutId is required.");

            // Serialises double taps and client retries of the same customer.
            await using var customerLock = await _locks.AcquireLockAsync($"Checkout-{r.ClientId}", "Exclusive", 10000);

            var existing = await _store.GetByCheckoutAsync(r.ClientId, r.CheckoutId, ct);
            if (existing.Count > 0)
                return _respond.Success(ToResult(r.CheckoutId, existing), "Order already placed.");

            var (basket, error) = await _baskets.LoadAsync(r.ClientId, r.CartId, ct);
            if (basket is null) return _respond.BadRequest<CheckoutResultDto>(error!);

            var pickup = r.Type == FulfillmentType.Pickup;
            Address? address = null;
            if (pickup)
            {
                if (r.StoreId is null) return _respond.BadRequest<CheckoutResultDto>("storeId is required for pickup.");
            }
            else
            {
                address = r.AddressId is null ? null : await _store.GetAddressAsync(r.AddressId.Value, ct);
                if (address is null || address.IsDeleted || address.ClientId != r.ClientId)
                    return _respond.BadRequest<CheckoutResultDto>("Delivery address not found.");
            }

            var destination = address is null ? null : new GeoPoint(address.Latitude, address.Longitude);
            var quotes = await _quotes.QuoteAsync(basket, destination, null, pickup ? r.StoreId : null, ct);
            var quote = quotes.FirstOrDefault(q => q.Plan.Type == r.Type);

            if (quote is null)
                return Conflict("That option is no longer available. Request new options.");
            if (quote.Total != r.ExpectedTotal)
                return Conflict($"The total changed to {quote.Total:0.00}. Request new options.");

            IReadOnlyList<CreatedOrder> created;
            try
            {
                created = await _reservations.CreateAsync(basket, quote, r.CheckoutId, address?.Id, ct);
            }
            catch (ConcurrencyConflictException ex)
            {
                return Conflict(ex.Message);
            }

            await _after.RunAsync(basket, created, address, ct);

            return _respond.Success(new CheckoutResultDto(r.CheckoutId,
                created.Select(c => new PlacedOrderDto(c.Order.Id, c.Parcel.Parcel.Store.Id, c.Parcel.Parcel.Store.Name,
                    c.Order.Status.ToString(), c.Parcel.DeliveryFee, c.Order.TotalPrice)).ToList(),
                quote.Total), "Order placed. Pay each order to confirm it.");
        }

        private static CheckoutResultDto ToResult(Guid checkoutId, List<Order> orders)
        {
            var placed = orders.Select(o =>
            {
                var store = o.Items.Select(i => i.Inventory?.Store).FirstOrDefault(s => s is not null);
                return new PlacedOrderDto(o.Id, store?.Id, store?.Name, o.Status.ToString(),
                    (o as OnlineOrder)?.DeleiveryFees ?? 0, o.TotalPrice);
            }).ToList();
            return new CheckoutResultDto(checkoutId, placed, placed.Sum(p => p.Total));
        }

        private static Response<CheckoutResultDto> Conflict(string message) => new()
        {
            StatusCode = HttpStatusCode.Conflict,
            Succeeded = false,
            Message = message
        };
    }
}
