using Microsoft.Extensions.Options;
using SmartCare.Application.Features.Deliveries;
using SmartCare.Application.Handlers.ResponsesHandler;
using SmartCare.Domain.Dispatch;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;

namespace SmartCare.UnitTests.Features.Deliveries;

public sealed class FixedClock : TimeProvider
{
    public DateTimeOffset Value = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Value;
    public DateTime Now => Value.UtcDateTime;
    public void Advance(TimeSpan by) => Value += by;
}

public sealed class FakeDeliveryStore : IDeliveryStore
{
    public readonly List<Delivery> Drivers = new();
    public readonly List<OnlineOrder> Orders = new();
    public readonly List<DeliveryAssignment> Assignments = new();
    public readonly List<CashEntry> Cash = new();
    public readonly List<DriverShift> Shifts = new();
    public int Saves;
    public bool ConflictOnSave;

    public Task<Delivery?> GetDriverAsync(string id, CancellationToken ct) => Task.FromResult(Drivers.FirstOrDefault(d => d.Id == id));
    public Task<List<Delivery>> GetDriversAsync(DriverShiftStatus? s, CancellationToken ct) =>
        Task.FromResult(Drivers.Where(d => s == null || d.ShiftStatus == s).ToList());
    public Task<DeliveryAssignment?> GetAssignmentAsync(Guid id, CancellationToken ct) => Task.FromResult(Assignments.FirstOrDefault(a => a.Id == id));
    public Task<List<DeliveryAssignment>> GetActiveAssignmentsAsync(string? driverId, CancellationToken ct) =>
        Task.FromResult(Assignments.Where(a => a.IsActive && (driverId == null || a.DriverId == driverId)).ToList());
    public Task<List<DeliveryAssignment>> GetAssignmentsForOrderAsync(Guid orderId, CancellationToken ct) =>
        Task.FromResult(Assignments.Where(a => a.OrderId == orderId).ToList());
    public Task<List<DeliveryAssignment>> GetDeliveredAsync(string id, DateTime from, DateTime to, CancellationToken ct) =>
        Task.FromResult(Assignments.Where(a => a.DriverId == id && a.Status == AssignmentStatus.Delivered
                                               && a.ClosedAt >= from && a.ClosedAt < to).ToList());
    public Task<OnlineOrder?> GetOrderAsync(Guid id, CancellationToken ct) => Task.FromResult(Orders.FirstOrDefault(o => o.Id == id));
    public Task<List<OnlineOrder>> GetOrdersAwaitingDriverAsync(int max, CancellationToken ct) =>
        Task.FromResult(Orders.Where(o => o.Status == OrderStatus.Ready_To_Ship
                                          && !Assignments.Any(a => a.OrderId == o.Id && a.IsActive)).Take(max).ToList());
    public Task<DriverShift?> GetOpenShiftAsync(string id, CancellationToken ct) =>
        Task.FromResult(Shifts.FirstOrDefault(s => s.DriverId == id && s.EndedAt == null));

    public void Add(object entity)
    {
        switch (entity)
        {
            case DeliveryAssignment a: Assignments.Add(a); break;
            case CashEntry c: Cash.Add(c); break;
            case DriverShift s: Shifts.Add(s); break;
            case DriverLocationPing: break;
            default: throw new NotSupportedException(entity.GetType().Name);
        }
    }

    public Task SaveChangesAsync(CancellationToken ct)
    {
        if (ConflictOnSave) throw new ConcurrencyConflictException("conflict");
        Saves++;
        return Task.CompletedTask;
    }
}

/// <summary>One online, nearby driver and one cash order that is ready to ship.</summary>
public sealed class Scenario
{
    public const string Secret = "unit-test-secret-that-is-long-enough-123456";
    public const double StoreLat = 30.05, StoreLng = 31.25, HomeLat = 30.07, HomeLng = 31.27;

    public readonly FixedClock Clock = new();
    public readonly FakeDeliveryStore Store = new();
    public readonly DeliveryOptions Options = new() { CodeSecret = Secret };
    public readonly Delivery Driver;
    public readonly OnlineOrder Order;
    public readonly Inventory Inventory;
    public readonly DispatchService Dispatch;
    public readonly DriverHandlers DriverApi;
    public readonly OperationsHandlers Ops;
    public readonly TrackingHandler Tracking;

    public Scenario()
    {
        Driver = AddDriver("d1", StoreLat, StoreLng);

        var pharmacy = new Store("Main", "1 Nile St", (float)StoreLat, (float)StoreLng, "0100");
        Inventory = new Inventory { Id = Guid.NewGuid(), StoreId = pharmacy.Id, Store = pharmacy, StockQuantity = 10, ReservedQuantity = 2 };
        Order = OnlineOrder.Create("client-1", 100m, Guid.NewGuid());
        Order.Id = Guid.NewGuid();
        Order.Address = new Address { Latitude = (float)HomeLat, Longitude = (float)HomeLng, AddressLine = "Home" };
        Order.Client = new Client { Id = "client-1", User = new ApplictionUser { FirstName = "Mona", PhoneNumber = "0111" } };
        Order.Items.Add(new OrderItem { Quantity = 2, Inventory = Inventory, Reservation = new Reservation() });
        Order.ChangeStatus(OrderStatus.Confirmed);
        Order.ChangeStatus(OrderStatus.Ready_To_Ship);
        Store.Orders.Add(Order);

        var options = Microsoft.Extensions.Options.Options.Create(Options);
        var respond = new ResponseHandler();
        Dispatch = new DispatchService(Store, options, Clock);
        DriverApi = new DriverHandlers(Store, respond, Clock, options);
        Ops = new OperationsHandlers(Store, respond, Clock, Dispatch);
        Tracking = new TrackingHandler(Store, respond, Clock, options);
    }

    public Delivery AddDriver(string id, double lat, double lng)
    {
        var driver = new Delivery { Id = id, User = new ApplictionUser { Id = id, FirstName = id } };
        driver.GoOnline();
        driver.UpdateLocation(lat, lng, Clock.Now);
        Store.Drivers.Add(driver);
        return driver;
    }

    public async Task<DeliveryAssignment> Offer()
    {
        await Dispatch.RunAsync();
        return Store.Assignments.Last();
    }

    public Task<Application.Handlers.ResponseHandler.Response<AssignmentDto>> Act(DeliveryAssignment a, DriverAction action, string driverId = "d1") =>
        DriverApi.Handle(new DriverActionCommand(driverId, a.Id, action), default);

    public async Task<DeliveryAssignment> DriveToCustomer()
    {
        var a = await Offer();
        foreach (var action in new[] { DriverAction.Accept, DriverAction.ArrivedAtStore, DriverAction.PickedUp })
            if (!(await Act(a, action)).Succeeded) throw new InvalidOperationException(action.ToString());
        Driver.UpdateLocation(HomeLat, HomeLng, Clock.Now);
        if (!(await Act(a, DriverAction.ArrivedAtCustomer)).Succeeded) throw new InvalidOperationException("arrive");
        return a;
    }
}
