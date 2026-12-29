# SmartCare architecture

Online pharmacy with several branches: catalogue, cart, checkout, payments, rider delivery and AI assistance.

## Layers
| Project | Holds | May depend on |
|---|---|---|
| `SmartCare.Domain` | entities, order states, pure decision engines, repository contracts | framework only |
| `SmartCare.Application` | use cases (MediatR), checkout and delivery engines, DTOs | Domain |
| `SmartCare.InfraStructure` | EF Core, Hangfire, Redis, AI and payment clients | Application, Domain |
| `SmartCare.API` | controllers, SignalR, middleware, startup | all |

## Order lifecycle
| From | To | Trigger |
|---|---|---|
| Pending | Confirmed (delivery) / WaitingForPickup (pickup) | payment |
| Pending | Expired | not paid in time |
| Confirmed | Ready_To_Ship | pharmacist |
| Ready_To_Ship | DELIVERY_ACCEPTED | rider accepts the offer |
| DELIVERY_ACCEPTED | Shipped | rider picks up |
| Shipped | Completed | hand-over code (and cash) |
| Shipped | Returned | pharmacy confirms a failed delivery came back |
| WaitingForPickup | Completed | pickup code at the counter |

Paid orders cannot be cancelled until a refund flow exists.

## Stock rules
`available = StockQuantity - ReservedQuantity`
- Placing an order reserves.
- Card payment deducts stock and the reservation.
- Cash is deducted when the parcel is handed over.
- Expiry releases the reservation. A return releases it, or restocks a prepaid order.

## AI service
A separate Python service (`SmartCare-AI`) called over HTTP with an `X-Api-Key`. It is optional at runtime:
recommendations degrade to empty, and database contradiction rules apply even when it is down.
Its contradiction screening is a simple text heuristic and is labelled `Unverified`; it is not clinical advice.

## Background jobs (Hangfire)
`delivery-dispatch` (every minute), `ai-catalog-sync` (hourly), one order-expiry job per order.
