# Payments

Cards are paid through **Stripe**, mobile wallets through **Paymob**, and cash on delivery or at the pharmacy counter
needs no gateway.

| Channel | Provider | How the customer pays |
|---|---|---|
| `Card` | Stripe | The app shows Stripe's card form using the `clientSecret`. |
| `Wallet` | Paymob | The customer is sent to Paymob's checkout page (`checkoutUrl`) and picks their wallet there. |
| `Cash` | none | Marked on the order; collected by the rider or at the counter. |

## Design
| Piece | Role | Pattern |
|---|---|---|
| `IPaymentGateway` (`StripeGateway`, `PaymobGateway`) | create / resume / cancel a session, verify and translate webhooks, refund | Strategy, adapter |
| `IPaymentGatewayFactory` | finds the gateway for a channel; a disabled gateway is simply absent | Factory |
| `PaymentRouting` | the single place that says card is Stripe and wallet is Paymob | — |
| `Payment` (entity) | one per order; state changes go through methods that reject illegal moves | Aggregate with a state machine |
| `PaymentSessionService` | opens or resumes a payment page, holds the stock meanwhile | Service |
| `PaymentSettlementService` | applies a verified gateway notification to the order, idempotently | Idempotent consumer |
| `PostPaymentEngine` | cart reset, emails, notifications: cannot undo a payment | Post-commit side effects |
| `IPaymentStore` | persistence port, so the logic is testable without a database | Ports and adapters |
| `PaymentOptions` + validator | typed settings, checked at start-up | Options pattern |

Gateway specifics (HMAC verification, request building, event mapping) live in small pure classes
(`PaymobHmac`, `PaymobWebhookParser`, `PaymobIntentionBuilder`, `StripeEventMapper`) so they are unit-tested without
the network.

## Flow
```
POST /api/payments/orders/{id}/sessions {channel}   ->  clientSecret | checkoutUrl
   customer pays on Stripe / Paymob
gateway -> POST /api/payments/webhooks/{stripe|paymob}   (signature checked)
   -> settlement: order Confirmed (or WaitingForPickup), stock deducted, payment Completed
app polls GET /api/payments/orders/{id}  until paymentStatus is Completed
```
The browser redirect after paying is **not** proof of payment. Only the verified webhook changes the order.

### Payment statuses
| Status | Meaning | Next |
|---|---|---|
| `Pending` | session open (failed card attempts keep it here) | Completed, Cancelled, or a new session |
| `Completed` | paid | Refunded |
| `Cancelled` | session closed (order changed, expired, or cash chosen) | new session, or Completed if the customer paid anyway |
| `RefundRequired` | money arrived for an order that cannot be fulfilled and the automatic refund failed | Refunded |
| `Refunded` | money returned | — |
| `Failed` | legacy; no longer produced by the gateway flow | — |

