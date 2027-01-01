using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartCare.API.Helpers;
using SmartCare.Application.Features.Deliveries;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Enums;
using Routes = SmartCare.API.Helpers.ApplicationRouting.Delivery;

namespace SmartCare.API.Controllers
{
    public record ShiftRequest(DriverShiftStatus Status);
    public record LocationRequest(double Latitude, double Longitude);
    public record NoteRequest(string? Note);
    public record CompleteRequest(string Code, decimal CashCollected);
    public record FailRequest(DeliveryFailureReason Reason, string? Note);
    public record ReasonRequest(string Reason);
    public record LimitsRequest(int MaxActiveOrders, decimal CashLimit);
    public record AmountRequest(decimal Amount);
    public record AssignRequest(string? DriverId);

    [ApiController]
    public abstract class MediatorController : ControllerBase
    {
        private readonly IMediator _mediator;
        protected MediatorController(IMediator mediator) => _mediator = mediator;

        protected IMediator Mediator => _mediator;

        protected string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        protected async Task<IActionResult> Send<T>(IRequest<Response<T>> request, CancellationToken ct) =>
            ControllersHelperMethods.FinalResponse(await _mediator.Send(request, ct));
    }

    /// <summary>The rider app. Every action is scoped to the signed-in driver.</summary>
    [Authorize(Roles = "DELIVERY")]
    public class DriverController : MediatorController
    {
        public DriverController(IMediator mediator) : base(mediator) { }

        [HttpGet(Routes.Profile)]
        public Task<IActionResult> Profile(CancellationToken ct) => Send(new GetDriverProfileQuery(UserId), ct);

        [HttpPut(Routes.Shift)]
        public Task<IActionResult> Shift(ShiftRequest body, CancellationToken ct) => Send(new SetShiftCommand(UserId, body.Status), ct);

        [HttpPost(Routes.Location)]
        public Task<IActionResult> Location(LocationRequest body, CancellationToken ct) =>
            Send(new UpdateLocationCommand(UserId, body.Latitude, body.Longitude), ct);

        [HttpGet(Routes.Assignments)]
        public Task<IActionResult> Assignments(CancellationToken ct) => Send(new GetMyAssignmentsQuery(UserId), ct);

        /// <summary>action: Accept, Reject, ArrivedAtStore, PickedUp, ArrivedAtCustomer or Release.</summary>
        [HttpPost(Routes.Action)]
        public Task<IActionResult> Act(Guid id, DriverAction action, NoteRequest? body, CancellationToken ct) =>
            Send(new DriverActionCommand(UserId, id, action, body?.Note), ct);

        [HttpPost(Routes.Complete)]
        public Task<IActionResult> Complete(Guid id, CompleteRequest body, CancellationToken ct) =>
            Send(new CompleteDeliveryCommand(UserId, id, body.Code, body.CashCollected), ct);

        [HttpPost(Routes.Fail)]
        public Task<IActionResult> Fail(Guid id, FailRequest body, CancellationToken ct) =>
            Send(new FailDeliveryCommand(UserId, id, body.Reason, body.Note), ct);

        [HttpGet(Routes.Earnings)]
        public Task<IActionResult> Earnings([FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct) =>
            Send(new GetEarningsQuery(UserId, from.ToUniversalTime(), to.ToUniversalTime()), ct);
    }

    public class DeliveryOperationsController : MediatorController
    {
        public DeliveryOperationsController(IMediator mediator) : base(mediator) { }

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpGet(Routes.Fleet)]
        public Task<IActionResult> Fleet([FromQuery] DriverShiftStatus? status, CancellationToken ct) => Send(new GetFleetQuery(status), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPost(Routes.Suspend)]
        public Task<IActionResult> Suspend(string driverId, ReasonRequest body, CancellationToken ct) =>
            Send(new SuspendDriverCommand(driverId, body.Reason), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPost(Routes.Reinstate)]
        public Task<IActionResult> Reinstate(string driverId, CancellationToken ct) => Send(new ReinstateDriverCommand(driverId), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPut(Routes.Limits)]
        public Task<IActionResult> Limits(string driverId, LimitsRequest body, CancellationToken ct) =>
            Send(new UpdateDriverLimitsCommand(driverId, body.MaxActiveOrders, body.CashLimit), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPost(Routes.Settle)]
        public Task<IActionResult> Settle(string driverId, AmountRequest body, CancellationToken ct) =>
            Send(new SettleCashCommand(driverId, body.Amount, UserId), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpGet(Routes.Unassigned)]
        public Task<IActionResult> Unassigned(CancellationToken ct) => Send(new GetUnassignedOrdersQuery(), ct);

        /// <summary>Omit driverId to let the dispatcher choose.</summary>
        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPost(Routes.Assign)]
        public Task<IActionResult> Assign(Guid orderId, AssignRequest body, CancellationToken ct) =>
            Send(new AssignDriverCommand(orderId, body.DriverId), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPost(Routes.Unassign)]
        public Task<IActionResult> Unassign(Guid orderId, ReasonRequest body, CancellationToken ct) =>
            Send(new UnassignOrderCommand(orderId, body.Reason), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpPost(Routes.UnlockCode)]
        public Task<IActionResult> UnlockCode(Guid id, CancellationToken ct) => Send(new UnlockDeliveryCodeCommand(id), ct);

        [Authorize(Roles = "DASHBOARD_ADMIN,PHARMACIST"), HttpPost(Routes.ConfirmReturn)]
        public async Task<IActionResult> ConfirmReturn(Guid id, CancellationToken ct)
        {
            Guid? storeId = null;
            if (!User.IsInRole("DASHBOARD_ADMIN"))
            {
                // a pharmacist may only take back parcels of their own branch
                if (!Guid.TryParse(User.FindFirstValue("StoreId"), out var own)) return Forbid();
                storeId = own;
            }
            return await Send(new ConfirmReturnCommand(id, storeId), ct);
        }
    }

    [Authorize]
    public class OrderTrackingController : MediatorController
    {
        public OrderTrackingController(IMediator mediator) : base(mediator) { }

        [HttpGet(Routes.Track)]
        public Task<IActionResult> Track(Guid orderId, CancellationToken ct) => Send(new TrackOrderQuery(orderId, UserId), ct);
    }
}
