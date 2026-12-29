using MediatR;
using Microsoft.Extensions.Options;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Dispatch;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Deliveries
{
    public class DriverHandlers : DeliveryHandlerBase,
        IRequestHandler<SetShiftCommand, Response<DriverDto>>,
        IRequestHandler<UpdateLocationCommand, Response<bool>>,
        IRequestHandler<GetDriverProfileQuery, Response<DriverDto>>,
        IRequestHandler<GetMyAssignmentsQuery, Response<List<AssignmentDto>>>,
        IRequestHandler<GetEarningsQuery, Response<EarningsDto>>,
        IRequestHandler<DriverActionCommand, Response<AssignmentDto>>,
        IRequestHandler<CompleteDeliveryCommand, Response<AssignmentDto>>,
        IRequestHandler<FailDeliveryCommand, Response<AssignmentDto>>
    {
        private readonly DeliveryOptions _options;

        public DriverHandlers(IDeliveryStore store, IResponseHandler respond, TimeProvider clock, IOptions<DeliveryOptions> options)
            : base(store, respond, clock) => _options = options.Value;

        public Task<Response<DriverDto>> Handle(SetShiftCommand r, CancellationToken ct) => Guard(async () =>
        {
            var driver = await Store.GetDriverAsync(r.DriverId, ct);
            if (driver is null) return Respond.NotFound<DriverDto>("Driver not found.");

            var active = await Store.GetActiveAssignmentsAsync(r.DriverId, ct);
            var shift = await Store.GetOpenShiftAsync(r.DriverId, ct);

            switch (r.Status)
            {
                case DriverShiftStatus.Online:
                    driver.GoOnline();
                    if (shift is null) Store.Add(new DriverShift { DriverId = driver.Id, StartedAt = Now });
                    break;
                case DriverShiftStatus.OnBreak:
                    driver.TakeBreak();
                    break;
                case DriverShiftStatus.Offline:
                    driver.GoOffline(active.Count);
                    if (shift is not null) shift.EndedAt = Now;
                    break;
                default:
                    return Respond.BadRequest<DriverDto>("Unknown shift status.");
            }

            await Store.SaveChangesAsync(ct);
            return Respond.Success(driver.ToDto(active.Count));
        });

        public Task<Response<bool>> Handle(UpdateLocationCommand r, CancellationToken ct) => Guard(async () =>
        {
            var driver = await Store.GetDriverAsync(r.DriverId, ct);
            if (driver is null) return Respond.NotFound<bool>("Driver not found.");
            // Do not track people who are off duty.
            if (driver.ShiftStatus == DriverShiftStatus.Offline)
                return Respond.BadRequest<bool>("Go online before sending your location.");

            driver.UpdateLocation(r.Latitude, r.Longitude, Now);
            Store.Add(new DriverLocationPing { DriverId = driver.Id, Latitude = r.Latitude, Longitude = r.Longitude, RecordedAt = Now });
            await Store.SaveChangesAsync(ct);
            return Respond.Success(true);
        });

        public async Task<Response<DriverDto>> Handle(GetDriverProfileQuery r, CancellationToken ct)
        {
            var driver = await Store.GetDriverAsync(r.DriverId, ct);
            if (driver is null) return Respond.NotFound<DriverDto>("Driver not found.");
            var active = await Store.GetActiveAssignmentsAsync(r.DriverId, ct);
            return Respond.Success(driver.ToDto(active.Count));
        }

        public async Task<Response<List<AssignmentDto>>> Handle(GetMyAssignmentsQuery r, CancellationToken ct)
        {
            var mine = await Store.GetActiveAssignmentsAsync(r.DriverId, ct);
            return Respond.Success(mine
                .Where(a => a.Status != AssignmentStatus.Offered || a.OfferExpiresAt >= Now)
                .Select(a => a.ToDto()).ToList());
        }

        public async Task<Response<EarningsDto>> Handle(GetEarningsQuery r, CancellationToken ct)
        {
            if (r.ToUtc <= r.FromUtc || r.ToUtc - r.FromUtc > TimeSpan.FromDays(92))
                return Respond.BadRequest<EarningsDto>("Choose a range of at most 92 days.");

            var done = await Store.GetDeliveredAsync(r.DriverId, r.FromUtc, r.ToUtc, ct);
            return Respond.Success(new EarningsDto(done.Count, done.Sum(a => a.DriverEarning),
                done.Sum(a => a.CashToCollect), done.Sum(a => a.DistanceKm)));
        }

        public Task<Response<AssignmentDto>> Handle(DriverActionCommand r, CancellationToken ct) => Guard(async () =>
        {
            var a = await OwnAssignment(r.DriverId, r.AssignmentId, ct);
            if (a is null) return Respond.NotFound<AssignmentDto>("Assignment not found.");

            switch (r.Action)
            {
                case DriverAction.Accept:
                    if (a.Driver.IsSuspended || a.Driver.ShiftStatus != DriverShiftStatus.Online)
                        throw new DomainException("You must be online to accept orders.");
                    a.Accept(Now);
                    a.Order.ChangeStatus(OrderStatus.DELIVERY_ACCEPTED);
                    a.Order.DeliveryId = r.DriverId;
                    break;
                case DriverAction.Reject:
                    a.Reject(Now, r.Note);
                    break;
                case DriverAction.ArrivedAtStore:
                    var store = a.Order.Items.Select(i => i.Inventory?.Store).FirstOrDefault(s => s is not null);
                    if (store is not null) RequireNear(a.Driver, store.Latitude, store.Longitude, "the pharmacy");
                    a.ArriveAtStore(Now);
                    break;
                case DriverAction.PickedUp:
                    a.PickUp(Now);
                    a.Order.ChangeStatus(OrderStatus.Shipped);
                    break;
                case DriverAction.ArrivedAtCustomer:
                    RequireNear(a.Driver, a.Order.Address.Latitude, a.Order.Address.Longitude, "the customer");
                    a.ArriveAtCustomer(Now);
                    break;
                case DriverAction.Release:
                    if (a.Status == AssignmentStatus.Offered) throw new DomainException("Reject the offer instead.");
                    a.Cancel(Now, r.Note);
                    a.Order.ChangeStatus(OrderStatus.Ready_To_Ship);
                    a.Order.DeliveryId = null;
                    break;
                default:
                    throw new DomainException("Unknown action.");
            }

            await Store.SaveChangesAsync(ct);
            return Respond.Success(a.ToDto());
        });

        public Task<Response<AssignmentDto>> Handle(CompleteDeliveryCommand r, CancellationToken ct) => Guard(async () =>
        {
            var a = await OwnAssignment(r.DriverId, r.AssignmentId, ct);
            if (a is null) return Respond.NotFound<AssignmentDto>("Assignment not found.");
            if (a.Status != AssignmentStatus.ArrivedAtCustomer)
                throw new DomainException("Mark your arrival at the customer first.");
            if (a.IsCodeLocked)
                throw new DomainException("Too many wrong codes. Contact support to unlock this delivery.");

            if (!DeliveryCode.Verify(r.Code, a.Id, _options.CodeSecret))
            {
                a.RegisterWrongCode();
                await Store.SaveChangesAsync(ct); // the failed attempt must be remembered
                return Respond.BadRequest<AssignmentDto>("Wrong delivery code.");
            }

            if (r.CashCollected != a.CashToCollect)
                throw new DomainException($"Collect exactly {a.CashToCollect:0.00}.");

            a.Deliver(Now);
            OrderFulfillment.CompleteDelivery(a.Order);
            if (a.CashToCollect > 0)
            {
                a.Driver.AddCash(a.CashToCollect);
                Store.Add(new CashEntry
                {
                    DriverId = a.DriverId, AssignmentId = a.Id, Type = CashEntryType.Collected,
                    Amount = a.CashToCollect, CreatedAt = Now
                });
            }
            await Store.SaveChangesAsync(ct);
            return Respond.Success(a.ToDto());
        });

        public Task<Response<AssignmentDto>> Handle(FailDeliveryCommand r, CancellationToken ct) => Guard(async () =>
        {
            var a = await OwnAssignment(r.DriverId, r.AssignmentId, ct);
            if (a is null) return Respond.NotFound<AssignmentDto>("Assignment not found.");

            // The order stays Shipped until the pharmacy confirms it got the package back.
            a.Fail(Now, r.Reason, r.Note);
            await Store.SaveChangesAsync(ct);
            return Respond.Success(a.ToDto());
        });

        private async Task<DeliveryAssignment?> OwnAssignment(string driverId, Guid id, CancellationToken ct)
        {
            var a = await Store.GetAssignmentAsync(id, ct);
            return a?.DriverId == driverId ? a : null;
        }

        private void RequireNear(Delivery driver, double lat, double lng, string place)
        {
            if (driver.LastLatitude is null || driver.LastLongitude is null ||
                driver.LastLocationAt < Now.AddMinutes(-_options.LocationFreshnessMinutes))
                throw new DomainException("Your location is out of date.");

            if (GeoMath.DistanceKm(driver.LastLatitude.Value, driver.LastLongitude.Value, lat, lng) * 1000
                > _options.ArrivalRadiusMeters)
                throw new DomainException($"You are not close enough to {place}.");
        }
    }
}
