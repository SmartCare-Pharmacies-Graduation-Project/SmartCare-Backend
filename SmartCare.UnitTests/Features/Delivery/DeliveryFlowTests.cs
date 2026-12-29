using System.Net;
using SmartCare.Application.Features.Deliveries;
using SmartCare.Domain.Dispatch;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using Xunit;

namespace SmartCare.UnitTests.Features.Deliveries;

public class DeliveryFlowTests
{
    private static string CodeFor(DeliveryAssignment a) => DeliveryCode.Generate(a.Id, Scenario.Secret);
    private static Task<Application.Handlers.ResponseHandler.Response<AssignmentDto>> Complete(Scenario s, DeliveryAssignment a, string code, decimal cash) =>
        s.DriverApi.Handle(new CompleteDeliveryCommand("d1", a.Id, code, cash), default);

    [Fact]
    public async Task CashOrder_HappyPath_DeductsStockAndTracksCash()
    {
        var s = new Scenario();
        var a = await s.DriveToCustomer();
        Assert.Equal(OrderStatus.Shipped, s.Order.Status);

        var result = await Complete(s, a, CodeFor(a), 100m);

        Assert.True(result.Succeeded);
        Assert.Equal(OrderStatus.Completed, s.Order.Status);
        Assert.Equal(8, s.Inventory.StockQuantity);
        Assert.Equal(0, s.Inventory.ReservedQuantity);
        Assert.Equal(100m, s.Driver.CashInHand);
        Assert.Single(s.Store.Cash);
    }

    [Fact]
    public async Task PrepaidOrder_DoesNotDeductStockTwice()
    {
        var s = new Scenario();
        var payment = new Payment(s.Order.Id, 100m, PaymentMethod.Stripe, "ref", "token");
        payment.MarkCompleted();
        s.Order.Payment = payment;
        s.Inventory.StockQuantity = 8;     // already finalised by the payment webhook
        s.Inventory.ReservedQuantity = 0;
        var a = await s.DriveToCustomer();

        var result = await Complete(s, a, CodeFor(a), 0m);

        Assert.True(result.Succeeded);
        Assert.Equal(8, s.Inventory.StockQuantity);
        Assert.Equal(0m, s.Driver.CashInHand);
    }

    [Fact]
    public async Task WrongCode_LocksAfterFiveAttempts_AndOperationsCanUnlock()
    {
        var s = new Scenario();
        var a = await s.DriveToCustomer();
        var wrong = CodeFor(a) == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++) Assert.False((await Complete(s, a, wrong, 100m)).Succeeded);
        Assert.False((await Complete(s, a, CodeFor(a), 100m)).Succeeded);
        Assert.Equal(OrderStatus.Shipped, s.Order.Status);

