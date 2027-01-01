using Microsoft.Extensions.Options;
using SmartCare.Domain.Payments;

namespace SmartCare.Application.Options
{
    /// <summary>Stops the application at start-up, with a readable message, instead of failing on the first customer payment.</summary>
    public sealed class PaymentOptionsValidator : IValidateOptions<PaymentOptions>
    {
        public ValidateOptionsResult Validate(string? name, PaymentOptions o)
        {
            var errors = new List<string>();
            const string root = PaymentOptions.Section;

            if (string.IsNullOrWhiteSpace(o.Currency) || o.Currency.Length != 3 || !o.Currency.All(char.IsLetter))
                errors.Add($"{root}:Currency must be a 3 letter ISO code such as EGP.");
            else if (Money.DecimalPlaces(o.Currency) != 2)
                errors.Add($"{root}:Currency {o.Currency} is not supported: only two-decimal currencies are.");
            if (o.SessionMinutes is < 5 or > 1440) errors.Add($"{root}:SessionMinutes must be between 5 and 1440.");

            var s = o.Stripe;
            if (s.Enabled)
            {
                if (!StartsWith(s.SecretKey, "sk_", "rk_")) errors.Add($"{root}:Stripe:SecretKey must start with sk_ (or rk_).");
                if (!StartsWith(s.PublishableKey, "pk_")) errors.Add($"{root}:Stripe:PublishableKey must start with pk_.");
                if (!StartsWith(s.WebhookSecret, "whsec_")) errors.Add($"{root}:Stripe:WebhookSecret must start with whsec_.");
            }

            var p = o.Paymob;
            if (p.Enabled)
            {
                if (!IsAbsoluteUrl(p.BaseUrl, requireHttps: true)) errors.Add($"{root}:Paymob:BaseUrl must be an https URL.");
                if (string.IsNullOrWhiteSpace(p.SecretKey)) errors.Add($"{root}:Paymob:SecretKey is required.");
                if (string.IsNullOrWhiteSpace(p.PublicKey)) errors.Add($"{root}:Paymob:PublicKey is required.");
                if (string.IsNullOrWhiteSpace(p.HmacSecret)) errors.Add($"{root}:Paymob:HmacSecret is required.");
                if (p.WalletIntegrationId <= 0) errors.Add($"{root}:Paymob:WalletIntegrationId must be the id of your mobile wallet integration.");
                if (!IsAbsoluteUrl(p.NotificationUrl, requireHttps: true)) errors.Add($"{root}:Paymob:NotificationUrl must be a public https URL.");
                if (!IsAbsoluteUrl(p.RedirectionUrl, requireHttps: false)) errors.Add($"{root}:Paymob:RedirectionUrl must be an absolute URL.");
                if (p.TimeoutSeconds is < 1 or > 120) errors.Add($"{root}:Paymob:TimeoutSeconds must be between 1 and 120.");
            }

            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }

        private static bool StartsWith(string? value, params string[] prefixes) =>
            !string.IsNullOrWhiteSpace(value) && prefixes.Any(p => value.StartsWith(p, StringComparison.Ordinal));

        private static bool IsAbsoluteUrl(string? value, bool requireHttps) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (!requireHttps && uri.Scheme == Uri.UriSchemeHttp));
    }
}
