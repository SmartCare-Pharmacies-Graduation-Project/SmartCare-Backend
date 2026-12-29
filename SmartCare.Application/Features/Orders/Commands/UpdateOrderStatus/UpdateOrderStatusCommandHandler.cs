using SmartCare.Domain.Entities;
using AutoMapper;
using MediatR;
using SmartCare.Application.commens;
using SmartCare.Application.CQRs.Order.Extension;
using SmartCare.Application.DTOs.Orders.Responses;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Constants;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SmartCare.Application.Features.Orders.Commands.UpdateOrderStatus
{
    public class UpdateOrderStatusCommandHandler : IRequestHandler<UpdateOrderStatusCommand, Response<OrderResponseDto>>
    {
        #region Fields
        private readonly IResponseHandler _responseHandler;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IMapper _mapper;
        private readonly IMediator _mediator;
        #endregion

        public UpdateOrderStatusCommandHandler(
            IResponseHandler responseHandler,
            IUnitOfWork unitOfWork,
            IMapper mapper,
            IMediator mediator)
        {
            _responseHandler = responseHandler;
            _unitOfWork = unitOfWork;
            _mapper = mapper;
            _mediator = mediator;
        }

        public async Task<Response<OrderResponseDto>> Handle(UpdateOrderStatusCommand request,CancellationToken cancellationToken)
        {
            var orderId = request.orderId;
            var newStatus = request.newStatus;

            if (orderId == Guid.Empty)
                return _responseHandler.BadRequest<OrderResponseDto>(SystemMessages.BAD_REQUEST);

            if (!Enum.IsDefined(typeof(OrderStatus), newStatus))
                return _responseHandler.BadRequest<OrderResponseDto>(SystemMessages.INVALID_ORDER_STATUS);

            var order = await _unitOfWork.Orders.GetByIdAsync(orderId, true);

            if (order == null)
                return _responseHandler.NotFound<OrderResponseDto>(SystemMessages.ORDER_NOT_FOUND);

            // For home delivery these states belong to the driver workflow (GPS, hand-over code, cash).
            if (order is OnlineOrder && newStatus is OrderStatus.DELIVERY_ACCEPTED or OrderStatus.Shipped
                    or OrderStatus.Completed or OrderStatus.Returned)
                return _responseHandler.BadRequest<OrderResponseDto>("This status is set by the delivery workflow.");

            if (newStatus == OrderStatus.Cancelled)
            {
                var payments = await _unitOfWork.Payments.GetPaymentsByOrderIdAsync(orderId);
                if (payments.Any(p => p.Status == PaymentStatus.Completed))
                    return _responseHandler.BadRequest<OrderResponseDto>("This order is already paid. Refund it before cancelling.");
            }

            try
            {
                //USE STATE PATTERN
                order.ChangeStatus(newStatus);
            }
            catch (InvalidOperationException ex)
            {
                return _responseHandler.BadRequest<OrderResponseDto>(ex.Message);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            // Post-update actions
            if (newStatus == OrderStatus.Cancelled || newStatus == OrderStatus.Expired)
            {
                await RealseOrder(order);
            }

            var dto = _mapper.Map<OrderResponseDto>(order);

            return _responseHandler.Success(dto);
        }
        public async Task RealseOrder(SmartCare.Domain.Entities.Order request)
        {
            var orderId = request.Id;
            var order = await _unitOfWork.Orders.GetOrderWithDetailsByIdAsync(orderId);

            if (order is null)
                return;

            if (order.Items is null || !order.Items.Any())
                return;
            var reservationStatus = ReservationStatus.PaymentTimeOut;
            // Realse All Items Reservations
            foreach (var item in order.Items)
            {
                if (!item.ReservationId.HasValue)
                    continue;

                await _unitOfWork.Reservations.CancelReservationAsync(
                    reservationId: item.ReservationId.Value,
                    inventoryId: item.InvetoryId,
                    status: reservationStatus
                );
            }

            // The caller already changed the status; persist the released reservations.
            await _unitOfWork.SaveChangesAsync();

        }
    }
}