        await s.Ops.Handle(new UnlockDeliveryCodeCommand(a.Id), default);
        Assert.True((await Complete(s, a, CodeFor(a), 100m)).Succeeded);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(101)]
    public async Task Complete_RejectsWrongCashAmount(int cash)
    {
        var s = new Scenario();
        var a = await s.DriveToCustomer();

        var result = await Complete(s, a, CodeFor(a), cash);

        Assert.False(result.Succeeded);
        Assert.Equal(AssignmentStatus.ArrivedAtCustomer, a.Status);
        Assert.Equal(10, s.Inventory.StockQuantity);
    }

    [Fact]
    public async Task AnotherDriver_CannotTouchTheAssignment()
    {
        var s = new Scenario();
        var a = await s.Offer();

        var result = await s.Act(a, DriverAction.Accept, "intruder");

        Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
        Assert.Equal(AssignmentStatus.Offered, a.Status);
    }

    [Fact]
    public async Task Offer_HidesCustomerDetailsUntilAccepted()
    {
        var s = new Scenario();
        var a = await s.Offer();
        Assert.Null(a.ToDto().CustomerPhone);
        Assert.Null(a.ToDto().Address);

        var accepted = await s.Act(a, DriverAction.Accept);

        Assert.Equal("0111", accepted.Data.CustomerPhone);
    }

    [Fact]
    public async Task ExpiredOffer_CannotBeAccepted_AndGoesToAnotherDriver()
    {
        var s = new Scenario();
        var first = await s.Offer();
        s.AddDriver("d2", 30.06, 31.26);
        s.Clock.Advance(TimeSpan.FromSeconds(61));

        Assert.False((await s.Act(first, DriverAction.Accept)).Succeeded);
        await s.Dispatch.RunAsync();

        Assert.Equal(AssignmentStatus.Expired, first.Status);
        Assert.Equal("d2", s.Store.Assignments.Last().DriverId);
    }

    [Fact]
    public async Task RejectedOrder_IsNotOfferedToTheSameDriverAgain()
    {
        var s = new Scenario();
        var a = await s.Offer();
        await s.Act(a, DriverAction.Reject);

        Assert.Equal(0, await s.Dispatch.RunAsync());
        Assert.Single(s.Store.Assignments);
    }

    [Fact]
    public async Task Arrival_IsRefusedFarFromThePharmacy()
    {
        var s = new Scenario();
        var a = await s.Offer();
        await s.Act(a, DriverAction.Accept);
        s.Driver.UpdateLocation(30.09, 31.30, s.Clock.Now);

        var result = await s.Act(a, DriverAction.ArrivedAtStore);

        Assert.False(result.Succeeded);
        Assert.Equal(AssignmentStatus.Accepted, a.Status);
    }

    [Fact]
    public async Task Release_BeforePickup_ReturnsOrderToTheQueue()
    {
        var s = new Scenario();
        var a = await s.Offer();
        await s.Act(a, DriverAction.Accept);

        await s.Act(a, DriverAction.Release);

        Assert.Equal(OrderStatus.Ready_To_Ship, s.Order.Status);
        Assert.Null(s.Order.DeliveryId);
    }

    [Fact]
    public async Task Unassign_IsRefusedOnceGoodsLeftTheStore()
    {
        var s = new Scenario();
        var a = await s.DriveToCustomer();

        var result = await s.Ops.Handle(new UnassignOrderCommand(s.Order.Id, "test"), default);

        Assert.False(result.Succeeded);
        Assert.True(a.IsActive);
    }

    [Fact]
    public async Task FailedDelivery_ReleasesStockOnlyAfterPharmacyConfirmsReturn()
    {
        var s = new Scenario();
        var a = await s.DriveToCustomer();
        await s.DriverApi.Handle(new FailDeliveryCommand("d1", a.Id, DeliveryFailureReason.CustomerUnreachable, null), default);
        Assert.Equal(2, s.Inventory.ReservedQuantity);

        var otherBranch = await s.Ops.Handle(new ConfirmReturnCommand(a.Id, Guid.NewGuid()), default);
        Assert.Equal(HttpStatusCode.NotFound, otherBranch.StatusCode);

        var result = await s.Ops.Handle(new ConfirmReturnCommand(a.Id, s.Inventory.StoreId), default);

        Assert.True(result.Succeeded);
        Assert.False(result.Data.RefundRequired);
        Assert.Equal(OrderStatus.Returned, s.Order.Status);
        Assert.Equal(10, s.Inventory.StockQuantity);
        Assert.Equal(0, s.Inventory.ReservedQuantity);
    }

    [Fact]
    public async Task Suspend_ReturnsUnpickedJobsToTheQueue()
    {
        var s = new Scenario();
        var a = await s.Offer();
        await s.Act(a, DriverAction.Accept);

        await s.Ops.Handle(new SuspendDriverCommand("d1", "complaint"), default);

        Assert.Equal(AssignmentStatus.Cancelled, a.Status);
        Assert.Equal(OrderStatus.Ready_To_Ship, s.Order.Status);
        Assert.Throws<DomainException>(() => s.Driver.GoOnline());
    }

    [Fact]
    public async Task GoingOffline_IsRefusedWithOpenJobs()
    {
        var s = new Scenario();
        await s.Offer();

        var result = await s.DriverApi.Handle(new SetShiftCommand("d1", DriverShiftStatus.Offline), default);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Tracking_ShowsCodeOnlyToTheOwnerOnceOnTheWay()
    {
        var s = new Scenario();
        var a = await s.Offer();
        await s.Act(a, DriverAction.Accept);
        Assert.Null((await s.Tracking.Handle(new TrackOrderQuery(s.Order.Id, "client-1"), default)).Data.DeliveryCode);

        await s.Act(a, DriverAction.ArrivedAtStore);
        await s.Act(a, DriverAction.PickedUp);

        var mine = await s.Tracking.Handle(new TrackOrderQuery(s.Order.Id, "client-1"), default);
        var stranger = await s.Tracking.Handle(new TrackOrderQuery(s.Order.Id, "client-2"), default);
        Assert.Equal(CodeFor(a), mine.Data.DeliveryCode);
        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    [Fact]
    public async Task LostRace_IsReportedAsConflict()
    {
        var s = new Scenario();
        var a = await s.Offer();
        s.Store.ConflictOnSave = true;

        var result = await s.Act(a, DriverAction.Accept);

        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
    }
}

public class DispatchPolicyTests
{
    [Fact]
    public void Rank_SkipsStaleFarAndOverCashLimit_AndPrefersNearest()
    {
        var s = new Scenario();
        var near = s.Driver;
        var farther = s.AddDriver("d2", 30.08, 31.28);
        var tooFar = s.AddDriver("d3", 31.00, 31.25);
        var stale = s.AddDriver("d4", Scenario.StoreLat, Scenario.StoreLng);
        stale.UpdateLocation(Scenario.StoreLat, Scenario.StoreLng, s.Clock.Now.AddMinutes(-30));
        var loaded = s.AddDriver("d5", Scenario.StoreLat, Scenario.StoreLng);
        loaded.AddCash(2950m);

        var ranked = DispatchPolicy.Rank(s.Store.Drivers, new List<DeliveryAssignment>(), new HashSet<string>(),
            Scenario.StoreLat, Scenario.StoreLng, 100m, s.Clock.Now, s.Options);

        Assert.Equal(new[] { near.Id, farther.Id }, ranked.Select(c => c.Driver.Id).ToArray());
        Assert.DoesNotContain(ranked, c => c.Driver.Id == tooFar.Id);
    }

    [Fact]
    public void DeliveryCode_RequiresAStrongSecret() =>
        Assert.Throws<DomainException>(() => DeliveryCode.Generate(Guid.NewGuid(), "short"));
}

public class OrderStateTests
{
    [Fact]
    public void PendingAndConfirmedOrders_CanBeCancelled()
    {
        var pending = OnlineOrder.Create("c", 1m, Guid.NewGuid());
        pending.ChangeStatus(OrderStatus.Cancelled);

        var confirmed = OnlineOrder.Create("c", 1m, Guid.NewGuid());
        confirmed.ChangeStatus(OrderStatus.Confirmed);
        confirmed.ChangeStatus(OrderStatus.Cancelled);

        Assert.Equal(OrderStatus.Cancelled, pending.Status);
        Assert.Equal(OrderStatus.Cancelled, confirmed.Status);
    }

    [Fact]
    public void ShippedOrder_CannotBeCancelled()
    {
        var order = OnlineOrder.Create("c", 1m, Guid.NewGuid());
        foreach (var next in new[] { OrderStatus.Confirmed, OrderStatus.Ready_To_Ship, OrderStatus.DELIVERY_ACCEPTED, OrderStatus.Shipped })
            order.ChangeStatus(next);

        Assert.Throws<InvalidOperationException>(() => order.ChangeStatus(OrderStatus.Cancelled));
    }
}
