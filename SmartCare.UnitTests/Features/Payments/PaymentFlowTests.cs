using System.Net;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Checkout.Engines;
using SmartCare.Application.Features.Payments;
using SmartCare.Application.Features.Payments.Services;
using SmartCare.Application.Handlers.ResponsesHandler;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using Xunit;

namespace SmartCare.UnitTests.Features.Payments;

public class PaymentSessionTests
{
    [Fact]
    public async Task CardSession_GivesTheAppWhatStripeNeeds_AndHoldsTheStock()
    {
        var s = new PayScenario();

        var result = await s.Start(PaymentChannel.Card);

        Assert.True(result.Succeeded);
        Assert.Equal("secret_1", result.Data.ClientSecret);
        Assert.Equal("pk_test_1", result.Data.PublishableKey);
        Assert.Null(result.Data.CheckoutUrl);
        Assert.Equal(100m, result.Data.Amount);
        var payment = s.Order.Payment!;
        Assert.Equal(PaymentMethod.Stripe, payment.Method);
        Assert.Equal(1, payment.Version);
        Assert.Equal("pi_1", payment.ProviderReferenceId);
        Assert.True(s.Reservation.ExpiredAt >= s.Clock.Now.AddMinutes(32));        // pay time + grace
        Assert.Single(s.Jobs.Scheduled);
    }

    [Fact]
    public async Task WalletSession_SendsTheCustomerToTheCheckoutPage_NotTheSecret()
    {
        var s = new PayScenario();

        var result = await s.Start(PaymentChannel.Wallet);

        Assert.True(result.Succeeded);
        Assert.Null(result.Data.ClientSecret);
        Assert.Contains("https://pay.example.com/", result.Data.CheckoutUrl);
        Assert.Equal(PaymentMethod.Paymob, s.Order.Payment!.Method);
        Assert.Equal(PaymentReferenceFor(s, 1), s.Order.Payment.ProviderReferenceId);
    }

    private static string PaymentReferenceFor(PayScenario s, int attempt) => $"{s.Order.Id:N}-{attempt}";

    [Fact]
    public async Task TheRequest_CarriesTheRealCustomerAndOrderAmount()
    {
        var s = new PayScenario();

        await s.Start(PaymentChannel.Card);

        var request = s.Gateways.Stripe.Created.Single();
        Assert.Equal(10000L, request.AmountMinor);
        Assert.Equal("Mona", request.Customer.FirstName);
        Assert.Equal("EGP", request.Currency);
    }

    [Fact]
    public async Task Cash_IsNotASession()
    {
        var s = new PayScenario();

        var result = await s.Start(PaymentChannel.Cash);

        Assert.False(result.Succeeded);
        Assert.Equal(0, s.Gateways.Stripe.Created.Count);
    }

    [Fact]
    public async Task ADisabledGateway_IsReportedAsUnavailable()
    {
        var s = new PayScenario();
        s.Gateways.PaymobEnabled = false;

        var result = await s.Start(PaymentChannel.Wallet);

        Assert.False(result.Succeeded);
        Assert.Null(s.Order.Payment);
    }

    [Fact]
    public async Task SomeoneElsesOrder_LooksLikeItDoesNotExist()
    {
        var s = new PayScenario();

        var result = await s.Start(PaymentChannel.Card, client: "intruder");

        Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
        Assert.Equal(0, s.Gateways.Stripe.Created.Count);
        Assert.Equal(0, s.Gateways.Stripe.Cancelled.Count);
    }

    [Theory]
    [InlineData(OrderStatus.Expired)]
    [InlineData(OrderStatus.Confirmed)]
    public async Task OnlyAnOrderWaitingForPayment_CanBePaid(OrderStatus status)
    {
        var s = new PayScenario();
        s.Order.ChangeStatus(status);

        var result = await s.Start();

        Assert.False(result.Succeeded);
        Assert.Equal(0, s.Gateways.Stripe.Created.Count);
    }

    [Fact]
    public async Task AskingAgain_ResumesTheOpenSession()
    {
        var s = new PayScenario();
        var first = await s.Start();

        var second = await s.Start();

        Assert.Equal(first.Data.ClientSecret, second.Data.ClientSecret);
        Assert.Equal(1, s.Gateways.Stripe.Created.Count);
        Assert.Equal(0, s.Gateways.Stripe.Cancelled.Count);
    }

