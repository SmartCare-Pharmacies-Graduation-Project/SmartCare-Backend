using AutoMapper;
using MediatR;
using Microsoft.Extensions.Options;
using SmartCare.Application.Features.Payments.Services;
using SmartCare.Application.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SmartCare.Application.CQRs.Payment.Extensions;
using SmartCare.Application.ExternalServiceInterfaces;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Application.IServices;
using SmartCare.Domain.Constants;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace SmartCare.Application.CQRs.Payments.Commands.MarkOrderPaymentAsCashCommand0
{
    public class MarkOrderPaymentAsCashCommandHandler : IRequestHandler<MarkOrderPaymentAsCashCommand, Response<bool>>
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IResponseHandler _responseHandler;
        private readonly PaymentExtensions _paymentExtensions;
        private readonly ILogger<MarkOrderPaymentAsCashCommandHandler> _logger;
        private readonly int DaysUntilPickUpExpired;
        private readonly IBackgroundJobService _backgroundJobService;
        private readonly IPaymentSessionService _paymentSessions;
        private readonly PaymentOptions _paymentOptions;
        public MarkOrderPaymentAsCashCommandHandler(
            IConfiguration configuration,
            IUnitOfWork unitOfWork,
            IResponseHandler responseHandler,
            PaymentExtensions paymentExtensions,
            ILogger<MarkOrderPaymentAsCashCommandHandler> logger,
            IBackgroundJobService backgroundJobService,
            IPaymentSessionService paymentSessions,
            IOptions<PaymentOptions> paymentOptions)
        {
            _paymentSessions = paymentSessions;
            _paymentOptions = paymentOptions.Value;
            _unitOfWork = unitOfWork;
            _responseHandler = responseHandler;
            _paymentExtensions = paymentExtensions;
            _logger = logger;
            DaysUntilPickUpExpired = configuration.GetValue<int>("ReservationTimes:DaysForPickUp");
            _backgroundJobService = backgroundJobService;
        }

        public async Task<Response<bool>> Handle(MarkOrderPaymentAsCashCommand request, CancellationToken cancellationToken)
        {
            var OrderId = request.OrderId;
            var order = await _unitOfWork.Orders.GetByIdAsync(OrderId, true);

            if (order == null)
                return _responseHandler.Failed<bool>(SystemMessages.ORDER_NOT_FOUND);
            if (order.ClientId != request.ClientId)
                return _responseHandler.NotFound<bool>(SystemMessages.ORDER_NOT_FOUND);

            if (order.Status != OrderStatus.Pending)
                return _responseHandler.BadRequest<bool>("Order is not payable.");

            // Set Payment as Cash
            // A card or wallet page may be open for this order. Close it, unless money is already on its way.
            if (!await _paymentSessions.CancelOpenSessionAsync(order.Id, cancellationToken))
                return _responseHandler.BadRequest<bool>("A card or wallet payment for this order is being processed. Check its status first.");

            // There is one payment per order: reuse it instead of adding a second one.
            var existing = (await _unitOfWork.Payments.GetPaymentsByOrderIdAsync(order.Id, true)).FirstOrDefault();
            var payment = existing ?? new Domain.Entities.Payment(order.Id);
            payment.BeginSession((existing?.Version ?? 0) + 1, PaymentMethod.Cash, order.TotalPrice,
                _paymentOptions.Currency, $"CASH-{order.Id:N}", null, DateTime.UtcNow);
            if (order.OrderType == OrderType.Online)
            {
                order.ChangeStatus(OrderStatus.Confirmed);
            }
            else
            {
                order.ChangeStatus(OrderStatus.WaitingForPickup);
            }
            if (existing is null) await _unitOfWork.Payments.AddAsync(payment);
            order.PaymenId = payment.Id;


            var client = await _unitOfWork.UserManager.FindByIdAsync(order.ClientId);

            if (order.OrderType == OrderType.Online)
            {
                await _paymentExtensions.SendOrderConfirmationEmailAsync(order, client);
            }
            else
            {
                var pickupCode = RandomNumberGenerator
                                    .GetInt32(0, 10_000_000)
                                    .ToString("D7");

                await _unitOfWork.Orders.UpdatePickupCodeHashAsync(
                    order.Id,
                    _paymentExtensions.ComputeSha256(pickupCode));
                await _paymentExtensions.SendPickupEmailAsync(order, client, pickupCode, ((PickUpOrder)order).StoreId);
            }
            // Clear cart
            var cart = await _unitOfWork.Carts.GetActiveCartAsync(order.ClientId, true);
            if (cart != null)
            {
                await _unitOfWork.Carts.DeleteAsync(cart);
                await _unitOfWork.Carts.CreateCartAsync(order.ClientId);
            }
            // Save changes through UnitOfWork
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            // Schudeled Job To Update Reservations Times
            _backgroundJobService.Enqueue(() => UpdateResevationsForPickup(order.Id));
            return _responseHandler.Success(true);
        }
        public async Task UpdateResevationsForPickup(Guid orderId)
        {
            var order = await  _unitOfWork.Orders.GetOrderWithDetailsByIdAsync(orderId);
            foreach (var item in order.Items)
            {
                var reservation = await _unitOfWork.Reservations.GetByIdAsync((Guid)item.ReservationId, true);
                if (reservation != null || reservation.ExpiredAt > DateTime.UtcNow) { 
                      reservation.ExpiredAt = DateTime.UtcNow.AddDays(DaysUntilPickUpExpired);
                    reservation.Status = ReservationStatus.ReservedUntilPickup;
                }
            }

           await _unitOfWork.SaveChangesAsync();
        }
    }
}
