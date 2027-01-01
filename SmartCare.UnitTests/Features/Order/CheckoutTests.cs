using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SmartCare.Application.commens;
using SmartCare.Application.ExternalServiceInterfaces;
using SmartCare.Application.Features.Checkout;
using SmartCare.Application.Features.Checkout.Engines;
using SmartCare.Application.Handlers.ResponsesHandler;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Ordering;
using Xunit;

namespace SmartCare.UnitTests.Features.Checkout;

public class StoreSelectionEngineTests
{
    private static readonly GeoPoint Home = new(30.00, 31.00);
    private static readonly OrderingOptions Options = new();
    private static readonly Guid P1 = Guid.NewGuid(), P2 = Guid.NewGuid();
    private static readonly Dictionary<Guid, int> Basket = new() { [P1] = 1, [P2] = 2 };

    private static StoreRef At(string name, double latitude) => new(Guid.NewGuid(), name, latitude, 31.00);
    private static StockRecord Has(StoreRef store, Guid product, int quantity = 5) =>
        new(Guid.NewGuid(), product, "p", quantity, store);

    [Fact]
    public void OneNearbyStoreWithEverything_GivesASingleDelivery()
    {
        var near = At("near", 30.01);
        var far = At("far", 30.10);

        var plans = StoreSelectionEngine.ForDelivery(Basket,
            new[] { Has(far, P1), Has(far, P2), Has(near, P1), Has(near, P2) }, Home, Options);

        var plan = Assert.Single(plans);
        Assert.Equal(FulfillmentType.Delivery, plan.Type);
        Assert.Equal(near.Id, plan.Parcels[0].Store.Id);
    }

    [Fact]
    public void ScatteredItems_OfferSplitAndPartial()
    {
        var a = At("a", 30.01);
        var b = At("b", 30.02);

        var plans = StoreSelectionEngine.ForDelivery(Basket, new[] { Has(a, P1), Has(b, P2) }, Home, Options);

        Assert.Equal(new[] { FulfillmentType.SplitDelivery, FulfillmentType.PartialDelivery },
            plans.Select(p => p.Type).ToArray());
        Assert.Equal(2, plans[0].Parcels.Count);
        Assert.Equal(new[] { P2 }, plans[1].MissingProductIds.ToArray());
    }

    [Fact]
    public void AStoreInAnotherGovernorate_IsNeverUsedForDelivery()
    {
        var near = At("cairo", 30.01);
        var aswan = At("aswan", 24.09);

        var plans = StoreSelectionEngine.ForDelivery(Basket, new[] { Has(near, P1), Has(aswan, P2) }, Home, Options);

        var plan = Assert.Single(plans);
        Assert.Equal(FulfillmentType.PartialDelivery, plan.Type);
        Assert.DoesNotContain(plan.Parcels, p => p.Store.Id == aswan.Id);
    }

    [Fact]
    public void Pickup_ListsFullStoresNearestFirst_AtAnyDistance()
    {
        var far = At("far", 24.09);
        var nearer = At("nearer", 29.00);

        var plans = StoreSelectionEngine.ForPickup(Basket,
            new[] { Has(far, P1), Has(far, P2), Has(nearer, P1), Has(nearer, P2) }, Home, Options);

        Assert.Equal(new[] { nearer.Id, far.Id }, plans.Select(p => p.Parcels[0].Store.Id).ToArray());
    }

    [Fact]
    public void ALineIsNeverCutBetweenStores()
    {
        var a = At("a", 30.01);
        var b = At("b", 30.02);

        var plans = StoreSelectionEngine.ForDelivery(new Dictionary<Guid, int> { [P2] = 2 },
            new[] { Has(a, P2, 1), Has(b, P2, 1) }, Home, Options);

        Assert.Equal(0, plans.Count);
    }
}

