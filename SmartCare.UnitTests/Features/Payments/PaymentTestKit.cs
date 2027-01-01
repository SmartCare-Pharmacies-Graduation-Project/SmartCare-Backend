using System.Linq.Expressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartCare.Application.commens;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Payments.Services;
using SmartCare.Application.Handlers.ResponsesHandler;
using SmartCare.Application.IServices;
using SmartCare.Application.Options;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Payments;

namespace SmartCare.UnitTests.Features.Payments;

public sealed class TestClock : TimeProvider
{
    public DateTimeOffset Value = new(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Value;
    public DateTime Now => Value.UtcDateTime;
    public void Advance(TimeSpan by) => Value += by;
}

public sealed class FakePaymentStore : IPaymentStore
{
    public readonly Dictionary<Guid, Order> Orders = new();
    public readonly PaymentCustomer Customer = new("c1", "Mona", "Ali", "mona@example.com", "01112223334");
    public int Saves;
    public bool ConflictOnSave;

    public Task<Order?> GetOrderAsync(Guid id, CancellationToken ct) => Task.FromResult(Orders.GetValueOrDefault(id));
    public Task<PaymentCustomer?> GetCustomerAsync(string id, CancellationToken ct) => Task.FromResult<PaymentCustomer?>(Customer with { Id = id });   // every user exists, so tests must rely on the ownership check
    public Task<List<Payment>> GetByStatusAsync(PaymentStatus s, int max, CancellationToken ct) =>
        Task.FromResult(Orders.Values.Select(o => o.Payment).Where(p => p is not null && p.Status == s).Cast<Payment>().ToList());

    public void Add(Payment payment)
    {
        if (Orders.TryGetValue(payment.OrderId, out var order)) order.Payment = payment;   // what EF does on save
    }

    public Task SaveChangesAsync(CancellationToken ct)
    {
        if (ConflictOnSave) throw new ConcurrencyConflictException("conflict");
        Saves++;
        return Task.CompletedTask;
    }
}

public sealed class FakeGateway : IPaymentGateway
{
    public FakeGateway(PaymentMethod provider) => Provider = provider;

    public PaymentMethod Provider { get; }
    public PaymentChannel Channel => PaymentRouting.ChannelFor(Provider);

    public readonly List<PaymentSessionRequest> Created = new();
    public readonly List<string> Cancelled = new();
    public readonly List<RefundRequest> Refunds = new();
    public CancelOutcome CancelResult = CancelOutcome.Cancelled;
    public RefundResult RefundResult = RefundResult.Ok("re_1");
    public WebhookParseResult? NextWebhook;

    public Task<PaymentSession> CreateSessionAsync(PaymentSessionRequest request, CancellationToken ct)
    {
        Created.Add(request);
        var reference = Provider == PaymentMethod.Stripe ? $"pi_{Created.Count}" : request.Reference;
        return Task.FromResult(Describe(reference, $"secret_{Created.Count}"));
    }

    public PaymentSession Describe(string reference, string token) => Provider == PaymentMethod.Stripe
        ? new PaymentSession(Provider, Channel, reference, token, null, "pk_test_1")
        : new PaymentSession(Provider, Channel, reference, token, $"https://pay.example.com/?cs={token}", null);

    public Task<CancelOutcome> CancelSessionAsync(string reference, CancellationToken ct)
    {
        Cancelled.Add(reference);
        return Task.FromResult(CancelResult);
    }

    public WebhookParseResult ParseWebhook(WebhookRequest request) => NextWebhook ?? WebhookParseResult.Invalid("not set");

    public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct)
    {
        Refunds.Add(request);
        return Task.FromResult(RefundResult);
    }
}

public sealed class FakeGateways : IPaymentGatewayFactory
{
    public readonly FakeGateway Stripe = new(PaymentMethod.Stripe);
    public readonly FakeGateway Paymob = new(PaymentMethod.Paymob);
    public bool StripeEnabled = true, PaymobEnabled = true;

    public bool TryForProvider(PaymentMethod provider, out IPaymentGateway gateway)
    {
        gateway = provider == PaymentMethod.Stripe ? Stripe : Paymob;
        return provider switch { PaymentMethod.Stripe => StripeEnabled, PaymentMethod.Paymob => PaymobEnabled, _ => false };
    }

    public bool TryForChannel(PaymentChannel channel, out IPaymentGateway gateway) =>
        TryForProvider(PaymentRouting.ProviderFor(channel), out gateway);

    public IReadOnlyList<PaymentChannelInfo> Describe() => new List<PaymentChannelInfo>
    {
        new(PaymentChannel.Card, "Stripe", StripeEnabled), new(PaymentChannel.Wallet, "Paymob", PaymobEnabled),
        new(PaymentChannel.Cash, "Cash", true)
    };
}

