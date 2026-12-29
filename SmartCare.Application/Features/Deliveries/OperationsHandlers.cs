using MediatR;
using Microsoft.Extensions.Options;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Dispatch;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Deliveries
{
    public class OperationsHandlers : DeliveryHandlerBase,
        IRequestHandler<GetFleetQuery, Response<List<DriverDto>>>,
        IRequestHandler<SuspendDriverCommand, Response<DriverDto>>,
        IRequestHandler<ReinstateDriverCommand, Response<DriverDto>>,
        IRequestHandler<UpdateDriverLimitsCommand, Response<DriverDto>>,
        IRequestHandler<SettleCashCommand, Response<DriverDto>>,
        IRequestHandler<AssignDriverCommand, Response<Guid>>,
        IRequestHandler<UnassignOrderCommand, Response<bool>>,
        IRequestHandler<UnlockDeliveryCodeCommand, Response<bool>>,
        IRequestHandler<GetUnassignedOrdersQuery, Response<List<PendingOrderDto>>>,
        IRequestHandler<ConfirmReturnCommand, Response<ReturnDto>>
    {
        private readonly IDispatchService _dispatch;

        public OperationsHandlers(IDeliveryStore store, IResponseHandler respond, TimeProvider clock, IDispatchService dispatch)
            : base(store, respond, clock) => _dispatch = dispatch;

        public async Task<Response<List<DriverDto>>> Handle(GetFleetQuery r, CancellationToken ct)
        {
            var drivers = await Store.GetDriversAsync(r.Status, ct);
            var active = (await Store.GetActiveAssignmentsAsync(null, ct)).ToLookup(a => a.DriverId);
            return Respond.Success(drivers.Select(d => d.ToDto(active[d.Id].Count())).ToList());
        }

        public Task<Response<DriverDto>> Handle(SuspendDriverCommand r, CancellationToken ct) =>
            ChangeDriver(r.DriverId, async (driver, active) =>
            {
                driver.Suspend(r.Reason);
                var shift = await Store.GetOpenShiftAsync(driver.Id, ct);
                if (shift is not null) shift.EndedAt = Now;

                // Jobs whose goods are still in the store go back to the queue.
                // Jobs already picked up stay visible so operations can follow them up.
                foreach (var a in active.Where(a => a.Status <= AssignmentStatus.ArrivedAtStore))
                    Release(a, "Driver suspended");
            }, ct);

        public Task<Response<DriverDto>> Handle(ReinstateDriverCommand r, CancellationToken ct) =>
            ChangeDriver(r.DriverId, (driver, _) => { driver.Reinstate(); return Task.CompletedTask; }, ct);

        public Task<Response<DriverDto>> Handle(UpdateDriverLimitsCommand r, CancellationToken ct) =>
            ChangeDriver(r.DriverId, (driver, _) =>
            {
                driver.UpdateLimits(r.MaxActiveOrders, r.CashLimit);
                return Task.CompletedTask;
            }, ct);

        public Task<Response<DriverDto>> Handle(SettleCashCommand r, CancellationToken ct) =>
            ChangeDriver(r.DriverId, (driver, _) =>
            {
                driver.SettleCash(r.Amount);
                Store.Add(new CashEntry
                {
                    DriverId = driver.Id, Type = CashEntryType.Settlement, Amount = r.Amount,
                    RecordedBy = r.AdminId, CreatedAt = Now
                });
                return Task.CompletedTask;
            }, ct);

        public Task<Response<Guid>> Handle(AssignDriverCommand r, CancellationToken ct) => Guard(async () =>
        {
            var order = await Store.GetOrderAsync(r.OrderId, ct);
            if (order is null) return Respond.NotFound<Guid>("Order not found.");

            var assignment = await _dispatch.OfferAsync(order, r.DriverId, ct);
            return assignment is null
                ? Respond.BadRequest<Guid>("No eligible driver (offline, stale location, too far, full or over cash limit).")
                : Respond.Success(assignment.Id);
        });

        public Task<Response<bool>> Handle(UnassignOrderCommand r, CancellationToken ct) => Guard(async () =>
        {
            var current = (await Store.GetAssignmentsForOrderAsync(r.OrderId, ct)).FirstOrDefault(a => a.IsActive);
            if (current is null) return Respond.NotFound<bool>("No active assignment.");

            Release(current, r.Reason); // throws once the goods have left the store
            await Store.SaveChangesAsync(ct);
            return Respond.Success(true);
        });

        public Task<Response<bool>> Handle(UnlockDeliveryCodeCommand r, CancellationToken ct) => Guard(async () =>
        {
            var a = await Store.GetAssignmentAsync(r.AssignmentId, ct);
            if (a is null) return Respond.NotFound<bool>("Assignment not found.");
            a.ResetCodeAttempts();
            await Store.SaveChangesAsync(ct);
            return Respond.Success(true);
        });

        public async Task<Response<List<PendingOrderDto>>> Handle(GetUnassignedOrdersQuery r, CancellationToken ct)
        {
            var result = new List<PendingOrderDto>();
            foreach (var o in await Store.GetOrdersAwaitingDriverAsync(100, ct))
            {
                var attempts = await Store.GetAssignmentsForOrderAsync(o.Id, ct);
                result.Add(new PendingOrderDto(o.Id, o.CreatedAt, o.TotalPrice,
                    o.Items.Select(i => i.Inventory?.Store?.Name).FirstOrDefault(n => n is not null), attempts.Count));
            }
            return Respond.Success(result);
        }

        public Task<Response<ReturnDto>> Handle(ConfirmReturnCommand r, CancellationToken ct) => Guard(async () =>
        {
            var a = await Store.GetAssignmentAsync(r.AssignmentId, ct);
            if (a is null || (r.StoreId is not null && !a.Order.Items.Any(i => i.Inventory?.StoreId == r.StoreId)))
                return Respond.NotFound<ReturnDto>("Assignment not found.");

            a.ConfirmReturned(Now);
            var refund = OrderFulfillment.ReturnToStore(a.Order);
            await Store.SaveChangesAsync(ct);
            return Respond.Success(new ReturnDto(a.OrderId, refund));
        });

        private void Release(DeliveryAssignment a, string reason)
        {
            a.Cancel(Now, reason);
            if (a.Order.Status == OrderStatus.DELIVERY_ACCEPTED)
            {
                a.Order.ChangeStatus(OrderStatus.Ready_To_Ship);
                a.Order.DeliveryId = null;
            }
        }

        private Task<Response<DriverDto>> ChangeDriver(string driverId,
            Func<Delivery, List<DeliveryAssignment>, Task> change, CancellationToken ct) => Guard(async () =>
        {
            var driver = await Store.GetDriverAsync(driverId, ct);
            if (driver is null) return Respond.NotFound<DriverDto>("Driver not found.");

            var active = await Store.GetActiveAssignmentsAsync(driverId, ct);
            await change(driver, active);
            await Store.SaveChangesAsync(ct);
            return Respond.Success(driver.ToDto(active.Count(a => a.IsActive)));
        });
    }

    public class TrackingHandler : DeliveryHandlerBase, IRequestHandler<TrackOrderQuery, Response<TrackingDto>>
    {
        private const double AverageSpeedKmh = 25;
        private readonly DeliveryOptions _options;

        public TrackingHandler(IDeliveryStore store, IResponseHandler respond, TimeProvider clock, IOptions<DeliveryOptions> options)
            : base(store, respond, clock) => _options = options.Value;

        public async Task<Response<TrackingDto>> Handle(TrackOrderQuery r, CancellationToken ct)
        {
            var order = await Store.GetOrderAsync(r.OrderId, ct);
            if (order is null || order.ClientId != r.ClientId)
                return Respond.NotFound<TrackingDto>("Order not found.");

            var a = (await Store.GetAssignmentsForOrderAsync(order.Id, ct))
                .FirstOrDefault(x => x.IsActive && x.Status != AssignmentStatus.Offered);
            var driver = a is null ? null : await Store.GetDriverAsync(a.DriverId, ct);
            var onTheWay = a?.Status is AssignmentStatus.PickedUp or AssignmentStatus.ArrivedAtCustomer;

            // Straight-line estimate, so treat it as indicative only.
            int? eta = onTheWay && driver?.LastLatitude is not null
                ? (int)Math.Ceiling(GeoMath.DistanceKm(driver.LastLatitude.Value, driver.LastLongitude!.Value,
                    order.Address.Latitude, order.Address.Longitude) / AverageSpeedKmh * 60)
                : null;

            return Respond.Success(new TrackingDto(order.Id, order.Status.ToString(),
                driver?.User?.FirstName, driver?.User?.PhoneNumber,
                onTheWay ? driver?.LastLatitude : null, onTheWay ? driver?.LastLongitude : null,
                onTheWay ? driver?.LastLocationAt : null, eta,
                onTheWay ? DeliveryCode.Generate(a!.Id, _options.CodeSecret) : null));
        }
    }
}