public class PlaceOrderTests
{
    private sealed class FakeStore : ICheckoutStore
    {
        public readonly Client Client = new() { Id = "c1", User = new ApplictionUser { FirstName = "Mona" } };
        public readonly Cart Cart = new() { Id = Guid.NewGuid(), ClientId = "c1" };
        public readonly Address Address = new() { Id = Guid.NewGuid(), ClientId = "c1", Latitude = 30.00f, Longitude = 31.00f };
        public readonly List<Inventory> Inventories = new();
        public readonly List<Order> Orders = new();
        public int Saves;

        public Inventory Stock(Guid product, double latitude, int quantity = 5)
        {
            var store = new Store("s" + latitude, "a", (float)latitude, 31.00f, "1");
            var row = new Inventory { Id = Guid.NewGuid(), ProductId = product, Store = store, StoreId = store.Id, StockQuantity = quantity };
            Inventories.Add(row);
            return row;
        }

        public Task<Client?> GetClientAsync(string id, CancellationToken ct) => Task.FromResult(id == "c1" ? Client : null);
        public Task<Cart?> GetCartAsync(Guid id, CancellationToken ct) => Task.FromResult(id == Cart.Id ? Cart : null);
        public Task<Address?> GetAddressAsync(Guid id, CancellationToken ct) => Task.FromResult(id == Address.Id ? Address : null);
        public Task<List<StockRecord>> GetStockAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            Task.FromResult(Inventories.Where(i => ids.Contains(i.ProductId)).Select(i => new StockRecord(i.Id, i.ProductId, "p",
                i.AvailableStock, new StoreRef(i.Store.Id, i.Store.Name, i.Store.Latitude, i.Store.Longitude))).ToList());
        public Task<List<Inventory>> GetInventoriesForUpdateAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
            Task.FromResult(Inventories.Where(i => ids.Contains(i.Id)).ToList());
        public Task<List<Order>> GetByCheckoutAsync(string c, Guid id, CancellationToken ct) =>
            Task.FromResult(Orders.Where(o => o.ClientId == c && o.CheckoutId == id).ToList());
        public Task<Order?> GetOrderForExpiryAsync(Guid id, CancellationToken ct) => Task.FromResult(Orders.FirstOrDefault(o => o.Id == id));
        public void Add(object entity) { if (entity is Order order) Orders.Add(order); }
        public Task SaveChangesAsync(CancellationToken ct) { Saves++; return Task.CompletedTask; }
    }

    private sealed class NoLock : ISqlLockManager, IAsyncDisposable
    {
        public Task<IAsyncDisposable> AcquireLockAsync(string r, string mode = "Exclusive", int timeoutMs = 10000) =>
            Task.FromResult<IAsyncDisposable>(this);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FlatFee : IMapService
    {
        public Task<(double lat, double lng)?> GeocodeAsync(string a) => Task.FromResult<(double lat, double lng)?>(null);
        public float CalculateDistanceKm(float a, float b, float c, float d) => 0;
        public decimal GetDeliveryFee(double km) => 10m;
    }

    private sealed class NoSideEffects : IPostOrderEngine
    {
        public Task RunAsync(Basket b, IReadOnlyList<CreatedOrder> o, Address? a, CancellationToken ct) => Task.CompletedTask;
    }

    private static readonly Guid P1 = Guid.NewGuid(), P2 = Guid.NewGuid();
    private readonly FakeStore _store = new();
    private readonly PlaceOrderHandler _handler;

    public PlaceOrderTests()
    {
        _store.Cart.Items.Add(new CartItem { ProductId = P1, Quantity = 1, UnitPrice = 50m });
        _store.Cart.Items.Add(new CartItem { ProductId = P2, Quantity = 2, UnitPrice = 20m });
        var configuration = new ConfigurationBuilder().Build();
        var locks = new NoLock();
        _handler = new PlaceOrderHandler(_store, new BasketEngine(_store),
            new QuoteEngine(_store, new FlatFee(), Options.Create(new OrderingOptions())),
            new ReservationEngine(_store, locks, TimeProvider.System, configuration),
            new NoSideEffects(), locks, new ResponseHandler());
    }