## API
Routes are generated into [API_REFERENCE.md](API_REFERENCE.md#payments). Details:

**Ways to pay** `GET /api/payments/methods`
```json
{ "data": [ { "channel": "Card", "provider": "Stripe", "available": true },
            { "channel": "Wallet", "provider": "Paymob", "available": true },
            { "channel": "Cash", "provider": "Cash", "available": true } ] }
```

**Open a payment page** `POST /api/payments/orders/{orderId}/sessions` body `{ "channel": "Card" }` (or `"Wallet"`)
```json
// Card
{ "data": { "orderId": "…", "channel": "Card", "provider": "Stripe", "amount": 149.5, "currency": "EGP",
            "clientSecret": "pi_…_secret_…", "publishableKey": "pk_test_…", "checkoutUrl": null,
            "expiresAt": "2026-12-31T10:30:00Z" } }
// Wallet
{ "data": { "channel": "Wallet", "provider": "Paymob", "clientSecret": null, "publishableKey": null,
            "checkoutUrl": "https://accept.paymob.com/unifiedcheckout/?publicKey=…&clientSecret=…", … } }
```
- Asking again while nothing changed **resumes** the same session. If the total changed, the page expired, or the
  channel differs, the old session is closed and a new attempt starts.
- While the customer pays, the stock reservation is extended by `SessionMinutes` plus two minutes.
- `400` not payable (order not pending, channel unavailable, cash), `404` not your order, `409` already paid or a payment is being processed, `503` provider error.

**Status** `GET /api/payments/orders/{orderId}` returns `orderStatus`, `paymentStatus` (null before any attempt), `channel`, `failedAttempts`, `failureReason`.
A failed card attempt is **not** final: the order stays open and the customer may retry.

**Cash** `POST /api/payments/orders/{orderId}/cash`. Closes an open card or wallet session first (refused with 400 if money is already on its way).

**Pharmacist** `POST /api/payments/offline` body `"<pickup code>"`, roles `PHARMACIST, DASHBOARD_ADMIN`.

**Admin** `GET /api/payments/admin/refund-required`: payments to refund by hand.

## Configuration
Section `Payments` (copy from [appsettings.example.json](appsettings.example.json)). Invalid settings stop the
application at start-up with the offending key named. Set `Enabled: false` on a gateway you do not use.

| Key | Where to find it |
|---|---|
| `Currency`, `SessionMinutes` | your choice; two-decimal currencies only |
| `Stripe:SecretKey` / `PublishableKey` | Stripe Dashboard, Developers, API keys |
| `Stripe:WebhookSecret` | Stripe Dashboard, Developers, Webhooks, your endpoint, Signing secret (`whsec_…`) |
| `Paymob:SecretKey` / `PublicKey` | Paymob Dashboard, Settings, Account info, API keys |
| `Paymob:HmacSecret` | Paymob Dashboard, Settings, Account info, HMAC |
| `Paymob:WalletIntegrationId` | Paymob Dashboard, Developers, Payment Integrations, your *Mobile Wallet* integration id |
| `Paymob:NotificationUrl` | `https://<api-host>/api/payments/webhooks/paymob` (must be public https) |
| `Paymob:RedirectionUrl` | a page of your front end; Paymob sends the customer there after paying |

### Gateway setup
**Stripe.** Create a webhook endpoint `https://<api-host>/api/payments/webhooks/stripe` subscribed to
`payment_intent.succeeded`, `payment_intent.payment_failed`, `payment_intent.canceled`. The old
`/api/payments/stripe-webhook` URL still works, so an existing endpoint needs no change.

**Paymob.** The notification URL is sent with every payment, so no dashboard callback is required; the wallet integration
must be active for your account. Paymob cannot reach `localhost`: use a tunnel (ngrok or similar) for local testing.

## Webhook behaviour
Every verified notification gets a `200`, except transient failures (database down), which return `500` so the gateway
retries. A bad or missing signature returns `401` and changes nothing.

| Situation | Result |
|---|---|
| Same notification delivered again | no change |
| Amount or currency differs from the payment | rejected, logged as **Critical** |
| Payment arrives after the order expired or was cancelled | refunded automatically (Stripe); otherwise `RefundRequired` |
| Customer paid twice | the duplicate is refunded (Stripe); otherwise logged **Critical** |
| Card declined | attempt counted, order stays open, customer told to retry |
| Customer paid a session we had closed, order still open | accepted |
| Notification for an unknown order or a reference that is not ours | ignored / logged |
| Paymob card-token callbacks | ignored |

Log lines to alert on (level **Critical**): `Amount mismatch`, `was paid twice`, `must be done by hand`.

## Upgrading from the previous payment code
1. **Settings.** `StripeSettings` and `Paymob` sections are replaced by `Payments` (see above). Update the `APPSETTINGS_PRODUCTION` secret.
2. **Database.** Apply migration `PaymentsV2` (new columns and a concurrency token on `Payment`).
3. **Endpoints.** `POST payments/{provider}/Purchase/{orderId}` is replaced by `POST payments/orders/{orderId}/sessions` with a `channel`; cash moved to `payments/orders/{orderId}/cash`. Webhook URLs keep working.
4. **Roles.** `payments/offline` required roles `Admin,Store`, which do not exist; it now requires `PHARMACIST` or `DASHBOARD_ADMIN`.
5. **Application no longer references Stripe.net**; gateways live in the infrastructure project.

### Defects fixed
- Any signed-in user could open payment sessions for, and cancel payments of, someone else's order.
- Paymob callbacks were accepted without verifying their signature unless a header happened to be present.
- A declined card marked the order as failed although Stripe lets the customer retry on the same payment.
- Retrying Paymob reused the same reference, which Paymob rejects; retries now use a new one each time.
- Choosing cash after starting a card payment crashed on a unique index, and the card session stayed live.
- A payment that arrived just after the expiry job ran was accepted with no refund and no trace.
- The stock reservation could expire while the customer was on the payment page.
- The webhook-sanitising bypass never matched the real route, so sanitisation could have altered signed bodies.
- Customer data in the Paymob request was hard-coded ("Guest User"); amounts were truncated instead of rounded.

## Testing
120 unit tests cover: money rounding, channel routing, the payment state machine, the settings validator, Paymob's
published HMAC example and tampering, every Paymob callback shape, request building, session opening/resuming/replacing,
every settlement rule in the table above, the webhook handler, and order expiry with payments.
The three highest-risk rules (amount check, signature field order, order ownership) were verified by breaking them on
purpose and confirming a test fails.

**Not covered by automated tests:** the Stripe adapter (`StripeGateway`) and the real HTTP call to Paymob. Exercise them
once against Stripe test mode and the Paymob test account before going live.

## Limits
- Paymob has no cancel or refund call in this integration: wallet refunds are made in the Paymob dashboard and shown as `RefundRequired` until then.
- One payment per order; a basket split between pharmacies is several orders, each paid on its own.
- The wallet number is entered on Paymob's page, not in the app.
- Only two-decimal currencies are supported. Check that your Stripe account can charge in the configured currency.
