using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmartCare.InfraStructure.ExternalServices.Payments.Paymob
{
    /// <summary>
    /// Verifies Paymob "transaction processed" callbacks. Paymob signs 20 fields of the <c>obj</c> element,
    /// concatenated in this exact order, with HMAC-SHA512 and the secret from the dashboard.
    /// Without this check anyone who knows the URL could mark an order as paid.
    /// </summary>
    public static class PaymobHmac
    {
        public static readonly string[] SignedFields =
        {
            "amount_cents", "created_at", "currency", "error_occured", "has_parent_transaction", "id",
            "integration_id", "is_3d_secure", "is_auth", "is_capture", "is_refunded", "is_standalone_payment",
            "is_voided", "order.id", "owner", "pending", "source_data.pan", "source_data.sub_type",
            "source_data.type", "success"
        };

        public static string Concatenate(JsonElement transaction)
        {
            var text = new StringBuilder();
            foreach (var path in SignedFields) text.Append(ValueAt(transaction, path));
            return text.ToString();
        }

        public static string Compute(string concatenated, string secret)
        {
            var hash = HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(concatenated));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static bool Verify(JsonElement transaction, string? received, string secret)
        {
            if (string.IsNullOrWhiteSpace(received) || string.IsNullOrEmpty(secret)) return false;

            var expected = Encoding.ASCII.GetBytes(Compute(Concatenate(transaction), secret));
            var actual = Encoding.ASCII.GetBytes(received.Trim().ToLowerInvariant());
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }

        // Booleans are "true"/"false", numbers keep their digits, null and missing fields are empty.
        private static string ValueAt(JsonElement root, string path)
        {
            var current = root;
            foreach (var part in path.Split('.'))
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part, out current))
                    return string.Empty;
            }

            return current.ValueKind switch
            {
                JsonValueKind.String => current.GetString() ?? string.Empty,
                JsonValueKind.Number => current.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => string.Empty
            };
        }
    }
}
