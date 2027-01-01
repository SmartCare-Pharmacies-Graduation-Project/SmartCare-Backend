using Microsoft.Extensions.Logging;
using SmartCare.Application.commens;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.IServices;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Payments;

namespace SmartCare.Application.Features.Payments.Services
{
    public enum SettlementOutcome
    {
        Ignored, Settled, AlreadySettled, AttemptFailed, SessionCancelled,
        /// <summary>Paid too late or twice; the money was sent back.</summary>
        Refunded,
        /// <summary>Paid too late or twice; a person must refund it.</summary>
        RefundRequired,
        /// <summary>The notification does not match any payment we expect. Nothing was changed.</summary>
        Rejected
    }

    public interface IPaymentSettlementService
    {
        /// <summary>Applies one verified gateway notification. Safe to call again with the same notification.</summary>
        Task<SettlementOutcome> ApplyAsync(PaymentEvent evt, CancellationToken ct);
    }

    public record PaidOrder(Guid OrderId, string ClientId, bool IsPickup, IReadOnlyList<Guid> ProductIds);

    /// <summary>Everything that happens after the payment is saved. A failure here never undoes the payment.</summary>
    public interface IPostPaymentEngine
    {
        Task RunAsync(PaidOrder order, CancellationToken ct);
    }

    /// <summary>
    /// Decides what a gateway notification means for the order. Notifications are repeated and can arrive in any
    /// order, so every rule here is idempotent, and everything for one order happens under one lock.
    /// </summary>
    public class PaymentSettlementService : IPaymentSettlementService
    {
        private readonly IPaymentStore _store;
        private readonly IPaymentGatewayFactory _gateways;
        private readonly IPostPaymentEngine _afterPayment;
        private readonly IEventPublisherService _events;
        private readonly ISqlLockManager _locks;
        private readonly TimeProvider _clock;
        private readonly ILogger<PaymentSettlementService> _logger;

        public PaymentSettlementService(IPaymentStore store, IPaymentGatewayFactory gateways, IPostPaymentEngine afterPayment,
            IEventPublisherService events, ISqlLockManager locks, TimeProvider clock, ILogger<PaymentSettlementService> logger)
        {
            _store = store;
            _gateways = gateways;
            _afterPayment = afterPayment;
            _events = events;
            _locks = locks;
            _clock = clock;
            _logger = logger;
        }

        private DateTime Now => _clock.GetUtcNow().UtcDateTime;

        public async Task<SettlementOutcome> ApplyAsync(PaymentEvent evt, CancellationToken ct)
        {
            if (evt.Kind == PaymentEventKind.Ignored) return SettlementOutcome.Ignored;

            await using var orderLock = await _locks.AcquireLockAsync($"Payment-{evt.OrderId}", "Exclusive", 15000);

            var order = await _store.GetOrderAsync(evt.OrderId, ct);
            var payment = order?.Payment;
            if (order is null || payment is null)
            {
                // Answering with an error would only make the gateway retry for days.
                _logger.LogError("{Provider} reported {Kind} for unknown order {OrderId} (transaction {Transaction})",
                    evt.Provider, evt.Kind, evt.OrderId, evt.TransactionId);
                return SettlementOutcome.Rejected;
            }

            return evt.Kind switch
            {
                PaymentEventKind.Succeeded => await OnSucceededAsync(order, payment, evt, ct),
                PaymentEventKind.Failed => await OnFailedAsync(order, payment, evt, ct),
                PaymentEventKind.Canceled => await OnCanceledAsync(payment, evt, ct),
                PaymentEventKind.Refunded => await OnRefundedAsync(payment, evt, ct),
                _ => SettlementOutcome.Ignored
            };
        }

        private async Task<SettlementOutcome> OnSucceededAsync(Order order, Payment payment, PaymentEvent evt, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(evt.TransactionId))
            {
                _logger.LogError("{Provider} reported a payment without a transaction id for order {OrderId}", evt.Provider, order.Id);
                return SettlementOutcome.Rejected;
            }

