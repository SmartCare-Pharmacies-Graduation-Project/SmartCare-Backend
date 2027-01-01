using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Options;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using Stripe;

namespace SmartCare.InfraStructure.ExternalServices.Payments.Stripe
{
    /// <summary>Card payments through Stripe PaymentIntents.</summary>
    public class StripeGateway : IPaymentGateway
    {
        private readonly PaymentOptions _options;
        private readonly PaymentIntentService _intents;
        private readonly RefundService _refunds;
        private readonly ILogger<StripeGateway> _logger;

        public StripeGateway(IOptions<PaymentOptions> options, ILogger<StripeGateway> logger)
        {
            _options = options.Value;
            _logger = logger;
            // A client per gateway instead of the global StripeConfiguration.ApiKey.
            var client = new StripeClient(_options.Stripe.SecretKey);
            _intents = new PaymentIntentService(client);
            _refunds = new RefundService(client);
        }

        public SmartCare.Domain.Enums.PaymentMethod Provider  => SmartCare.Domain.Enums.PaymentMethod.Stripe;
        public PaymentChannel Channel => PaymentChannel.Card;

        public async Task<PaymentSession> CreateSessionAsync(PaymentSessionRequest request, CancellationToken ct)
        {
            var create = new PaymentIntentCreateOptions
            {
                Amount = request.AmountMinor,
                Currency = request.Currency.ToLowerInvariant(),
                PaymentMethodTypes = new List<string> { "card" },      // cards only; wallets go through Paymob
                Description = request.Description,
                ReceiptEmail = request.Customer.Email,
                Metadata = new Dictionary<string, string>
                {
                    [StripeEventMapper.OrderIdKey] = request.OrderId.ToString(),
                    [StripeEventMapper.AttemptKey] = request.Attempt.ToString()
                }
            };

            try
            {
                // The key makes a retry after a timeout return the same intent instead of a second one.
                var intent = await _intents.CreateAsync(create,
                    new RequestOptions { IdempotencyKey = $"pi-{request.Reference}" }, ct);
                return Describe(intent.Id, intent.ClientSecret);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning("Stripe refused the payment intent for {Reference}: {Code}", request.Reference, ex.StripeError?.Code);
                throw new PaymentGatewayException("Stripe", ex.StripeError?.Message ?? ex.Message, ex);
            }
        }

        public PaymentSession Describe(string providerReference, string clientToken) =>
            new(Provider, Channel, providerReference, clientToken, null, _options.Stripe.PublishableKey);

        public async Task<CancelOutcome> CancelSessionAsync(string providerReference, CancellationToken ct)
        {
            try
            {
                await _intents.CancelAsync(providerReference,
                    new PaymentIntentCancelOptions { CancellationReason = "abandoned" }, cancellationToken: ct);
                return CancelOutcome.Cancelled;
            }
            catch (StripeException ex) when (ex.StripeError?.Code == "payment_intent_unexpected_state")
            {
                // Too late to cancel. Find out why: already cancelled, or money is on its way?
                var current = await _intents.GetAsync(providerReference, cancellationToken: ct);
                return current.Status is "succeeded" or "processing" or "requires_capture"
                    ? CancelOutcome.PaidOrProcessing
                    : CancelOutcome.NothingToCancel;
            }
            catch (StripeException ex)
            {
                throw new PaymentGatewayException("Stripe", ex.StripeError?.Message ?? ex.Message, ex);
            }
        }

        public WebhookParseResult ParseWebhook(WebhookRequest request)
        {
            request.Headers.TryGetValue("Stripe-Signature", out var signature);
            if (string.IsNullOrWhiteSpace(signature)) return WebhookParseResult.Invalid("The Stripe-Signature header is missing.");

            Event stripeEvent;
            try
            {
                stripeEvent = EventUtility.ConstructEvent(request.Body, signature, _options.Stripe.WebhookSecret,
                    throwOnApiVersionMismatch: false);
            }
            catch (StripeException)
            {
                return WebhookParseResult.Invalid("The signature is wrong or too old.");
            }

            var kind = StripeEventMapper.Map(stripeEvent.Type);
            if (kind == PaymentEventKind.Ignored || stripeEvent.Data.Object is not PaymentIntent intent)
                return WebhookParseResult.Of(PaymentEvent.Ignored(Provider));

            if (!intent.Metadata.TryGetValue(StripeEventMapper.OrderIdKey, out var order) || !Guid.TryParse(order, out var orderId)
                || !intent.Metadata.TryGetValue(StripeEventMapper.AttemptKey, out var attemptText) || !int.TryParse(attemptText, out var attempt))
                return WebhookParseResult.Of(PaymentEvent.Ignored(Provider));      // an intent that is not ours

            var amount = kind == PaymentEventKind.Succeeded ? intent.AmountReceived : intent.Amount;
            return WebhookParseResult.Of(new PaymentEvent(kind, Provider, orderId, attempt, intent.Id, intent.Id,
                amount, intent.Currency, intent.LastPaymentError?.Message));
        }

        public async Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct)
        {
            try
            {
                var refund = await _refunds.CreateAsync(
                    new RefundCreateOptions { PaymentIntent = request.TransactionId, Amount = request.AmountMinor, Reason = "requested_by_customer" },
                    new RequestOptions { IdempotencyKey = request.IdempotencyKey }, ct);
                return RefundResult.Ok(refund.Id);
            }
            catch (StripeException ex)
            {
                return RefundResult.Failed(ex.StripeError?.Message ?? ex.Message);
            }
        }
    }
}
