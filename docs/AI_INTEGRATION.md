# AI service integration

The backend talks to the **AI-MicroService** (Python/Flask, v1.1) over REST. Client: `AiCoreService`
(`SmartCare.InfraStructure/ExternalServices/AiServices.cs`), contract: `IAiServices`.

## Configuration
```json
"AiCore": { "BaseUrl": "https://ai.example.com/", "ApiKey": "<key>", "TimeoutSeconds": 30, "TriggerSync": false }
```
| Key | Meaning |
|---|---|
| `BaseUrl` | required, must end with `/` |
| `ApiKey` | sent as `X-Api-Key`. Must match one entry of the AI service's `API_KEYS` (plain or `sha256:` hashed). Needed once the AI service turns on its `api_auth` flag |
| `TimeoutSeconds` | per call, default 30 |
| `TriggerSync` | `true` registers an hourly Hangfire job that calls `POST /sync`. Leave `false` unless the AI service runs with the `manual_sync` flag on and its own scheduler off |

## Capabilities
| Backend use | AI endpoint | Notes |
|---|---|---|
| Product search | `POST /semantic-search` | non-medical queries return 400, surfaced as a validation error |
| Voice search | `POST /voice-search` | multipart `file`, `top_k` |
| Similar products | `POST /similarity/find` | ids come back as strings, compared as GUIDs |
| Interaction screening | `POST /contradictions/check` | MR-GNN model, see below |
| Drug chat | `POST /chat` | JSON, or multipart with an `audio` file |
| Package photo | `POST /extract-drug` | |
| Readiness | `GET /health/ready` | `IAiServices.IsReadyAsync` |
| Catalogue refresh | `POST /sync` | optional, see `TriggerSync` |

## Interaction screening
`GetContradictionsFromUserHistory` combines two layers:
1. **Curated rules** in the `Contradictions` table. They always win.
2. **MR-GNN predictions** for the remaining purchases, reported with `Source = "AI"`, a `Probability`
   and a `SeverityLevel` derived from it (>= 0.85 is 3, >= 0.70 is 2, else 1).

The model's `confidence` field says how sure it is, not how severe the interaction is, so it is not used for severity.

Important limits:
- The model only scores products that have a **`Smiles`** value. Others are skipped silently, so an empty result means
  "none predicted", never "safe". The response message says so.
- If the model is not loaded (503), the service is down, or it is rate limiting, the request still succeeds with the
  curated results and a message that automated screening was unavailable.
- It is advisory only and is not clinical advice.

### Filling in `Smiles`
`Products.Smiles` (nvarchar(2000), nullable) is new. The AI service selects this column during sync, so **the
migration must be applied before the AI service syncs**, or its sync fails. Set it per product through the
create/update product endpoints (`smiles`). Existing products need a one-off backfill.

## Errors
| AI answer | Backend exception | Client sees |
|---|---|---|
| 400, 413 | `AiCoreValidationException` | 400 |
| 503 (flag off or model missing) | `AiCoreFeatureDisabledException` | 503 |
| 429 | `AiCoreRateLimitedException` | 503 + `Retry-After` |
| 401, 403 | `AiCoreException` (critical log: wrong `ApiKey`) | 503 |
| 409 on sync | treated as success | none |
| timeout, network, 5xx, bad body | `AiCoreException` | 503 |

Retries (2, exponential) apply only to JSON calls that are safe to repeat, not uploads or chat. A circuit breaker opens
after 5 consecutive transport failures for 30 s. Queries, questions and ingredients are never logged (health data).

## Rolling out
1. Deploy the backend migration `AddProductSmiles`.
2. Deploy the AI service, set its `API_KEYS`, then turn on `api_auth` and `rate_limiting`.
3. Set `AiCore:ApiKey` in the backend secret and redeploy.
4. Backfill `Smiles`, then run an AI `full` sync.
