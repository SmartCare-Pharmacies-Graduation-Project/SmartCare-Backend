using System.Text.Json;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Options;

namespace SmartCare.InfraStructure.ExternalServices.Payments.Paymob
{
    /// <summary>Builds the body of <c>POST /v1/intention/</c> and the checkout link. No I/O, so it is easy to test.</summary>
    public static class PaymobIntentionBuilder
    {
        private const string NotAvailable = "NA";

        public static string BuildBody(PaymentSessionRequest request, PaymobOptions paymob, int sessionMinutes)
        {
            var customer = request.Customer;
            var first = Or(customer.FirstName, "Customer");
            var last = Or(customer.LastName, NotAvailable);
            var email = Or(customer.Email, "no-reply@smartcare.local");
            var phone = Or(customer.Phone, paymob.FallbackPhone);
            var name = $"SmartCare order {request.OrderId:N}"[..24];

            var body = new Dictionary<string, object?>
            {
                ["amount"] = request.AmountMinor,
                ["currency"] = request.Currency.ToUpperInvariant(),
                ["payment_methods"] = new[] { paymob.WalletIntegrationId },
                // Paymob requires the items to add up to the amount.
                ["items"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["name"] = name, ["amount"] = request.AmountMinor, ["description"] = request.Description, ["quantity"] = 1
                    }
                },
                ["billing_data"] = new Dictionary<string, object?>
                {
                    ["first_name"] = first, ["last_name"] = last, ["email"] = email, ["phone_number"] = phone,
                    ["apartment"] = NotAvailable, ["floor"] = NotAvailable, ["street"] = NotAvailable,
                    ["building"] = NotAvailable, ["city"] = NotAvailable, ["state"] = NotAvailable, ["country"] = "EG"
                },
                ["customer"] = new Dictionary<string, object?>
                {
                    ["first_name"] = first, ["last_name"] = last, ["email"] = email
                },
                // Comes back as order.merchant_order_id in the callback. Must be new for every attempt.
                ["special_reference"] = request.Reference,
                ["notification_url"] = paymob.NotificationUrl,
                ["redirection_url"] = paymob.RedirectionUrl,
                ["expiration"] = sessionMinutes * 60
            };
            return JsonSerializer.Serialize(body);
        }

        public static string CheckoutUrl(PaymobOptions paymob, string clientSecret) =>
            $"{paymob.BaseUrl.TrimEnd('/')}/unifiedcheckout/?publicKey={Uri.EscapeDataString(paymob.PublicKey)}" +
            $"&clientSecret={Uri.EscapeDataString(clientSecret)}";

        private static string Or(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }
}
