using MediatR;
using Microsoft.Extensions.Logging;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Payments.Services;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Payments;

namespace SmartCare.Application.Features.Payments
{
    public class PaymentHandlers :
        IRequestHandler<GetPaymentMethodsQuery, Response<List<PaymentMethodDto>>>,
        IRequestHandler<CreatePaymentSessionCommand, Response<PaymentSessionDto>>,
        IRequestHandler<GetPaymentStatusQuery, Response<PaymentStatusDto>>,
        IRequestHandler<ProcessPaymentWebhookCommand, WebhookOutcome>,
        IRequestHandler<GetRefundRequiredPaymentsQuery, Response<List<RefundRequiredDto>>>
    {
        private readonly IPaymentGatewayFactory _gateways;
        private readonly IPaymentSessionService _sessions;
        private readonly IPaymentSettlementService _settlement;
        private readonly IPaymentStore _store;
        private readonly IResponseHandler _respond;
        private readonly ILogger<PaymentHandlers> _logger;

        public PaymentHandlers(IPaymentGatewayFactory gateways, IPaymentSessionService sessions,
            IPaymentSettlementService settlement, IPaymentStore store, IResponseHandler respond, ILogger<PaymentHandlers> logger)
        {
            _gateways = gateways;
            _sessions = sessions;
            _settlement = settlement;
            _store = store;
            _respond = respond;
            _logger = logger;
        }

        public Task<Response<List<PaymentMethodDto>>> Handle(GetPaymentMethodsQuery r, CancellationToken ct) =>
            Task.FromResult(_respond.Success(_gateways.Describe()
                .Select(c => new PaymentMethodDto(c.Channel.ToString(), c.Provider, c.Available)).ToList()));

        public Task<Response<PaymentSessionDto>> Handle(CreatePaymentSessionCommand r, CancellationToken ct) =>
            _sessions.StartAsync(r.ClientId, r.OrderId, r.Channel, ct);

        public async Task<Response<PaymentStatusDto>> Handle(GetPaymentStatusQuery r, CancellationToken ct)
        {
            var order = await _store.GetOrderAsync(r.OrderId, ct);
            if (order is null || order.ClientId != r.ClientId) return _respond.NotFound<PaymentStatusDto>("Order not found.");

            var p = order.Payment;
            return _respond.Success(new PaymentStatusDto(order.Id, order.Status.ToString(), p?.Status.ToString(),
                p is null ? null : PaymentRouting.ChannelFor(p.Method).ToString(), p?.Method.ToString(),
                p?.Amount ?? order.TotalPrice, p?.Currency, p?.FailedAttempts ?? 0, p?.FailureReason, p?.UpdatedAt ?? p?.CreatedAt));
        }

        public async Task<WebhookOutcome> Handle(ProcessPaymentWebhookCommand r, CancellationToken ct)
        {
            if (!_gateways.TryForProvider(r.Provider, out var gateway)) return WebhookOutcome.ProviderUnavailable;

            var parsed = gateway.ParseWebhook(r.Request);
            if (!parsed.IsAuthentic)
            {
                // Never log the body: it holds customer data.
                _logger.LogWarning("Rejected a {Provider} webhook: {Reason}", r.Provider, parsed.Error);
                return WebhookOutcome.Rejected;
            }

            var outcome = await _settlement.ApplyAsync(parsed.Event!, ct);
            _logger.LogInformation("{Provider} webhook {Kind} for order {OrderId} handled as {Outcome}",
                r.Provider, parsed.Event!.Kind, parsed.Event.OrderId, outcome);
            return WebhookOutcome.Accepted;
        }

        public async Task<Response<List<RefundRequiredDto>>> Handle(GetRefundRequiredPaymentsQuery r, CancellationToken ct)
        {
            var payments = await _store.GetByStatusAsync(PaymentStatus.RefundRequired, 200, ct);
            return _respond.Success(payments.Select(p => new RefundRequiredDto(p.Id, p.OrderId, p.Method.ToString(),
                p.Amount, p.Currency, p.ProviderTransactionId, p.CompletedAt)).ToList());
        }
    }
}
