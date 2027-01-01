using AutoMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SmartCare.Application.commens;
using SmartCare.Application.DTOs.Orders.Requests;
using SmartCare.Application.DTOs.Orders.Responses;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Orders.Commands.UpdateOrder;
using SmartCare.Application.IServices;
using SmartCare.Domain.Constants;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;

namespace SmartCare.UnitTests.Features;

public class OrderOrchestratorHandlersTests
{
    private static IConfiguration BuildConfig() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReservationTimes:ForOrderExpirationMinutes"] = "15"
        })
        .Build();

    [Fact]
    public async Task UpdateOrder_ShouldReturnBadRequest_WhenOrderNotPending()
    {
        var cart = new Cart { Id = Guid.NewGuid(), ClientId = "c1" };
        var cartItems = new List<CartItem> { new CartItem { ProductId = Guid.NewGuid(), Quantity = 1, InventoryId = Guid.NewGuid() } };
        var order = new Order { Id = Guid.NewGuid(), ClientId = "c1", Status = OrderStatus.Confirmed };

        var clients = new Mock<IClientRepository>();
        clients.Setup(x => x.GetByIdAsync("c1", false)).ReturnsAsync(new Client());

        var carts = new Mock<ICartRepository>();
        carts.Setup(x => x.GetByIdAsync(cart.Id, true)).ReturnsAsync(cart);
        carts.Setup(x => x.GetCartItemsAsync(cart.Id)).ReturnsAsync(cartItems);

        var orders = new Mock<IOrderRepository>();
        orders.Setup(x => x.GetOrderWithDetailsByIdAsync(order.Id, true)).ReturnsAsync(order);

        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(x => x.Clients).Returns(clients.Object);
        uow.SetupGet(x => x.Carts).Returns(carts.Object);
        uow.SetupGet(x => x.Orders).Returns(orders.Object);

        var sut = new UpdateOrderCommandHandler(BuildConfig(), new SmartCare.Application.Handlers.ResponsesHandler.ResponseHandler(), uow.Object, Mock.Of<IBackgroundJobService>(), Mock.Of<IMapper>(), Mock.Of<ISqlLockManager>(), Mock.Of<ILogger<UpdateOrderCommandHandler>>(), Mock.Of<SmartCare.Application.Features.Payments.Services.IPaymentSessionService>(), Mock.Of<IEventPublisherService>());

        var result = await sut.Handle(new UpdateOrderCommand("c1", new UpdateOrderRequestDto { OrderId = order.Id, CartId = cart.Id, UpdatedOrderType = OrderType.Online }), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(SystemMessages.ORDER_NOT_EDITABLE);
    }
}
