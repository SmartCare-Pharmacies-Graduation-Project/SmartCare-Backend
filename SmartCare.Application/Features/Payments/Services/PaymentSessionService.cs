using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartCare.Application.commens;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Checkout.Engines;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Application.IServices;
using SmartCare.Application.Options;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Payments;

namespace SmartCare.Application.Features.Payments.Services
{
    public interface IPaymentSessionService
    {
        /// <summary>Opens (or resumes) the payment page of an order for one channel.</summary>
        Task<Response<PaymentSessionDto>> StartAsync(string clientId, Guid orderId, PaymentChannel channel, CancellationToken ct);

        /// <summary>
        /// Closes the open gateway session of an order, if any. Never throws for gateway problems.
        /// Returns false when the customer has already paid or the payment is being processed.
        /// </summary>
        Task<bool> CancelOpenSessionAsync(Guid orderId, CancellationToken ct);
    }

    /// <summary>
    /// One payment session per order at a time. Asking again resumes the open one when nothing changed,
    /// otherwise the old session is closed and a new attempt starts.
    /// </summary>
    public class PaymentSessionService : IPaymentSessionService
    {
        private const int StockGraceMinutes = 2;

        private readonly IPaymentStore _store;
        private readonly IPaymentGatewayFactory _gateways;
        private readonly ISqlLockManager _locks;
        private readonly IBackgroundJobService _jobs;
        private readonly IResponseHandler _respond;
        private readonly PaymentOptions _options;
        private readonly TimeProvider _clock;
        private readonly ILogger<PaymentSessionService> _logger;

        public PaymentSessionService(IPaymentStore store, IPaymentGatewayFactory gateways, ISqlLockManager locks,
            IBackgroundJobService jobs, IResponseHandler respond, IOptions<PaymentOptions> options, TimeProvider clock,
            ILogger<PaymentSessionService> logger)
        {
            _store = store;
            _gateways = gateways;
            _locks = locks;
            _jobs = jobs;
            _respond = respond;
            _options = options.Value;
            _clock = clock;
            _logger = logger;
        }

        private DateTime Now => _clock.GetUtcNow().UtcDateTime;

        public async Task<Response<PaymentSessionDto>> StartAsync(string clientId, Guid orderId, PaymentChannel channel, CancellationToken ct)
        {
            if (channel == PaymentChannel.Cash)
                return _respond.BadRequest<PaymentSessionDto>("Cash needs no payment session. Use the cash endpoint.");
            if (!_gateways.TryForChannel(channel, out var gateway))
                return _respond.BadRequest<PaymentSessionDto>("This payment method is not available right now.");

            // A double tap must not create two sessions.
            await using var orderLock = await _locks.AcquireLockAsync($"Payment-{orderId}", "Exclusive", 10000);

            var order = await _store.GetOrderAsync(orderId, ct);
            if (order is null || order.ClientId != clientId) return _respond.NotFound<PaymentSessionDto>("Order not found.");
            if (order.Status != OrderStatus.Pending) return _respond.BadRequest<PaymentSessionDto>("This order is not waiting for payment.");

            var payment = order.Payment;
            if (payment is { Status: PaymentStatus.Completed or PaymentStatus.Refunded or PaymentStatus.RefundRequired })
                return Conflict("This order is already paid.");

            var now = Now;
            var amount = order.TotalPrice;
            var currency = _options.Currency.ToUpperInvariant();

            if (CanResume(payment, gateway, amount, currency, now))
                return _respond.Success(ToDto(order.Id, gateway.Describe(payment!.ProviderReferenceId, payment.ClientPaymentToken!),
                    amount, currency, Expiry(payment)));

            if (payment is { IsOpen: true } && payment.Method != PaymentMethod.Cash
                && _gateways.TryForProvider(payment.Method, out var previous))
            {
                if (await previous.CancelSessionAsync(payment.ProviderReferenceId, ct) == CancelOutcome.PaidOrProcessing)
                    return Conflict("A payment for this order is being processed. Check its status in a moment.");
            }

            var customer = await _store.GetCustomerAsync(clientId, ct);
            if (customer is null) return _respond.NotFound<PaymentSessionDto>("User not found.");

            var attempt = (payment?.Version ?? 0) + 1;
            var session = await gateway.CreateSessionAsync(new PaymentSessionRequest(order.Id, attempt, amount, currency,
                customer, $"SmartCare order {order.Id.ToString("N")[..8]}"), ct);

            if (payment is null)
            {
                payment = new Payment(order.Id);
                _store.Add(payment);
            }
            payment.BeginSession(attempt, gateway.Provider, amount, currency, session.ProviderReference, session.ClientToken, now);
            HoldStock(order, now);

            try
            {
                await _store.SaveChangesAsync(ct);
            }
            catch (ConcurrencyConflictException)
            {
                return Conflict("The order changed while the payment was being prepared. Try again.");
            }

            ScheduleExpiryCheck(order.Id);
            _logger.LogInformation("Payment session {Reference} opened for order {OrderId} via {Provider}",
                session.ProviderReference, order.Id, gateway.Provider);
            return _respond.Success(ToDto(order.Id, session, amount, currency, Expiry(payment)));
        }

