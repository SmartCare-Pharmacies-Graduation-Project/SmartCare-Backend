using MediatR;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.Enums;

namespace SmartCare.Application.Features.Payments
{
    // ── Customer ───────────────────────────────────────────
    public record GetPaymentMethodsQuery() : IRequest<Response<List<PaymentMethodDto>>>;
    public record CreatePaymentSessionCommand(string ClientId, Guid OrderId, PaymentChannel Channel) : IRequest<Response<PaymentSessionDto>>;
    public record GetPaymentStatusQuery(string ClientId, Guid OrderId) : IRequest<Response<PaymentStatusDto>>;

    // ── Gateways (server to server) ────────────────────────
    public enum WebhookOutcome { Accepted, Rejected, ProviderUnavailable }
    public record ProcessPaymentWebhookCommand(PaymentMethod Provider, WebhookRequest Request) : IRequest<WebhookOutcome>;

    // ── Operations ─────────────────────────────────────────
    public record GetRefundRequiredPaymentsQuery() : IRequest<Response<List<RefundRequiredDto>>>;

    // ── DTOs ───────────────────────────────────────────────
    public record PaymentMethodDto(string Channel, string Provider, bool Available);

    /// <param name="ClientSecret">Card: pass it to Stripe.js / the Stripe SDK. Null for wallets.</param>
    /// <param name="PublishableKey">Card only.</param>
    /// <param name="CheckoutUrl">Wallet: open this page. Null for cards.</param>
    public record PaymentSessionDto(Guid OrderId, string Channel, string Provider, decimal Amount, string Currency,
        string? ClientSecret, string? PublishableKey, string? CheckoutUrl, DateTime ExpiresAt);

    /// <param name="PaymentStatus">Null until a payment was started for the order.</param>
    public record PaymentStatusDto(Guid OrderId, string OrderStatus, string? PaymentStatus, string? Channel, string? Provider,
        decimal Amount, string? Currency, int FailedAttempts, string? FailureReason, DateTime? UpdatedAt);

    public record RefundRequiredDto(Guid PaymentId, Guid OrderId, string Provider, decimal Amount, string Currency,
        string? TransactionId, DateTime? Since);
}