    [Fact]
    public async Task AChangedTotal_StartsANewAttempt_AndClosesTheOldSession()
    {
        var s = new PayScenario();
        await s.Start();
        s.Order.TotalPrice = 120m;

        var result = await s.Start();

        Assert.True(result.Succeeded);
        Assert.Equal(2, s.Order.Payment!.Version);
        Assert.Equal(new[] { "pi_1" }, s.Gateways.Stripe.Cancelled.ToArray());
        Assert.Equal(12000L, s.Gateways.Stripe.Created.Last().AmountMinor);
    }

    [Fact]
    public async Task AnExpiredPage_StartsANewAttempt()
    {
        var s = new PayScenario();
        await s.Start();
        s.Clock.Advance(TimeSpan.FromMinutes(31));

        await s.Start();

        Assert.Equal(2, s.Gateways.Stripe.Created.Count);
    }

    [Fact]
    public async Task SwitchingFromCardToWallet_ClosesTheCardSession()
    {
        var s = new PayScenario();
        await s.Start(PaymentChannel.Card);

        var result = await s.Start(PaymentChannel.Wallet);

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "pi_1" }, s.Gateways.Stripe.Cancelled.ToArray());
        Assert.Equal(PaymentMethod.Paymob, s.Order.Payment!.Method);
        Assert.Equal(2, s.Order.Payment.Version);
        Assert.Equal($"{s.Order.Id:N}-2", s.Gateways.Paymob.Created.Single().Reference);   // Paymob needs a never-used reference
    }

    [Fact]
    public async Task IfTheCardIsAlreadyBeingCharged_NoSecondSessionIsStarted()
    {
        var s = new PayScenario();
        await s.Start(PaymentChannel.Card);
        s.Gateways.Stripe.CancelResult = CancelOutcome.PaidOrProcessing;

        var result = await s.Start(PaymentChannel.Wallet);

        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Equal(0, s.Gateways.Paymob.Created.Count);
    }

    [Theory]
    [InlineData(PaymentStatus.Completed)]
    [InlineData(PaymentStatus.RefundRequired)]
    public async Task AnAlreadyPaidOrder_IsRefused(PaymentStatus status)
    {
        var s = new PayScenario();
        await s.Start();
        var payment = s.Order.Payment!;
        payment.Status = status;

        var result = await s.Start();

        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
    }

    [Fact]
    public async Task ALostRace_IsReportedAsConflict()
    {
        var s = new PayScenario();
        s.Store.ConflictOnSave = true;

        var result = await s.Start();

        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
    }

    [Fact]
    public async Task EverythingForOneOrder_HappensUnderOneLock()
    {
        var s = new PayScenario();

        await s.Start();

        Assert.Equal(new[] { $"Payment-{s.Order.Id}" }, s.Locks.Taken.ToArray());
    }

    [Fact]
    public async Task CancelOpenSession_ClosesTheGatewayAndThePayment()
    {
        var s = new PayScenario();
        await s.Start();

        var closed = await s.Sessions.CancelOpenSessionAsync(s.Order.Id, default);

        Assert.True(closed);
        Assert.Equal(PaymentStatus.Cancelled, s.Order.Payment!.Status);
        Assert.Equal(new[] { "pi_1" }, s.Gateways.Stripe.Cancelled.ToArray());
    }

    [Fact]
    public async Task CancelOpenSession_LeavesAPaymentThatIsBeingProcessed()
    {
        var s = new PayScenario();
        await s.Start();
        s.Gateways.Stripe.CancelResult = CancelOutcome.PaidOrProcessing;

        var closed = await s.Sessions.CancelOpenSessionAsync(s.Order.Id, default);

        Assert.False(closed);
        Assert.Equal(PaymentStatus.Pending, s.Order.Payment!.Status);
    }

    [Fact]
    public async Task CancelOpenSession_WithNoPayment_DoesNothing()
    {
        var s = new PayScenario();

        Assert.True(await s.Sessions.CancelOpenSessionAsync(s.Order.Id, default));
        Assert.Equal(0, s.Store.Saves);
    }
}

public class PaymentSettlementTests
{
    private static async Task<PayScenario> WithOpenCardSession(bool pickup = false)
    {
        var s = new PayScenario(pickup);
        await s.Start();
        return s;
    }

