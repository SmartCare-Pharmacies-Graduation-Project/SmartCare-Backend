using System.Text.Json;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Payments;

namespace SmartCare.InfraStructure.ExternalServices.Payments.Paymob
{
    /// <summary>Turns a Paymob callback into a provider-neutral <see cref="PaymentEvent"/>.</summary>
    public static class PaymobWebhookParser
    {
        public static WebhookParseResult Parse(string body, string? hmac, string hmacSecret)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return WebhookParseResult.Invalid("The body is not valid JSON.");
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return WebhookParseResult.Invalid("Unexpected body.");

                // The same URL also receives saved-card tokens. They carry no payment, so they are ignored.
                if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                    && !string.Equals(type.GetString(), "TRANSACTION", StringComparison.OrdinalIgnoreCase))
                    return WebhookParseResult.Of(PaymentEvent.Ignored(PaymentMethod.Paymob));

                if (!root.TryGetProperty("obj", out var transaction) || transaction.ValueKind != JsonValueKind.Object)
                    return WebhookParseResult.Invalid("There is no transaction in the body.");

                if (!PaymobHmac.Verify(transaction, hmac, hmacSecret))
                    return WebhookParseResult.Invalid("The signature is missing or wrong.");

                // From here on the data is trusted.
                var reference = Text(transaction, "order", "merchant_order_id");
                if (!PaymentReference.TryParse(reference, out var orderId, out var attempt))
                    return WebhookParseResult.Of(PaymentEvent.Ignored(PaymentMethod.Paymob)); // not one of our orders

                var kind = Classify(transaction);
                var failure = kind == PaymentEventKind.Failed
                    ? Text(transaction, "data", "message") ?? Text(transaction, "txn_response_code")
                    : null;

                return WebhookParseResult.Of(new PaymentEvent(kind, PaymentMethod.Paymob, orderId, attempt, reference!,
                    Text(transaction, "id"), Number(transaction, "amount_cents"), Text(transaction, "currency"), failure));
            }
        }

        private static PaymentEventKind Classify(JsonElement t)
        {
            if (Flag(t, "is_refunded") || Flag(t, "is_voided")) return PaymentEventKind.Refunded;
            if (Flag(t, "pending")) return PaymentEventKind.Ignored;                     // the customer has not finished
            if (Flag(t, "success"))
                return Flag(t, "is_auth") && !Flag(t, "is_capture")
                    ? PaymentEventKind.Ignored                                           // authorised, not captured yet
                    : PaymentEventKind.Succeeded;
            return PaymentEventKind.Failed;
        }

        private static bool Flag(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        private static long Number(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

        private static string? Text(JsonElement e, params string[] path)
        {
            foreach (var part in path)
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out e)) return null;

            return e.ValueKind switch
            {
                JsonValueKind.String => string.IsNullOrWhiteSpace(e.GetString()) ? null : e.GetString(),
                JsonValueKind.Number => e.GetRawText(),
                _ => null
            };
        }
    }
}
