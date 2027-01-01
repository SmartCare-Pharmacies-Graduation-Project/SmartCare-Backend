using SmartCare.Application.ExternalServiceInterfaces.Payments;

namespace SmartCare.InfraStructure.ExternalServices.Payments.Stripe
{
    public static class StripeEventMapper
    {
        public const string OrderIdKey = "orderId";
        public const string AttemptKey = "attempt";

        public static PaymentEventKind Map(string? eventType) => eventType switch
        {
            "payment_intent.succeeded" => PaymentEventKind.Succeeded,
            // Not final: the customer can try another card on the same intent.
            "payment_intent.payment_failed" => PaymentEventKind.Failed,
            "payment_intent.canceled" => PaymentEventKind.Canceled,
            _ => PaymentEventKind.Ignored
        };
    }
}