    [Fact]
    public async Task APayment_ConfirmsTheOrder_TakesTheStockAndRecordsTheTransaction()
    {
        var s = await WithOpenCardSession();

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(SettlementOutcome.Settled, outcome);
        Assert.Equal(OrderStatus.Confirmed, s.Order.Status);
        Assert.Equal(8, s.Inventory.StockQuantity);
        Assert.Equal(0, s.Inventory.ReservedQuantity);
        Assert.Equal(ReservationStatus.Completed, s.Reservation.Status);
        Assert.Equal(PaymentStatus.Completed, s.Order.Payment!.Status);
        Assert.Equal("txn-1", s.Order.Payment.ProviderTransactionId);
        Assert.Equal(1, s.After.Runs.Count);
        Assert.False(s.After.Runs[0].IsPickup);
    }

    [Fact]
    public async Task APickupOrder_WaitsForPickup()
    {
        var s = await WithOpenCardSession(pickup: true);

        await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(OrderStatus.WaitingForPickup, s.Order.Status);
        Assert.True(s.After.Runs.Single().IsPickup);
    }

    [Fact]
    public async Task TheSameNotificationTwice_ChangesNothingTheSecondTime()
    {
        var s = await WithOpenCardSession();
        await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);
        var saves = s.Store.Saves;

