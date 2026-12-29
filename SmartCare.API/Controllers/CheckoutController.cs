using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartCare.Application.Features.Checkout;
using SmartCare.Domain.Ordering;
using Routes = SmartCare.API.Helpers.ApplicationRouting.Checkout;

namespace SmartCare.API.Controllers
{
    public record CheckoutOptionsRequest(Guid CartId, Guid? AddressId, double? Latitude, double? Longitude);

    public record PlaceOrderRequest(Guid CheckoutId, Guid CartId, FulfillmentType Type,
        Guid? AddressId, Guid? StoreId, decimal ExpectedTotal);

    [Authorize]
    public class CheckoutController : MediatorController
    {
        public CheckoutController(IMediator mediator) : base(mediator) { }

        /// <summary>Ways this cart can be fulfilled, with prices. Nothing is reserved.</summary>
        [HttpPost(Routes.Options)]
        public Task<IActionResult> Options(CheckoutOptionsRequest body, CancellationToken ct) =>
            Send(new GetCheckoutOptionsQuery(UserId, body.CartId, body.AddressId, body.Latitude, body.Longitude), ct);

        /// <summary>Places the option the customer chose and reserves stock.</summary>
        [HttpPost(Routes.Place)]
        public Task<IActionResult> Place(PlaceOrderRequest body, CancellationToken ct) =>
            Send(new PlaceOrderCommand(UserId, body.CheckoutId, body.CartId, body.Type,
                body.AddressId, body.StoreId, body.ExpectedTotal), ct);
    }
}
