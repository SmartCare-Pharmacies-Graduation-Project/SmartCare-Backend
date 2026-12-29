using System.Text.Json.Serialization;
using SmartCare.Domain.Dispatch;

namespace SmartCare.Domain.Ordering
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum FulfillmentType
    {
        /// <summary>One pharmacy, one rider.</summary>
        Delivery = 0,
        /// <summary>Several nearby pharmacies, one parcel and fee each.</summary>
        SplitDelivery = 1,
        /// <summary>One parcel with what is available nearby; the rest is not ordered.</summary>
        PartialDelivery = 2,
        /// <summary>The customer collects the whole basket.</summary>
        Pickup = 3
    }

    public class OrderingOptions
    {
        /// <summary>Riders never collect from a pharmacy farther than this from the customer.</summary>
        public double MaxDeliveryRadiusKm { get; set; } = 25;
        public int MaxParcelsPerCheckout { get; set; } = 3;
        public int PickupSuggestions { get; set; } = 3;
        /// <summary>Bounds the combination search for split deliveries.</summary>
        public int MaxStoresConsidered { get; set; } = 30;
    }

    public record GeoPoint(double Latitude, double Longitude);
    public record StoreRef(Guid Id, string Name, double Latitude, double Longitude);
    public record StockRecord(Guid InventoryId, Guid ProductId, string ProductName, int Available, StoreRef Store);
    public record Allocation(Guid ProductId, string ProductName, Guid InventoryId, int Quantity);
    public record Parcel(StoreRef Store, double? DistanceKm, IReadOnlyList<Allocation> Lines);
    public record FulfillmentPlan(FulfillmentType Type, IReadOnlyList<Parcel> Parcels, IReadOnlyList<Guid> MissingProductIds);

    /// <summary>Pure decision logic: which pharmacies can serve a basket. No I/O.</summary>
    public static class StoreSelectionEngine
    {
        private sealed record Candidate(StoreRef Store, double? DistanceKm, Dictionary<Guid, StockRecord> Stock);

        /// <param name="basket">Product id to requested quantity.</param>
        public static IReadOnlyList<FulfillmentPlan> ForDelivery(
            IReadOnlyDictionary<Guid, int> basket, IEnumerable<StockRecord> stock,
            GeoPoint destination, OrderingOptions options)
        {
            var plans = new List<FulfillmentPlan>();
            if (basket.Count == 0) return plans;

            var nearby = Candidates(basket, stock, destination)
                .Where(c => c.DistanceKm <= options.MaxDeliveryRadiusKm)
                .Take(options.MaxStoresConsidered)
                .ToList();

            var whole = nearby.FirstOrDefault(c => c.Stock.Count == basket.Count);
            if (whole is not null)
            {
                plans.Add(Plan(FulfillmentType.Delivery, basket, new[] { ToParcel(whole, basket, basket.Keys) }));
                return plans;
            }

            var split = Split(basket, nearby, options.MaxParcelsPerCheckout);
            if (split is not null)
                plans.Add(Plan(FulfillmentType.SplitDelivery, basket, split));

            // Most lines from a single pharmacy; nearest wins a tie because the list is distance ordered.
            var partial = nearby.OrderByDescending(c => c.Stock.Count).FirstOrDefault();
            if (partial is not null)
                plans.Add(Plan(FulfillmentType.PartialDelivery, basket,
                    new[] { ToParcel(partial, basket, partial.Stock.Keys) }));

            return plans;
        }

        /// <summary>Pharmacies holding the whole basket, nearest first. Distance is not limited.</summary>
        public static IReadOnlyList<FulfillmentPlan> ForPickup(
            IReadOnlyDictionary<Guid, int> basket, IEnumerable<StockRecord> stock,
            GeoPoint? from, OrderingOptions options, Guid? onlyStoreId = null)
        {
            if (basket.Count == 0) return Array.Empty<FulfillmentPlan>();

            return Candidates(basket, stock, from)
                .Where(c => c.Stock.Count == basket.Count && (onlyStoreId is null || c.Store.Id == onlyStoreId))
                .Take(options.PickupSuggestions)
                .Select(c => Plan(FulfillmentType.Pickup, basket, new[] { ToParcel(c, basket, basket.Keys) }))
                .ToList();
        }

        // A store "has" a line only when it can supply the full quantity: lines are never cut in two.
        private static IEnumerable<Candidate> Candidates(
            IReadOnlyDictionary<Guid, int> basket, IEnumerable<StockRecord> stock, GeoPoint? from) =>
            stock
                .Where(s => basket.TryGetValue(s.ProductId, out var quantity) && s.Available >= quantity)
                .GroupBy(s => s.Store.Id)
                .Select(g => new Candidate(
                    g.First().Store,
                    from is null ? null : GeoMath.DistanceKm(
                        g.First().Store.Latitude, g.First().Store.Longitude, from.Latitude, from.Longitude),
                    g.GroupBy(s => s.ProductId).ToDictionary(p => p.Key, p => p.OrderByDescending(s => s.Available).First())))
                .OrderBy(c => c.DistanceKm)
                .ThenBy(c => c.Store.Name, StringComparer.Ordinal)
                .ThenBy(c => c.Store.Id);

        /// <summary>Fewest parcels first, then least total distance.</summary>
        private static List<Parcel>? Split(
            IReadOnlyDictionary<Guid, int> basket, List<Candidate> nearby, int maxParcels)
        {
            for (var size = 2; size <= Math.Min(maxParcels, nearby.Count); size++)
            {
                var best = Combinations(nearby, size, 0)
                    .Where(set => basket.Keys.All(p => set.Any(c => c.Stock.ContainsKey(p))))
                    .OrderBy(set => set.Sum(c => c.DistanceKm))
                    .FirstOrDefault();
                if (best is null) continue;

                // Each line comes from the nearest store of the set that has it.
                var ordered = best.OrderBy(c => c.DistanceKm).ToList();
                return basket.Keys
                    .GroupBy(p => ordered.First(c => c.Stock.ContainsKey(p)))
                    .OrderBy(g => g.Key.DistanceKm)
                    .Select(g => ToParcel(g.Key, basket, g))
                    .ToList();
            }
            return null;
        }

        private static IEnumerable<List<Candidate>> Combinations(List<Candidate> source, int size, int start)
        {
            if (size == 0)
            {
                yield return new List<Candidate>();
                yield break;
            }
            for (var i = start; i <= source.Count - size; i++)
                foreach (var rest in Combinations(source, size - 1, i + 1))
                {
                    rest.Add(source[i]);
                    yield return rest;
                }
        }

        private static Parcel ToParcel(Candidate c, IReadOnlyDictionary<Guid, int> basket, IEnumerable<Guid> products) =>
            new(c.Store, c.DistanceKm, products
                .Select(p => new Allocation(p, c.Stock[p].ProductName, c.Stock[p].InventoryId, basket[p]))
                .ToList());

        private static FulfillmentPlan Plan(
            FulfillmentType type, IReadOnlyDictionary<Guid, int> basket, IReadOnlyList<Parcel> parcels) =>
            new(type, parcels,
                basket.Keys.Except(parcels.SelectMany(p => p.Lines).Select(l => l.ProductId)).ToList());
    }
}