            // The amount in the notification is the amount that moved. It must be what we asked for.
            if (evt.AmountMinor != Money.ToMinor(payment.Amount, payment.Currency)
                || !string.Equals(evt.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogCritical("Amount mismatch for order {OrderId}: expected {Expected} {Currency}, {Provider} reported {Reported} {ReportedCurrency} (transaction {Transaction})",
                    order.Id, Money.ToMinor(payment.Amount, payment.Currency), payment.Currency, evt.Provider, evt.AmountMinor, evt.Currency, evt.TransactionId);
                return SettlementOutcome.Rejected;
            }

            // Same notification again.
            if (string.Equals(payment.ProviderTransactionId, evt.TransactionId, StringComparison.Ordinal))
                return SettlementOutcome.AlreadySettled;

            // A second, different transaction for an order that is already paid: the customer paid twice.
            if (payment.Status is PaymentStatus.Completed or PaymentStatus.Refunded or PaymentStatus.RefundRequired)
            {
                _logger.LogCritical("Order {OrderId} was paid twice: {First} and {Second} via {Provider}",
                    order.Id, payment.ProviderTransactionId, evt.TransactionId, evt.Provider);
                return await RefundOnlyTheDuplicateAsync(evt, ct);
            }

            // Too late: the order expired or was cancelled while the customer was paying.
            if (order.Status != OrderStatus.Pending)
            {
                _logger.LogError("Order {OrderId} is {Status} but {Provider} reported a payment ({Transaction})",
                    order.Id, order.Status, evt.Provider, evt.TransactionId);
                payment.MarkRefundRequired(evt.TransactionId, Now);
                var outcome = await TryRefundAsync(evt, ct) ? SettlementOutcome.Refunded : SettlementOutcome.RefundRequired;
                if (outcome == SettlementOutcome.Refunded) payment.MarkRefunded(Now);
                await _store.SaveChangesAsync(ct);
                return outcome;
            }

            // Paid in time: take the stock out for good, confirm the order, record the payment.
            foreach (var item in order.Items)
            {
                item.Inventory.Confirm(item.Quantity);
                if (item.Reservation is not null) item.Reservation.Status = ReservationStatus.Completed;
            }
            var isPickup = order is PickUpOrder;
            order.ChangeStatus(isPickup ? OrderStatus.WaitingForPickup : OrderStatus.Confirmed);
            payment.Complete(evt.TransactionId, Now);
            await _store.SaveChangesAsync(ct);

            _logger.LogInformation("Order {OrderId} paid via {Provider} (transaction {Transaction})", order.Id, evt.Provider, evt.TransactionId);
            await _afterPayment.RunAsync(new PaidOrder(order.Id, order.ClientId!, isPickup,
                order.Items.Select(i => i.ProductId).Distinct().ToList()), ct);
            return SettlementOutcome.Settled;
        }

        private async Task<SettlementOutcome> OnFailedAsync(Order order, Payment payment, PaymentEvent evt, CancellationToken ct)
        {
            // Old sessions and settled payments are none of our business any more.
            if (!payment.IsOpen || !payment.IsForSession(evt.ProviderReference)) return SettlementOutcome.Ignored;

            // Not final: the customer may retry on the same page, and the order stays reserved until it expires.
            payment.RecordFailedAttempt(evt.FailureReason, Now);
            await _store.SaveChangesAsync(ct);

            try
            {
                await _events.PublishPaymentStatusChanged(order.Id, order.ClientId!, "failed",
                    "The payment did not go through. You can try again.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not notify the client about the failed payment of order {OrderId}", order.Id);
            }
            return SettlementOutcome.AttemptFailed;
        }

        private async Task<SettlementOutcome> OnCanceledAsync(Payment payment, PaymentEvent evt, CancellationToken ct)
        {
            if (!payment.IsOpen || !payment.IsForSession(evt.ProviderReference)) return SettlementOutcome.Ignored;
            payment.Cancel(Now);
            await _store.SaveChangesAsync(ct);
            return SettlementOutcome.SessionCancelled;
        }

        private async Task<SettlementOutcome> OnRefundedAsync(Payment payment, PaymentEvent evt, CancellationToken ct)
        {
            // A refund made in the provider's dashboard.
            if (payment.Status != PaymentStatus.Completed
                || !string.Equals(payment.ProviderTransactionId, evt.TransactionId, StringComparison.Ordinal))
                return SettlementOutcome.Ignored;

            payment.MarkRefunded(Now);
            await _store.SaveChangesAsync(ct);
            return SettlementOutcome.Refunded;
        }

        private async Task<SettlementOutcome> RefundOnlyTheDuplicateAsync(PaymentEvent evt, CancellationToken ct) =>
            await TryRefundAsync(evt, ct) ? SettlementOutcome.Refunded : SettlementOutcome.RefundRequired;

        private async Task<bool> TryRefundAsync(PaymentEvent evt, CancellationToken ct)
        {
            if (!_gateways.TryForProvider(evt.Provider, out var gateway)) return false;
            try
            {
                var result = await gateway.RefundAsync(new RefundRequest(evt.Provider, evt.ProviderReference, evt.TransactionId!,
                    evt.AmountMinor, evt.Currency ?? string.Empty, "Payment arrived for an order that could not be fulfilled.",
                    $"refund-{evt.TransactionId}"), ct);
                if (!result.Succeeded)
                    _logger.LogCritical("Refund of {Transaction} via {Provider} failed and must be done by hand: {Error}",
                        evt.TransactionId, evt.Provider, result.Error);
                return result.Succeeded;
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "Refund of {Transaction} via {Provider} failed and must be done by hand", evt.TransactionId, evt.Provider);
                return false;
            }
        }
    }
}
