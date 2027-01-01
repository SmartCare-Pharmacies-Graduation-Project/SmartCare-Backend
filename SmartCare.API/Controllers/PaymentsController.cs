using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartCare.API.Helpers;
using SmartCare.Application.CQRs.Payments.Commands.MarkOrderPaymentAsCashCommand0;
using SmartCare.Application.CQRs.Payments.Commands.PayOfflineCommand;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Payments;
using SmartCare.Domain.Enums;
using Routes = SmartCare.API.Helpers.ApplicationRouting.Payments;

namespace SmartCare.API.Controllers
{
    public record CreatePaymentSessionRequest(PaymentChannel Channel);

    /// <summary>Card payments (Stripe), mobile wallet payments (Paymob) and cash.</summary>
    public class PaymentsController : MediatorController
    {
        private const int MaxWebhookBytes = 256 * 1024;

        public PaymentsController(IMediator mediator) : base(mediator) { }

        /// <summary>The ways to pay, and which are available right now.</summary>
        [Authorize, HttpGet(Routes.Methods)]
        public Task<IActionResult> Methods(CancellationToken ct) => Send(new GetPaymentMethodsQuery(), ct);

        /// <summary>
        /// Opens the payment page of an order. Card: use <c>clientSecret</c> and <c>publishableKey</c> with Stripe.
        /// Wallet: send the customer to <c>checkoutUrl</c>. Asking again resumes the open session.
        /// </summary>
        [Authorize, HttpPost(Routes.Sessions)]
        public Task<IActionResult> CreateSession(Guid orderId, CreatePaymentSessionRequest body, CancellationToken ct) =>
            Send(new CreatePaymentSessionCommand(UserId, orderId, body.Channel), ct);

        /// <summary>Where the payment of an order stands. Poll this after the customer returns from the payment page.</summary>
        [Authorize, HttpGet(Routes.Status)]
        public Task<IActionResult> Status(Guid orderId, CancellationToken ct) => Send(new GetPaymentStatusQuery(UserId, orderId), ct);

        /// <summary>Pay the order on delivery, or at the pharmacy counter.</summary>
        [Authorize, HttpPost(Routes.Cash)]
        public Task<IActionResult> Cash(Guid orderId, CancellationToken ct) =>
            Send(new MarkOrderPaymentAsCashCommand(orderId, UserId), ct);

        /// <summary>Pharmacist: hand over a pickup order against the customer's code and take the payment.</summary>
        [Authorize(Roles = "PHARMACIST,DASHBOARD_ADMIN"), HttpPost(Routes.Offline)]
        public async Task<IActionResult> PayOffline([FromBody] string pickupCode) =>
            ControllersHelperMethods.FinalResponse(await Mediator.Send(new PayOfflineCommand(pickupCode)));

        /// <summary>Payments that took money for orders that could not be fulfilled and still need a refund.</summary>
        [Authorize(Roles = "DASHBOARD_ADMIN"), HttpGet(Routes.RefundRequired)]
        public Task<IActionResult> RefundRequired(CancellationToken ct) => Send(new GetRefundRequiredPaymentsQuery(), ct);

        // ── Webhooks. Called by the gateways, so no sign-in; the signature is the proof. ──

        /// <summary>Stripe endpoint. Subscribe it to payment_intent.succeeded, payment_intent.payment_failed and payment_intent.canceled.</summary>
        [AllowAnonymous, HttpPost(Routes.StripeWebhook), HttpPost(Routes.StripeWebhookLegacy)]
        [RequestSizeLimit(MaxWebhookBytes)]
        public Task<IActionResult> StripeWebhook(CancellationToken ct) => Webhook(PaymentMethod.Stripe, ct);

        /// <summary>Paymob "transaction processed callback". Set it as notification_url (done automatically per payment).</summary>
        [AllowAnonymous, HttpPost(Routes.PaymobWebhook), HttpPost(Routes.PaymobWebhookLegacy)]
        [RequestSizeLimit(MaxWebhookBytes)]
        public Task<IActionResult> PaymobWebhook(CancellationToken ct) => Webhook(PaymentMethod.Paymob, ct);

        private async Task<IActionResult> Webhook(PaymentMethod provider, CancellationToken ct)
        {
            // The raw text is needed as received: the signature is computed over the exact bytes.
            string body;
            using (var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true))
                body = await reader.ReadToEndAsync(ct);

            var headers = Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
            var query = Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.OrdinalIgnoreCase);

            return await Mediator.Send(new ProcessPaymentWebhookCommand(provider, new WebhookRequest(body, headers, query)), ct) switch
            {
                WebhookOutcome.Accepted => Ok(new { received = true }),
                WebhookOutcome.Rejected => Unauthorized(),
                _ => NotFound()
            };
        }
    }
}