public sealed class NoLock : ISqlLockManager, IAsyncDisposable
{
    public readonly List<string> Taken = new();

    public Task<IAsyncDisposable> AcquireLockAsync(string resource, string mode = "Exclusive", int timeoutMs = 10000)
    {
        Taken.Add(resource);
        return Task.FromResult<IAsyncDisposable>(this);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class RecordingJobs : IBackgroundJobService
{
    public readonly List<TimeSpan> Scheduled = new();
    public int Enqueued;

    public string Enqueue(Expression<Action> methodCall) { Enqueued++; return "1"; }
    public string Schedule(Expression<Action> methodCall, TimeSpan delay) { Scheduled.Add(delay); return "1"; }
    public string Enqueue(Expression<Func<Task>> methodCall) { Enqueued++; return "1"; }
    public string Schedule(Expression<Func<Task>> methodCall, TimeSpan delay) { Scheduled.Add(delay); return "1"; }
    public string Enqueue<TService>(Expression<Func<TService, Task>> methodCall) where TService : class { Enqueued++; return "1"; }
    public string Schedule<TService>(Expression<Func<TService, Task>> methodCall, TimeSpan delay) where TService : class { Scheduled.Add(delay); return "1"; }
}

public sealed class RecordingEvents : IEventPublisherService
{
    public readonly List<(Guid Order, string Status)> PaymentChanges = new();
    public Task PublishProductRemovedFromCart(Guid c, Guid p, int q, string u) => Task.CompletedTask;
    public Task PublishPaymentStatusChanged(Guid o, string c, string s, string m) { PaymentChanges.Add((o, s)); return Task.CompletedTask; }
    public Task PublishProductStockStatusChanged(Guid p, bool a) => Task.CompletedTask;
    public Task PublishOrderExpirationNotification(string u, Guid o) => Task.CompletedTask;
}

public sealed class RecordingAfterPayment : IPostPaymentEngine
{
    public readonly List<PaidOrder> Runs = new();
    public Task RunAsync(PaidOrder order, CancellationToken ct) { Runs.Add(order); return Task.CompletedTask; }
}

/// <summary>A pending online order worth 100 EGP, with 2 units reserved out of 10 in stock.</summary>
public sealed class PayScenario
{
    public readonly TestClock Clock = new();
    public readonly FakePaymentStore Store = new();
    public readonly FakeGateways Gateways = new();
    public readonly NoLock Locks = new();
    public readonly RecordingJobs Jobs = new();
    public readonly RecordingEvents Events = new();
    public readonly RecordingAfterPayment After = new();
    public readonly PaymentOptions Options = new() { Currency = "EGP", SessionMinutes = 30 };
    public readonly Inventory Inventory;
    public readonly Reservation Reservation;
    public Order Order;
    public readonly PaymentSessionService Sessions;
    public readonly PaymentSettlementService Settlement;

    public PayScenario(bool pickup = false)
    {
        var store = new Store("Main", "1 Nile St", 30f, 31f, "0100");
        Inventory = new Inventory { Id = Guid.NewGuid(), StoreId = store.Id, Store = store, StockQuantity = 10, ReservedQuantity = 2 };
        Reservation = new Reservation
        {
            Status = ReservationStatus.ReservedUntilPayment, QuantityReserved = 2, ExpiredAt = Clock.Now.AddMinutes(15)
        };

        Order = pickup ? PickUpOrder.Create("c1", 100m, store.Id) : OnlineOrder.Create("c1", 100m, Guid.NewGuid());
        Order.Id = Guid.NewGuid();
        Order.Items.Add(new OrderItem { Quantity = 2, ProductId = Guid.NewGuid(), Inventory = Inventory, Reservation = Reservation });
        Store.Orders[Order.Id] = Order;

        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Sessions = new PaymentSessionService(Store, Gateways, Locks, Jobs, new ResponseHandler(), options, Clock,
            NullLogger<PaymentSessionService>.Instance);
        Settlement = new PaymentSettlementService(Store, Gateways, After, Events, Locks, Clock,
            NullLogger<PaymentSettlementService>.Instance);
    }

    public Task<SmartCare.Application.Handlers.ResponseHandler.Response<SmartCare.Application.Features.Payments.PaymentSessionDto>> Start(
        PaymentChannel channel = PaymentChannel.Card, string client = "c1") =>
        Sessions.StartAsync(client, Order.Id, channel, default);

    public PaymentEvent Event(PaymentEventKind kind, string reference = "pi_1", string? tx = "txn-1", long? amount = null,
        string currency = "EGP", PaymentMethod provider = PaymentMethod.Stripe, string? failure = null) =>
        new(kind, provider, Order.Id, 1, reference, tx, amount ?? 10000, currency, failure);
}
