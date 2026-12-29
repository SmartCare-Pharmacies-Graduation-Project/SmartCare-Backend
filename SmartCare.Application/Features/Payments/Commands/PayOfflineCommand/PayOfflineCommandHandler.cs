
using AutoMapper;
using MediatR;
using SmartCare.Application.CQRs.Payment.Extensions;
using SmartCare.Application.DTOs.Payment;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Application.IServices;
using SmartCare.Domain.Constants;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using System.Security.Cryptography;

namespace SmartCare.Application.CQRs.Payments.Commands.PayOfflineCommand
{
    public class PayOfflineCommandHandler : IRequestHandler<PayOfflineCommand, Response<PaymentResponseDTO>>
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IResponseHandler _responseHandler;
        private readonly IBackgroundJobService _backgroundJobs;
        private readonly PaymentExtensions _paymentExtensions;
        private readonly IMapper _mapper;

        public PayOfflineCommandHandler(
            IUnitOfWork unitOfWork,
            IResponseHandler responseHandler,
            IBackgroundJobService backgroundJobs,
            PaymentExtensions paymentExtensions,
            IMapper mapper)
        {
            _unitOfWork = unitOfWork;
            _responseHandler = responseHandler;
            _backgroundJobs = backgroundJobs;
            _paymentExtensions = paymentExtensions;
            _mapper = mapper;
        }

        public async Task<Response<PaymentResponseDTO>> Handle(PayOfflineCommand request, CancellationToken cancellationToken)
        {
            var orderCode = request.orderCode;
            var hashedCode = _paymentExtensions.ComputeSha256(orderCode);

            // 1. Get the order by pickup code
            var order = await _unitOfWork.Orders.GetOrderByPickUpCode(hashedCode);
            if (order is null)
                return _responseHandler.BadRequest<PaymentResponseDTO>(SystemMessages.ORDER_NOT_FOUND);

            // 2. Only orders waiting at the counter can be handed over
            if (order.Status != OrderStatus.WaitingForPickup)
                return _responseHandler.BadRequest<PaymentResponseDTO>("Order is not awaiting pickup.");

            var existingPayment = (await _unitOfWork.Payments.GetPaymentsByOrderIdAsync(order.Id, true)).FirstOrDefault();
            // Card orders were finalised when the payment succeeded; only cash still holds a reservation.
            var prepaid = existingPayment?.Status == PaymentStatus.Completed;

            if (existingPayment is null)
            {
                existingPayment = new Domain.Entities.Payment(order.Id, order.TotalPrice, PaymentMethod.Cash, $"CASH-{order.Id:N}", string.Empty);
                await _unitOfWork.Payments.AddAsync(existingPayment);
                order.PaymenId = existingPayment.Id;
            }

            // 3. Update order (the pickup-code lookup is untracked, so load a tracked copy)
            var tracked = await _unitOfWork.Orders.GetByIdAsync(order.Id, true);
            if (tracked is null)
                return _responseHandler.BadRequest<PaymentResponseDTO>(SystemMessages.ORDER_NOT_FOUND);
            tracked.ChangeStatus(OrderStatus.Completed);
            if (!prepaid) existingPayment.MarkCompleted();

            // Save all changes atomically through UnitOfWork
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // 5. Finalize inventory and reservations (background job)
            if (!prepaid)
                _backgroundJobs.Enqueue(() => _paymentExtensions.FinishReservationsAsync(order.Id));

            // 6. Increment client stats & publish event
            await _paymentExtensions.IncrementClientOrdersAsync(order.ClientId);
            _paymentExtensions.PublishPaymentEvent(order, "success", "Offline payment completed successfully.");
            var response = _mapper.Map<PaymentResponseDTO>(existingPayment);
            return _responseHandler.Success(response);
        }


    }
}