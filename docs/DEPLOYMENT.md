# CI / CD and deployment

- `ci.yml`: build and test on every pull request and non-main push.
- `cd.yml`: on `main`, runs CI, checks migrations, publishes and Web Deploys to MonsterASP.NET.

## One-time setup
1. MonsterASP control panel, website, **Deploy**: enable **WebDeploy**.
2. GitHub, Settings, Secrets and variables, Actions. Add these secrets. The first four are in your
   `.publishSettings` file (never commit that file):

| Secret | Value |
|---|---|
| `WEBSITE_NAME` | `msdeploySite` |
| `SERVER_COMPUTER_NAME` | `https://` + `publishUrl` + `:8172` |
| `SERVER_USERNAME` | `userName` |
| `SERVER_PASSWORD` | `userPWD` |
| `APPSETTINGS_PRODUCTION` | your full `appsettings.json` as JSON **without comments**, including the block below |

```json
"Delivery": { "CodeSecret": "<32+ random characters>" },
"Ordering": { "MaxDeliveryRadiusKm": 25, "MaxParcelsPerCheckout": 3 },
"Payments": { "Currency": "EGP", "SessionMinutes": 30, "Stripe": { "Enabled": true, "SecretKey": "sk_…", "PublishableKey": "pk_…", "WebhookSecret": "whsec_…" }, "Paymob": { "Enabled": true, "SecretKey": "egy_sk_…", "PublicKey": "egy_pk_…", "HmacSecret": "…", "WalletIntegrationId": 0, "NotificationUrl": "https://<api>/api/payments/webhooks/paymob", "RedirectionUrl": "https://<app>/payment/result" } },
"Recommendations": { "MinSupportCount": 3 },
"AiCore":   { "BaseUrl": "<public URL of the AI service>/", "ApiKey": "<one of the AI service API_KEYS>", "TimeoutSeconds": 30, "TriggerSync": false }
```
3. Optional: repository variable `RUN_MIGRATIONS=true` to apply migrations from the pipeline (the database
   needs remote access enabled). Otherwise download the `migrations-sql` artifact and run it in WebMSSQL
   **before** the new version serves traffic. Add required reviewers to the `production` environment to get that pause.

## Before the first deployment
```bash
dotnet ef migrations add AdvancedDeliveryAndCheckout -p SmartCare.InfraStructure -s SmartCare.API
```
Commit the migration and back up the database.

Stop tracking secrets, and rotate every value that was ever pushed:
```bash
git rm --cached SmartCare.API/appsettings.json SmartCare.API/appsettings.Development.json
```

## Upgrade notes
- `create-online-order` and `create-pickup-order` are replaced by `checkout/options` and `checkout/place`.
- Expiry jobs scheduled by the old handlers will fail after deployment. Check the Hangfire dashboard for
  unpaid orders still holding stock.
- If Web Deploy reports locked files, see MonsterASP's "Files are locked during deployment" help page.

See [PAYMENTS.md](PAYMENTS.md) for the meaning of every payment key and [RECOMMENDATIONS.md](RECOMMENDATIONS.md) for the optional `Recommendations` tuning section.