        public async Task<bool> CancelOpenSessionAsync(Guid orderId, CancellationToken ct)
        {
            try
            {
                var order = await _store.GetOrderAsync(orderId, ct);
                var payment = order?.Payment;
                if (payment is not { IsOpen: true }) return true;

                if (payment.Method != PaymentMethod.Cash && _gateways.TryForProvider(payment.Method, out var gateway)
                    && await gateway.CancelSessionAsync(payment.ProviderReferenceId, ct) == CancelOutcome.PaidOrProcessing)
                    return false; // the money is on its way: the webhook decides what happens to it

                payment.Cancel(Now);
                await _store.SaveChangesAsync(ct);
                return true;
            }
            catch (Exception ex) when (ex is PaymentGatewayException or ConcurrencyConflictException)
            {
                _logger.LogWarning(ex, "Could not close the payment session of order {OrderId}", orderId);
                return true; // nothing is known to be in flight
            }
        }

        private bool CanResume(Payment? payment, IPaymentGateway gateway, decimal amount, string currency, DateTime now) =>
            payment is { IsOpen: true }
            && payment.Method == gateway.Provider
            && payment.Amount == amount
            && string.Equals(payment.Currency, currency, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(payment.ClientPaymentToken)
            && Expiry(payment) > now;

        private DateTime Expiry(Payment payment) => (payment.UpdatedAt ?? payment.CreatedAt).AddMinutes(_options.SessionMinutes);

        // The checkout reservation is short. While a customer pays, the stock must not be released under them.
        private void HoldStock(Order order, DateTime now)
        {
            var until = now.AddMinutes(_options.SessionMinutes + StockGraceMinutes);
            foreach (var reservation in order.Items.Select(i => i.Reservation).Where(r => r is { Status: ReservationStatus.ReservedUntilPayment }))
                if (reservation!.ExpiredAt < until) reservation.ExpiredAt = until;
        }

        private void ScheduleExpiryCheck(Guid orderId)
        {
            try
            {
                // Earlier expiry jobs see the extended reservation and do nothing; this one handles the new deadline.
                _jobs.Schedule<IOrderExpirationJob>(j => j.ExpireAsync(orderId),
                    TimeSpan.FromMinutes(_options.SessionMinutes + StockGraceMinutes + 1));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not schedule the expiry check of order {OrderId}", orderId);
            }
        }

        private static PaymentSessionDto ToDto(Guid orderId, PaymentSession s, decimal amount, string currency, DateTime expiresAt) =>
            new(orderId, s.Channel.ToString(), s.Provider.ToString(), amount, currency,
                s.Channel == PaymentChannel.Card ? s.ClientToken : null, s.PublishableKey, s.CheckoutUrl, expiresAt);

        private static Response<PaymentSessionDto> Conflict(string message) =>
            new() { StatusCode = HttpStatusCode.Conflict, Succeeded = false, Message = message };
    }
}
