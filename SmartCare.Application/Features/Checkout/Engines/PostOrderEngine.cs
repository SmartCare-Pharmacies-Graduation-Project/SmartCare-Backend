using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SmartCare.Application.DTOs.Orders.Responses;
using SmartCare.Application.IServices;
using SmartCare.Application.Notifications;
using SmartCare.Domain.Constants;
using SmartCare.Domain.Entities;

namespace SmartCare.Application.Features.Checkout.Engines
{
    public interface IPostOrderEngine
    {
        Task RunAsync(Basket basket, IReadOnlyList<CreatedOrder> orders, Address? address, CancellationToken ct);
    }

    /// <summary>
    /// Step 4: side effects. The orders are already committed, so nothing here may fail the request.
    /// </summary>
    public class PostOrderEngine : IPostOrderEngine
    {
        private readonly IBackgroundJobService _jobs;
        private readonly IOrderNotificationService _notifications;
        private readonly IRedisCacheService _cache;
        private readonly ILogger<PostOrderEngine> _logger;
        private readonly TimeSpan _expireAfter;

        public PostOrderEngine(IBackgroundJobService jobs, IOrderNotificationService notifications,
            IRedisCacheService cache, ILogger<PostOrderEngine> logger, IConfiguration configuration)
        {
            _jobs = jobs;
            _notifications = notifications;
            _cache = cache;
            _logger = logger;
            var minutes = configuration.GetValue<int>("ReservationTimes:ForOrderExpirationMinutes");
            _expireAfter = TimeSpan.FromMinutes(minutes > 0 ? minutes : 15);
        }

        public async Task RunAsync(Basket basket, IReadOnlyList<CreatedOrder> orders, Address? address, CancellationToken ct)
        {
            foreach (var created in orders)
            {
                var orderId = created.Order.Id;
                await Safely("expiry job", orderId, () =>
                {
                    _jobs.Schedule<IOrderExpirationJob>(j => j.ExpireAsync(orderId), _expireAfter);
                    return Task.CompletedTask;
                });
                await Safely("stock update", orderId, () =>
                {
                    var productIds = created.Items.Select(i => i.ProductId).ToList();
                    _jobs.Enqueue<IStockStatusJob>(j => j.PublishAsync(productIds));
                    return Task.CompletedTask;
                });
                await Safely("pharmacy notification", orderId, () => Notify(basket, created, address));
            }

            await Safely("cache eviction", Guid.Empty, async () =>
            {
                await _cache.RemoveKeyAsync($"client_id_{basket.Client.Id}", CacheConstants.Client);
                await _cache.RemoveKeyAsync($"client_email_{basket.Client.User?.Email?.ToLower()}", CacheConstants.Client);
                await _cache.RemoveKeyAsync("clients_all", CacheConstants.Client);
            });
        }

        private Task Notify(Basket basket, CreatedOrder created, Address? address)
        {
            var order = created.Order;
            var user = basket.Client.User;
            var clientName = $"{user?.FirstName} {user?.LastName}".Trim();
            string Name(Guid id) => created.Parcel.Parcel.Lines.First(l => l.ProductId == id).ProductName;

            if (order is PickUpOrder pickUp)
                return _notifications.NotifyNewPickUpOrderAsync(pickUp.StoreId, new PickUpOrderNotificationDto
                {
                    OrderId = order.Id, ClientName = clientName, ClientPhone = user?.PhoneNumber,
                    TotalPrice = order.TotalPrice, Status = order.Status.ToString(), OrderDate = order.CreatedAt,
                    PickupCode = created.PickupCode,
                    Items = created.Items.Select(i => new PickUpOrderItemDto
                    {
                        ProductId = i.ProductId, ProductName = Name(i.ProductId), Quantity = i.Quantity,
                        UnitPrice = i.UnitPrice, SubTotal = i.SubTotal
                    }).ToList()
                });

            return _notifications.NotifyNewOnlineOrderAsync(created.Parcel.Parcel.Store.Id, new OnlineOrderResponseDto
            {
                OrderId = order.Id, ClientName = clientName, ClientPhone = user?.PhoneNumber,
                TotalPrice = order.TotalPrice, Status = order.Status.ToString(), OrderDate = order.CreatedAt,
                DeliveryAddress = address?.AddressLine, AdditionalInfo = address?.AdditionalInfo,
                DistanceFromBranch = Math.Round(created.Parcel.Parcel.DistanceKm ?? 0, 2),
                DeliveryFees = created.Parcel.DeliveryFee,
                Items = created.Items.Select(i => new OnlineOrderItemDto
                {
                    ProductId = i.ProductId, ProductName = Name(i.ProductId), Quantity = i.Quantity,
                    UnitPrice = i.UnitPrice, SubTotal = i.SubTotal
                }).ToList()
            });
        }

        private async Task Safely(string what, Guid orderId, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Post-order {Step} failed for order {OrderId}", what, orderId);
            }
        }
    }
}