        var again = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(SettlementOutcome.AlreadySettled, again);
        Assert.Equal(8, s.Inventory.StockQuantity);
        Assert.Equal(saves, s.Store.Saves);
        Assert.Equal(1, s.After.Runs.Count);
    }

    [Fact]
    public async Task ADifferentAmount_IsRejected_AndNothingChanges()
    {
        var s = await WithOpenCardSession();

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded, amount: 9999), default);

        Assert.Equal(SettlementOutcome.Rejected, outcome);
        Assert.Equal(OrderStatus.Pending, s.Order.Status);
        Assert.Equal(PaymentStatus.Pending, s.Order.Payment!.Status);
        Assert.Equal(10, s.Inventory.StockQuantity);
    }

    [Fact]
    public async Task ADifferentCurrency_IsRejected()
    {
        var s = await WithOpenCardSession();

        Assert.Equal(SettlementOutcome.Rejected, await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded, currency: "USD"), default));
    }

    [Fact]
    public async Task ASuccessWithoutATransactionId_IsRejected()
    {
        var s = await WithOpenCardSession();

        Assert.Equal(SettlementOutcome.Rejected, await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded, tx: null), default));
    }

    [Fact]
    public async Task ANotificationForAnUnknownOrder_IsRejectedNotRetried()
    {
        var s = new PayScenario();
        var unknown = s.Event(PaymentEventKind.Succeeded) with { OrderId = Guid.NewGuid() };

        Assert.Equal(SettlementOutcome.Rejected, await s.Settlement.ApplyAsync(unknown, default));
    }

    [Fact]
    public async Task ALatePayment_ForAnExpiredOrder_IsRefundedAutomatically()
    {
        var s = await WithOpenCardSession();
        s.Order.ChangeStatus(OrderStatus.Expired);

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(SettlementOutcome.Refunded, outcome);
        Assert.Equal(PaymentStatus.Refunded, s.Order.Payment!.Status);
        Assert.Equal(OrderStatus.Expired, s.Order.Status);
        Assert.Equal(10, s.Inventory.StockQuantity);
        Assert.Equal("txn-1", s.Gateways.Stripe.Refunds.Single().TransactionId);
        Assert.Equal(0, s.After.Runs.Count);
    }

    [Fact]
    public async Task IfTheRefundFails_ThePaymentIsFlaggedForAPerson()
    {
        var s = await WithOpenCardSession();
        s.Order.ChangeStatus(OrderStatus.Expired);
        s.Gateways.Stripe.RefundResult = RefundResult.Failed("declined");

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(SettlementOutcome.RefundRequired, outcome);
        Assert.Equal(PaymentStatus.RefundRequired, s.Order.Payment!.Status);
        Assert.Equal("txn-1", s.Order.Payment.ProviderTransactionId);
    }

    [Fact]
    public async Task APaymentProviderWithoutRefunds_FlagsTheLatePaymentForAPerson()
    {
        var s = new PayScenario();
        await s.Start(PaymentChannel.Wallet);
        s.Order.ChangeStatus(OrderStatus.Expired);
        s.Gateways.Paymob.RefundResult = RefundResult.Failed("dashboard only");
        var reference = s.Order.Payment!.ProviderReferenceId;

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded, reference, "555", provider: PaymentMethod.Paymob), default);

        Assert.Equal(SettlementOutcome.RefundRequired, outcome);
        Assert.Equal(PaymentStatus.RefundRequired, s.Order.Payment.Status);
    }

    [Fact]
    public async Task APaymentForAnAbandonedSession_StillCountsWhileTheOrderIsOpen()
    {
        var s = await WithOpenCardSession();
        s.Order.Payment!.Cancel(s.Clock.Now);                   // the session was closed, but the customer paid anyway

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(SettlementOutcome.Settled, outcome);
        Assert.Equal(OrderStatus.Confirmed, s.Order.Status);
    }

    [Fact]
    public async Task AnOlderAttemptThatSucceeds_SettlesTheOrder_AndTheNewerOneIsRefundedIfItAlsoPays()
    {
        var s = await WithOpenCardSession();
        s.Order.TotalPrice = 100m;
        s.Clock.Advance(TimeSpan.FromMinutes(31));
        await s.Start();                                         // attempt 2: pi_2
        Assert.Equal("pi_2", s.Order.Payment!.ProviderReferenceId);

        var first = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded, "pi_1", "txn-1"), default);
        var second = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded, "pi_2", "txn-2"), default);

        Assert.Equal(SettlementOutcome.Settled, first);
        Assert.Equal(SettlementOutcome.Refunded, second);
        Assert.Equal("txn-2", s.Gateways.Stripe.Refunds.Single().TransactionId);
        Assert.Equal("txn-1", s.Order.Payment.ProviderTransactionId);        // the first payment stays the order's payment
        Assert.Equal(8, s.Inventory.StockQuantity);
    }

    [Fact]
    public async Task AFailedAttempt_KeepsTheOrderOpen_AndTellsTheCustomer()
    {
        var s = await WithOpenCardSession();

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Failed, failure: "card declined"), default);

        Assert.Equal(SettlementOutcome.AttemptFailed, outcome);
        Assert.Equal(OrderStatus.Pending, s.Order.Status);
        Assert.Equal(PaymentStatus.Pending, s.Order.Payment!.Status);
        Assert.Equal(1, s.Order.Payment.FailedAttempts);
        Assert.Equal("card declined", s.Order.Payment.FailureReason);
        Assert.Equal("failed", s.Events.PaymentChanges.Single().Status);
        Assert.Equal(2, s.Inventory.ReservedQuantity);                       // stock is still held
    }

    [Fact]
    public async Task ACustomerCanRetryAfterAFailure_AndThenPay()
    {
        var s = await WithOpenCardSession();
        await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Failed), default);

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        Assert.Equal(SettlementOutcome.Settled, outcome);
    }

    [Fact]
    public async Task AFailureOfAnOldSessionOrAPaidOrder_IsIgnored()
    {
        var s = await WithOpenCardSession();

        var stale = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Failed, reference: "pi_old"), default);
        await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);
        var afterPaid = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Failed), default);

        Assert.Equal(SettlementOutcome.Ignored, stale);
        Assert.Equal(SettlementOutcome.Ignored, afterPaid);
        Assert.Equal(PaymentStatus.Completed, s.Order.Payment!.Status);
    }

    [Fact]
    public async Task ACancelledSession_ClosesThePayment_OnlyWhenItIsTheCurrentSession()
    {
        var s = await WithOpenCardSession();

        var old = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Canceled, reference: "pi_old"), default);
        var current = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Canceled), default);

        Assert.Equal(SettlementOutcome.Ignored, old);
        Assert.Equal(SettlementOutcome.SessionCancelled, current);
        Assert.Equal(PaymentStatus.Cancelled, s.Order.Payment!.Status);
        Assert.Equal(OrderStatus.Pending, s.Order.Status);
    }

    [Fact]
    public async Task ARefundMadeInTheDashboard_IsRecorded()
    {
        var s = await WithOpenCardSession();
        await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Succeeded), default);

        var outcome = await s.Settlement.ApplyAsync(s.Event(PaymentEventKind.Refunded), default);

        Assert.Equal(SettlementOutcome.Refunded, outcome);
        Assert.Equal(PaymentStatus.Refunded, s.Order.Payment!.Status);
    }

    [Fact]
    public async Task IgnoredEvents_TakeNoLockAndTouchNothing()
    {
        var s = await WithOpenCardSession();
        var before = s.Locks.Taken.Count;

        var outcome = await s.Settlement.ApplyAsync(PaymentEvent.Ignored(PaymentMethod.Stripe), default);

        Assert.Equal(SettlementOutcome.Ignored, outcome);
        Assert.Equal(before, s.Locks.Taken.Count);
    }
}

