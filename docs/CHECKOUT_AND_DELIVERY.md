# Checkout and delivery

## The problem
A basket may be spread over pharmacies far apart. A rider must never be sent to another governorate.

## Rules
1. Delivery only uses pharmacies within `Ordering:MaxDeliveryRadiusKm` (default 25) of the address.
   Distance is used rather than governorate names, which the data does not store.
2. A product line is never cut between pharmacies.
3. The customer always chooses; nothing is split or dropped silently.

| Situation | Options offered |
|---|---|
| One nearby pharmacy has everything | `Delivery`, plus `Pickup` |
| Items spread over up to 3 nearby pharmacies | `SplitDelivery` (one parcel and fee each), `PartialDelivery`, `Pickup` if some store has all |
| Some items only far away | `PartialDelivery`, and `Pickup` at the nearest store with everything |
| No store has everything anywhere | delivery options only, or none |

## Engines
| Step | Class | Responsibility |
|---|---|---|
| 1 | `BasketEngine` | client and cart validation |
| 2 | `StoreSelectionEngine` (Domain, pure) | which pharmacies can serve |
| 2 | `QuoteEngine` | stock + selection + price |
| 3 | `ReservationEngine` | locks, re-check, orders and reservations in one save |
| 4 | `PostOrderEngine` | expiry job, notifications, cache; failures are logged only |

## API (prefix as in `ApplicationRouting`)
`POST checkout/options`
```json
{ "cartId": "...", "addressId": "..." }
```
Returns a `checkoutId` and the options with parcels, prices and `missingProductIds`.
Without `addressId` only pickup options are returned (send `latitude`/`longitude` to sort them).

`POST checkout/place`
```json
{ "checkoutId": "...", "cartId": "...", "type": "SplitDelivery", "addressId": "...", "expectedTotal": 110.00 }
```
For `Pickup`, send the chosen option's `storeId`.
- Repeating a `checkoutId` returns the same orders.
- `409` means stock or price changed: request options again.

## Split orders
Each parcel is a normal order sharing a `CheckoutId`, so it is paid, expires, is delivered and returned on
its own. The customer pays each order separately. Note that marking one as cash clears the cart.

## Delivery
Every minute the dispatcher expires stale offers and offers each `Ready_To_Ship` order to the best eligible rider
(online, fresh GPS, within pickup radius, below order and cash limits).
Rider: accept, arrive at store, pick up, arrive at customer, then enter the customer's code and the cash.
Riders poll `delivery/me/assignments`; push offers are not built yet.
Operations endpoints live under `admin/delivery/*`; customers track at `me/orders/{orderId}/tracking`.

## Not built yet
Single payment for a split checkout, refunds, branch-to-branch transfer, road-distance ETA.