    private PlaceOrderCommand Command(FulfillmentType type, decimal total, Guid? checkout = null) =>
        new("c1", checkout ?? Guid.NewGuid(), _store.Cart.Id, type, _store.Address.Id, null, total);

    [Fact]
    public async Task SplitBasket_CreatesOneOrderPerStore_WithItsOwnFee()
    {
        var first = _store.Stock(P1, 30.01);
        var second = _store.Stock(P2, 30.02);

        var result = await _handler.Handle(Command(FulfillmentType.SplitDelivery, 110m), default);

        Assert.True(result.Succeeded);
        Assert.Equal(2, _store.Orders.Count);
        Assert.Equal(1, _store.Orders.Select(o => o.CheckoutId).Distinct().Count());
        Assert.Equal(1, first.ReservedQuantity);
        Assert.Equal(2, second.ReservedQuantity);
        Assert.Equal(1, _store.Saves);
    }

    [Fact]
    public async Task SameCheckoutTwice_DoesNotCreateOrReserveAgain()
    {
        var row = _store.Stock(P1, 30.01);
        _store.Stock(P2, 30.02);
        var checkout = Guid.NewGuid();

        await _handler.Handle(Command(FulfillmentType.SplitDelivery, 110m, checkout), default);
        var again = await _handler.Handle(Command(FulfillmentType.SplitDelivery, 110m, checkout), default);

        Assert.True(again.Succeeded);
        Assert.Equal(2, _store.Orders.Count);
        Assert.Equal(1, row.ReservedQuantity);
    }

    [Fact]
    public async Task ChangedPrice_IsRefusedAndNothingIsReserved()
    {
        var row = _store.Stock(P1, 30.01);
        _store.Stock(P2, 30.02);

        var result = await _handler.Handle(Command(FulfillmentType.SplitDelivery, 99m), default);

        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Equal(0, _store.Orders.Count);
        Assert.Equal(0, row.ReservedQuantity);
    }

    [Fact]
    public async Task SomeoneElsesAddress_IsRejected()
    {
        _store.Stock(P1, 30.01);
        _store.Address.ClientId = "other";

        var result = await _handler.Handle(Command(FulfillmentType.Delivery, 100m), default);

        Assert.False(result.Succeeded);
        Assert.Equal(0, _store.Orders.Count);
    }

    [Fact]
    public async Task UnpaidOrder_ExpiresAndReleasesStock()
    {
        var row = new Inventory { StockQuantity = 5, ReservedQuantity = 2 };
        var order = OnlineOrder.Create("c1", 1m, Guid.NewGuid());
        order.Items.Add(new OrderItem
        {
            Inventory = row,
            Reservation = new Reservation { QuantityReserved = 2, Status = ReservationStatus.ReservedUntilPayment }
        });
        _store.Orders.Add(order);
        var job = new OrderExpirationJob(_store, new SilentEvents(), new NoSessions(), TimeProvider.System);

        await job.ExpireAsync(order.Id);
        await job.ExpireAsync(order.Id);

        Assert.Equal(OrderStatus.Expired, order.Status);
        Assert.Equal(0, row.ReservedQuantity);
        Assert.Equal(1, _store.Saves);
    }

    private sealed class NoSessions : SmartCare.Application.Features.Payments.Services.IPaymentSessionService
    {
        public Task<SmartCare.Application.Handlers.ResponseHandler.Response<SmartCare.Application.Features.Payments.PaymentSessionDto>> StartAsync(string c, Guid o, PaymentChannel ch, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> CancelOpenSessionAsync(Guid orderId, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class SilentEvents : Application.IServices.IEventPublisherService
    {
        public Task PublishProductRemovedFromCart(Guid c, Guid p, int q, string u) => Task.CompletedTask;
        public Task PublishPaymentStatusChanged(Guid o, string c, string s, string m) => Task.CompletedTask;
        public Task PublishProductStockStatusChanged(Guid p, bool a) => Task.CompletedTask;
        public Task PublishOrderExpirationNotification(string u, Guid o) => Task.CompletedTask;
    }
}
