using MediatR;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Ordering;

namespace SmartCare.Application.Features.Checkout
{
    /// <param name="AddressId">Required for delivery options.</param>
    /// <param name="Latitude">Optional position used only to sort pickup suggestions.</param>
    public record GetCheckoutOptionsQuery(string ClientId, Guid CartId, Guid? AddressId,
        double? Latitude = null, double? Longitude = null) : IRequest<Response<CheckoutOptionsDto>>;

    /// <param name="CheckoutId">From the options response. Sending it twice never creates a second set of orders.</param>
    /// <param name="ExpectedTotal">The total the customer saw and accepted.</param>
    public record PlaceOrderCommand(string ClientId, Guid CheckoutId, Guid CartId, FulfillmentType Type,
        Guid? AddressId, Guid? StoreId, decimal ExpectedTotal) : IRequest<Response<CheckoutResultDto>>;

    public record CheckoutOptionsDto(Guid CheckoutId, List<CheckoutOptionDto> Options);

    public record CheckoutOptionDto(string Type, Guid? StoreId, List<ParcelDto> Parcels,
        List<Guid> MissingProductIds, decimal Subtotal, decimal DeliveryFees, decimal Total);

    public record ParcelDto(Guid StoreId, string StoreName, double? DistanceKm, List<ParcelLineDto> Lines,
        decimal Subtotal, decimal DeliveryFee);

    public record ParcelLineDto(Guid ProductId, string ProductName, int Quantity, decimal UnitPrice);

    public record CheckoutResultDto(Guid CheckoutId, List<PlacedOrderDto> Orders, decimal Total);

    public record PlacedOrderDto(Guid OrderId, Guid? StoreId, string? StoreName, string Status,
        decimal DeliveryFee, decimal Total);
}
