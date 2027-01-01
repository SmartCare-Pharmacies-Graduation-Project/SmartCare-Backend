using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using SmartCare.Application.CQRs.Payment.Extensions;
using SmartCare.Application.Features.Checkout.Engines;
using SmartCare.Application.IServices;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Payments.Services
{
    public interface IPostPaymentJob
    {
        /// <summary>Sends the confirmation email, with a fresh pickup code for pickup orders.</summary>
        Task SendConfirmationAsync(Guid orderId);
    }

    public class PostPaymentEngine : IPostPaymentEngine
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly PaymentExtensions _extensions;
        private readonly IEventPublisherService _events;
        private readonly IBackgroundJobService _jobs;
        private readonly ILogger<PostPaymentEngine> _logger;

        public PostPaymentEngine(IUnitOfWork unitOfWork, PaymentExtensions extensions, IEventPublisherService events,
            IBackgroundJobService jobs, ILogger<PostPaymentEngine> logger)
        {
            _unitOfWork = unitOfWork;
            _extensions = extensions;
            _events = events;
            _jobs = jobs;
            _logger = logger;
        }

        public async Task RunAsync(PaidOrder order, CancellationToken ct)
        {
            await Safely("notify client", order, () =>
                _events.PublishPaymentStatusChanged(order.OrderId, order.ClientId, "success", "Payment completed successfully."));

            await Safely("reset cart", order, async () =>
            {
                var cart = await _unitOfWork.Carts.GetActiveCartAsync(order.ClientId, true);
                if (cart is null) return;
                await _unitOfWork.Carts.DeleteAsync(cart);
                await _unitOfWork.Carts.CreateCartAsync(order.ClientId);
                await _unitOfWork.SaveChangesAsync(ct);
            });

            await Safely("count order", order, () => _extensions.IncrementClientOrdersAsync(order.ClientId));

            await Safely("queue confirmation", order, () =>
            {
                _jobs.Enqueue<IPostPaymentJob>(j => j.SendConfirmationAsync(order.OrderId));
                return Task.CompletedTask;
            });

            await Safely("queue stock status", order, () =>
            {
                _jobs.Enqueue<IStockStatusJob>(j => j.PublishAsync(order.ProductIds.ToList()));
                return Task.CompletedTask;
            });
        }

        private async Task Safely(string step, PaidOrder order, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "After-payment step '{Step}' failed for order {OrderId}", step, order.OrderId);
            }
        }
    }

    public class PostPaymentJob : IPostPaymentJob
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly PaymentExtensions _extensions;

        public PostPaymentJob(IUnitOfWork unitOfWork, PaymentExtensions extensions)
        {
            _unitOfWork = unitOfWork;
            _extensions = extensions;
        }

        public async Task SendConfirmationAsync(Guid orderId)
        {
            var order = await _unitOfWork.Orders.GetByIdAsync(orderId);
            if (order is null) return;
            var client = await _unitOfWork.UserManager.FindByIdAsync(order.ClientId);
            if (client is null) return;

            if (order.OrderType == OrderType.Online)
            {
                await _extensions.SendOrderConfirmationEmailAsync(order, client);
                return;
            }

            // Seven digits, like the code the pharmacist's screen expects.
            var code = RandomNumberGenerator.GetInt32(0, 10_000_000).ToString("D7");
            await _unitOfWork.Orders.UpdatePickupCodeHashAsync(order.Id, _extensions.ComputeSha256(code));
            await _extensions.SendPickupEmailAsync(order, client, code, ((PickUpOrder)order).StoreId);
            await _unitOfWork.SaveChangesAsync();
        }
    }
}
