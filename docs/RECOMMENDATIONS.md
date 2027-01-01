# "People also buy" (FP-Growth)

Shows, on a product page, the products that customers most often bought together with it.

## How it works
1. **Baskets.** Every *completed* order in the lookback window is one basket (its distinct products). Orders created
   by the same checkout (a basket split between pharmacies) are merged into one basket.
2. **Mining.** FP-Growth finds every set of products that appears together in at least *N* baskets, without generating
   candidates, so it stays fast on a real order history (20,000 baskets mine in well under a second).
3. **Rules.** From those sets we build rules "bought A, also bought B" with exact metrics.
4. **Serving.** Rules are indexed by product and kept in memory. A request only reads the index.

The model is rebuilt in the background when it is older than `ModelTtlMinutes`. A request never waits for mining
except the very first one after a restart. If a rebuild fails the previous model keeps serving.

## Metrics
| Metric | Meaning |
|---|---|
| `confidence` | Of the people who bought the viewed product, the share who also bought this one. |
| `lift` | Confidence divided by how popular the suggestion is overall. Above 1 means a real affinity, not just popularity. |
| `timesBoughtTogether` | Number of purchases containing both products. |

Suggestions are ranked by lift, then confidence, then support, so a product that is bought by everyone (paracetamol)
does not drown out a true partner.

## API
### Customer
`GET /api/products/people-also-bought/{productId}?topN=10` (signed in; `topN` 1 to 20, default 10)
```json
{
  "succeeded": true,
  "data": [
    {
      "product": { "productId": "…", "nameEn": "Vitamin C 1000mg", "price": 85.0 },
      "confidence": 0.62,
      "lift": 4.1,
      "timesBoughtTogether": 37
    }
  ]
}
```
- Deleted or unavailable products are skipped and the list is refilled from the next best suggestions.
- A product with no qualifying partners, or a backend problem, returns an **empty list with 200**: the product page must never break because of suggestions.

### Operations (role `DASHBOARD_ADMIN`)
| Route | Purpose |
|---|---|
| `GET /api/admin/recommendations/model` | When the model was built, baskets mined, itemsets, rules, products covered, support floor used. |
| `POST /api/admin/recommendations/model/rebuild` | Mine again now. |

## Configuration (`Recommendations` section)
| Key | Default | Meaning |
|---|---|---|
| `MinSupportCount` | 3 | An itemset must appear in at least this many baskets. |
| `MinSupportRatio` | 0.0005 | …and in at least this share of all baskets. The larger of the two applies. |
| `MinConfidence` | 0.2 | Lowest P(B given A) kept. |
| `MinLift` | 1.0 | 1.0 keeps only positive affinities. |
| `MaxItemsetSize` | 3 | Longest itemset mined (2 to 5). |
| `MaxBasketSize` | 30 | Baskets with more distinct products are ignored. |
| `TopPerProduct` | 20 | Rules kept per product in the index. |
| `LookbackDays` | 365 | Only recent orders are mined. 0 means all. |
| `MinTransactions` | 20 | Below this many baskets no model is built. |
| `ModelTtlMinutes` | 360 | Age after which a background rebuild starts. |
| `RetryAfterFailureMinutes` | 5 | Pause after a failed build. |

Invalid values stop the application at start-up with a message naming the key.

### Tuning
- Few suggestions everywhere: lower `MinSupportCount` (try 2) or `MinConfidence`, or raise `LookbackDays`.
- Suggestions look random: raise `MinSupportCount` and `MinLift` (try 1.5).
- A small pharmacy has very few orders: the model stays empty until `MinTransactions` baskets exist.

## What was wrong before
The itemset mining itself was correct. Around it:
- Rule metrics divided by the wrong total (the count of the most popular item instead of the number of baskets), so lift and support were wrong (for the textbook example, lift 1.17 instead of 1.5).
- Any rule whose antecedent merely *contained* the product was used, so "A and B, then C" was recommended for A alone.
- Thresholds of 0.6 support and 0.75 confidence meant almost nothing could ever qualify in a pharmacy.
- Every cache miss re-read all orders and re-mined; `topN` was ignored; suggestions were not ranked, and deleted or unavailable products could be returned.
- Parcels of a split checkout were treated as separate baskets.

## Testing
`FpGrowthTests` checks the miner against a brute-force counter on 150 random databases (small item universes, so ties are
frequent), the textbook example, duplicates, the size limit and cancellation. `AssociationRuleTests` pins the metrics,
`CoPurchaseModelTests` the ranking and filtering, `ModelProviderTests` single-flight building, stale-while-revalidate and
failure handling, and `PeopleAlsoBoughtHandlerTests` the API behaviour.

## Limits
- Not personalised: the same suggestions for everyone viewing a product.
- One model per server process; with several instances each builds its own (same data, same result).
- A brand-new product has no suggestions until it appears in enough completed orders. The AI similarity endpoint
  (`recommend-similar`) is the natural fallback for cold products.
