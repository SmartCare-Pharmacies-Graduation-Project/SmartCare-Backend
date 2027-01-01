using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Options;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;

namespace SmartCare.InfraStructure.ExternalServices.Payments.Paymob
{
    /// <summary>Mobile wallets through Paymob's Intention API and Unified Checkout.</summary>
    public class PaymobGateway : IPaymentGateway
    {
        private readonly HttpClient _http;
        private readonly PaymentOptions _options;
        private readonly ILogger<PaymobGateway> _logger;

        public PaymobGateway(HttpClient http, IOptions<PaymentOptions> options, ILogger<PaymobGateway> logger)
        {
            _http = http;
            _options = options.Value;
            _logger = logger;
        }

        private PaymobOptions Settings => _options.Paymob;

        public PaymentMethod Provider => PaymentMethod.Paymob;
        public PaymentChannel Channel => PaymentChannel.Wallet;

        public async Task<PaymentSession> CreateSessionAsync(PaymentSessionRequest request, CancellationToken ct)
        {
            var body = PaymobIntentionBuilder.BuildBody(request, Settings, _options.SessionMinutes);
            using var message = new HttpRequestMessage(HttpMethod.Post, "v1/intention/")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Token", Settings.SecretKey);

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(message, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new PaymentGatewayException("Paymob", "The request failed or timed out.", ex);
            }

            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Paymob refused the intention for {Reference}: HTTP {Status}", request.Reference, (int)response.StatusCode);
                    throw new PaymentGatewayException("Paymob", $"HTTP {(int)response.StatusCode}: {Truncate(text)}");
                }

                string? secret;
                try
                {
                    using var json = JsonDocument.Parse(text);
                    secret = json.RootElement.TryGetProperty("client_secret", out var s) ? s.GetString() : null;
                }
                catch (JsonException ex)
                {
                    throw new PaymentGatewayException("Paymob", "The response was not valid JSON.", ex);
                }

                if (string.IsNullOrWhiteSpace(secret))
                    throw new PaymentGatewayException("Paymob", "The response had no client_secret.");

                return Describe(request.Reference, secret);
            }
        }

        public PaymentSession Describe(string providerReference, string clientToken) =>
            new(Provider, Channel, providerReference, clientToken,
                PaymobIntentionBuilder.CheckoutUrl(Settings, clientToken), null);

        // An unpaid intention simply expires (see "expiration"); Paymob has no call to cancel it.
        public Task<CancelOutcome> CancelSessionAsync(string providerReference, CancellationToken ct) =>
            Task.FromResult(CancelOutcome.NothingToCancel);

        public WebhookParseResult ParseWebhook(WebhookRequest request)
        {
            request.Query.TryGetValue("hmac", out var hmac);
            return PaymobWebhookParser.Parse(request.Body, hmac, Settings.HmacSecret);
        }

        public Task<RefundResult> RefundAsync(RefundRequest request, CancellationToken ct) =>
            Task.FromResult(RefundResult.Failed("Paymob refunds are issued from the Paymob dashboard."));

        private static string Truncate(string text) => text.Length <= 300 ? text : text[..300];
    }
}