public class PaymentHandlerTests
{
    private sealed class FixedSettlement : IPaymentSettlementService
    {
        public readonly List<PaymentEvent> Applied = new();
        public Task<SettlementOutcome> ApplyAsync(PaymentEvent evt, CancellationToken ct)
        {
            Applied.Add(evt);
            return Task.FromResult(SettlementOutcome.Settled);
        }
    }

    private static (PaymentHandlers Handlers, PayScenario Scenario, FixedSettlement Settlement) Create()
    {
        var s = new PayScenario();
        var settlement = new FixedSettlement();
        var handlers = new PaymentHandlers(s.Gateways, s.Sessions, settlement, s.Store, new ResponseHandler(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PaymentHandlers>.Instance);
        return (handlers, s, settlement);
    }

    private static WebhookRequest Request() => new("{}", new Dictionary<string, string>(), new Dictionary<string, string>());

    [Fact]
    public async Task AnAuthenticWebhook_IsAppliedAndAccepted()
    {
        var (handlers, s, settlement) = Create();
        s.Gateways.Stripe.NextWebhook = WebhookParseResult.Of(s.Event(PaymentEventKind.Succeeded));

        var outcome = await handlers.Handle(new ProcessPaymentWebhookCommand(PaymentMethod.Stripe, Request()), default);

        Assert.Equal(WebhookOutcome.Accepted, outcome);
        Assert.Single(settlement.Applied);
    }

    [Fact]
    public async Task AForgedWebhook_IsRejected_AndNothingIsApplied()
    {
        var (handlers, s, settlement) = Create();
        s.Gateways.Paymob.NextWebhook = WebhookParseResult.Invalid("bad signature");

        var outcome = await handlers.Handle(new ProcessPaymentWebhookCommand(PaymentMethod.Paymob, Request()), default);

        Assert.Equal(WebhookOutcome.Rejected, outcome);
        Assert.Equal(0, settlement.Applied.Count);
    }

    [Fact]
    public async Task AWebhookForADisabledGateway_IsReported()
    {
        var (handlers, s, _) = Create();
        s.Gateways.PaymobEnabled = false;

        Assert.Equal(WebhookOutcome.ProviderUnavailable,
            await handlers.Handle(new ProcessPaymentWebhookCommand(PaymentMethod.Paymob, Request()), default));
    }

    [Fact]
    public async Task Status_IsOnlyVisibleToTheOwner()
    {
        var (handlers, s, _) = Create();
        await s.Start();

        var mine = await handlers.Handle(new GetPaymentStatusQuery("c1", s.Order.Id), default);
        var other = await handlers.Handle(new GetPaymentStatusQuery("c2", s.Order.Id), default);

        Assert.Equal("Pending", mine.Data.PaymentStatus);
        Assert.Equal("Card", mine.Data.Channel);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task Status_BeforeAnyPayment_HasNoPaymentStatus()
    {
        var (handlers, s, _) = Create();

        var result = await handlers.Handle(new GetPaymentStatusQuery("c1", s.Order.Id), default);

        Assert.Null(result.Data.PaymentStatus);
        Assert.Equal(100m, result.Data.Amount);
    }

    [Fact]
    public async Task Methods_ListEveryChannelWithItsAvailability()
    {
        var (handlers, s, _) = Create();
        s.Gateways.PaymobEnabled = false;

        var result = await handlers.Handle(new GetPaymentMethodsQuery(), default);

        Assert.Equal(3, result.Data.Count);
        Assert.False(result.Data.Single(m => m.Channel == "Wallet").Available);
        Assert.True(result.Data.Single(m => m.Channel == "Cash").Available);
    }

    [Fact]
    public async Task RefundRequiredList_ShowsOnlyThoseThatNeedAPerson()
    {
        var (handlers, s, _) = Create();
        await s.Start();
        s.Order.Payment!.Status = PaymentStatus.RefundRequired;

        var result = await handlers.Handle(new GetRefundRequiredPaymentsQuery(), default);

        Assert.Equal(s.Order.Id, result.Data.Single().OrderId);
    }
}

public class OrderExpirationWithPaymentsTests
{
    private sealed class OneOrderStore : ICheckoutStore
    {
        public readonly Order Order;
        public int Saves;
        public OneOrderStore(Order order) => Order = order;
        public Task<Client?> GetClientAsync(string id, CancellationToken ct) => Task.FromResult<Client?>(null);
        public Task<Cart?> GetCartAsync(Guid id, CancellationToken ct) => Task.FromResult<Cart?>(null);
        public Task<Address?> GetAddressAsync(Guid id, CancellationToken ct) => Task.FromResult<Address?>(null);
        public Task<List<SmartCare.Domain.Ordering.StockRecord>> GetStockAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => Task.FromResult(new List<SmartCare.Domain.Ordering.StockRecord>());
        public Task<List<Inventory>> GetInventoriesForUpdateAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => Task.FromResult(new List<Inventory>());
        public Task<List<Order>> GetByCheckoutAsync(string c, Guid id, CancellationToken ct) => Task.FromResult(new List<Order>());
        public Task<Order?> GetOrderForExpiryAsync(Guid id, CancellationToken ct) => Task.FromResult<Order?>(Order);
        public void Add(object entity) { }
        public Task SaveChangesAsync(CancellationToken ct) { Saves++; return Task.CompletedTask; }
    }

    private sealed class RecordingSessions : IPaymentSessionService
    {
        public readonly List<Guid> Closed = new();
        public Task<SmartCare.Application.Handlers.ResponseHandler.Response<PaymentSessionDto>> StartAsync(string c, Guid o, PaymentChannel ch, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> CancelOpenSessionAsync(Guid orderId, CancellationToken ct) { Closed.Add(orderId); return Task.FromResult(true); }
    }

    private sealed class SilentEvents : SmartCare.Application.IServices.IEventPublisherService
    {
        public Task PublishProductRemovedFromCart(Guid c, Guid p, int q, string u) => Task.CompletedTask;
        public Task PublishPaymentStatusChanged(Guid o, string c, string s, string m) => Task.CompletedTask;
        public Task PublishProductStockStatusChanged(Guid p, bool a) => Task.CompletedTask;
        public Task PublishOrderExpirationNotification(string u, Guid o) => Task.CompletedTask;
    }

    private static (OrderExpirationJob Job, PayScenario Scenario, RecordingSessions Sessions) Create()
    {
        var s = new PayScenario();
        var sessions = new RecordingSessions();
        return (new OrderExpirationJob(new OneOrderStore(s.Order), new SilentEvents(), sessions, s.Clock), s, sessions);
    }

    [Fact]
    public async Task AnUnpaidOrder_Expires_ReleasesStockAndClosesItsPaymentPage()
    {
        var (job, s, sessions) = Create();
        s.Clock.Advance(TimeSpan.FromMinutes(20));                 // past the checkout hold of 15 minutes

        await job.ExpireAsync(s.Order.Id);

        Assert.Equal(OrderStatus.Expired, s.Order.Status);
        Assert.Equal(0, s.Inventory.ReservedQuantity);
        Assert.Equal(s.Order.Id, sessions.Closed.Single());
    }

    [Fact]
    public async Task AnEarlyJob_DoesNothing_WhileACustomerIsStillPaying()
    {
        var (job, s, sessions) = Create();
        s.Reservation.ExpiredAt = s.Clock.Now.AddMinutes(30);     // a payment page extended the hold
        s.Clock.Advance(TimeSpan.FromMinutes(16));

        await job.ExpireAsync(s.Order.Id);

        Assert.Equal(OrderStatus.Pending, s.Order.Status);
        Assert.Equal(2, s.Inventory.ReservedQuantity);
        Assert.Equal(0, sessions.Closed.Count);
    }

    [Fact]
    public async Task APaidOrder_IsNeverExpired()
    {
        var (job, s, sessions) = Create();
        s.Order.ChangeStatus(OrderStatus.Confirmed);
        s.Clock.Advance(TimeSpan.FromHours(1));

        await job.ExpireAsync(s.Order.Id);

        Assert.Equal(OrderStatus.Confirmed, s.Order.Status);
        Assert.Equal(0, sessions.Closed.Count);
    }
}
