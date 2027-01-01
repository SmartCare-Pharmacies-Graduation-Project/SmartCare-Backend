using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Payments;

namespace SmartCare.Application.ExternalServiceInterfaces.Payments
{
    /// <summary>One payment provider. Stripe serves cards, Paymob serves mobile wallets.</summary>
    public interface IPaymentGateway
    {
        PaymentMethod Provider { get; }
        PaymentChannel Channel { get; }

        Task<PaymentSession> CreateSessionAsync(PaymentSessionRequest request, CancellationToken ct);

        /// <summary>Rebuilds what the client needs to resume a session that was already created.</summary>
        PaymentSession Describe(string providerReference, string clientToken);

        Task<CancelOutcome> CancelSessionAsync(string providerReference, CancellationToken ct);

        /// <summary>Verifies the signature and turns the provider's notification into a neutral event. Never throws on bad input.</summary>
        WebhookParseResult ParseWebhook(WebhookRequest request);

        Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct);
    }

    public interface IPaymentGatewayFactory
    {
        bool TryForChannel(PaymentChannel channel, out IPaymentGateway gateway);
        bool TryForProvider(PaymentMethod provider, out IPaymentGateway gateway);
        IReadOnlyList<PaymentChannelInfo> Describe();
    }

    public record PaymentChannelInfo(PaymentChannel Channel, string Provider, bool Available);

    public record PaymentSessionRequest(Guid OrderId, int Attempt, decimal Amount, string Currency,
        PaymentCustomer Customer, string Description)
    {
        public string Reference => PaymentReference.Format(OrderId, Attempt);
        public long AmountMinor => Money.ToMinor(Amount, Currency);
    }

    /// <param name="ProviderReference">What is stored on the payment to recognise this session later.</param>
    /// <param name="ClientToken">Stripe client secret, or Paymob client secret.</param>
    /// <param name="CheckoutUrl">Where to send the customer (Paymob). Null for Stripe, which uses the client secret in the app.</param>
    /// <param name="PublishableKey">Stripe only.</param>
    public record PaymentSession(PaymentMethod Provider, PaymentChannel Channel, string ProviderReference,
        string ClientToken, string? CheckoutUrl, string? PublishableKey);

    public enum CancelOutcome
    {
        Cancelled,
        /// <summary>Already cancelled or the provider cannot cancel (Paymob). Nothing more to do.</summary>
        NothingToCancel,
        /// <summary>The customer already paid or the payment is being processed. Do not start another one.</summary>
        PaidOrProcessing
    }

    public record WebhookRequest(string Body, IReadOnlyDictionary<string, string> Headers, IReadOnlyDictionary<string, string> Query);

    public enum PaymentEventKind { Ignored, Succeeded, Failed, Canceled, Refunded }

    /// <param name="ProviderReference">Identifies the session: matches <c>Payment.ProviderReferenceId</c>.</param>
    public record PaymentEvent(PaymentEventKind Kind, PaymentMethod Provider, Guid OrderId, int Attempt,
        string ProviderReference, string? TransactionId, long AmountMinor, string? Currency, string? FailureReason)
    {
        public static PaymentEvent Ignored(PaymentMethod provider) =>
            new(PaymentEventKind.Ignored, provider, Guid.Empty, 0, string.Empty, null, 0, null, null);
    }

    /// <param name="IsAuthentic">False when the signature is missing or wrong. The caller must answer 401.</param>
    public record WebhookParseResult(bool IsAuthentic, string? Error, PaymentEvent? Event)
    {
        public static WebhookParseResult Invalid(string error) => new(false, error, null);
        public static WebhookParseResult Of(PaymentEvent evt) => new(true, null, evt);
    }

    public record RefundRequest(PaymentMethod Provider, string ProviderReference, string TransactionId,
        long AmountMinor, string Currency, string Reason, string IdempotencyKey);

    public record RefundResult(bool Succeeded, string? RefundId, string? Error)
    {
        public static RefundResult Ok(string refundId) => new(true, refundId, null);
        public static RefundResult Failed(string error) => new(false, null, error);
    }
}
