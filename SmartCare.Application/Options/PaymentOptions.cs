namespace SmartCare.Application.Options
{
    /// <summary>The <c>Payments</c> section of appsettings.json.</summary>
    public class PaymentOptions
    {
        public const string Section = "Payments";

        /// <summary>ISO 4217 code used for every order. Must have two decimals (EGP, USD, EUR, SAR, AED...).</summary>
        public string Currency { get; set; } = "EGP";

        /// <summary>How long a payment page stays valid, and how long stock stays reserved while the customer pays.</summary>
        public int SessionMinutes { get; set; } = 30;

        public StripeOptions Stripe { get; set; } = new();
        public PaymobOptions Paymob { get; set; } = new();
    }

    /// <summary><c>Payments:Stripe</c>. Cards.</summary>
    public class StripeOptions
    {
        public bool Enabled { get; set; } = true;
        /// <summary>sk_test_... or sk_live_... (Dashboard, Developers, API keys).</summary>
        public string SecretKey { get; set; } = string.Empty;
        /// <summary>pk_test_... or pk_live_... Safe to send to the browser.</summary>
        public string PublishableKey { get; set; } = string.Empty;
        /// <summary>whsec_... (Dashboard, Developers, Webhooks, signing secret of the endpoint).</summary>
        public string WebhookSecret { get; set; } = string.Empty;
    }

    /// <summary><c>Payments:Paymob</c>. Mobile wallets, through the Intention API and Unified Checkout.</summary>
    public class PaymobOptions
    {
        public bool Enabled { get; set; } = true;
        public string BaseUrl { get; set; } = "https://accept.paymob.com";
        /// <summary>egy_sk_... Used server-side to create payment intentions.</summary>
        public string SecretKey { get; set; } = string.Empty;
        /// <summary>egy_pk_... Goes into the checkout link.</summary>
        public string PublicKey { get; set; } = string.Empty;
        /// <summary>Paymob dashboard, Settings, Account info, HMAC. Verifies that callbacks are really from Paymob.</summary>
        public string HmacSecret { get; set; } = string.Empty;
        /// <summary>Id of the "Mobile Wallet" integration (Developers, Payment Integrations).</summary>
        public long WalletIntegrationId { get; set; }
        /// <summary>Public https URL of <c>POST api/payments/webhooks/paymob</c>. Paymob calls it after every transaction.</summary>
        public string NotificationUrl { get; set; } = string.Empty;
        /// <summary>Where the customer's browser lands after paying (a page of the front end).</summary>
        public string RedirectionUrl { get; set; } = string.Empty;
        /// <summary>Paymob insists on a billing phone number; used when the customer has none on file.</summary>
        public string FallbackPhone { get; set; } = "01000000000";
        public int TimeoutSeconds { get; set; } = 15;
    }
}
