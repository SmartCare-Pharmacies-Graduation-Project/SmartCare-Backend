namespace SmartCare.Domain.Mining
{
    public sealed record Recommendation(Guid ProductId, double Confidence, double Lift, int Support, double SupportRatio);

    /// <summary>Read-only lookup built from association rules. Safe to share between threads.</summary>
    public sealed class CoPurchaseModel
    {
        public static readonly CoPurchaseModel Empty = new(Array.Empty<AssociationRule>(), 0, 0, 0, 0, DateTime.MinValue, 0);

        private readonly Dictionary<Guid, AssociationRule[]> _rulesByItem;

        public int TransactionCount { get; }
        public int ItemsetCount { get; }
        public int RuleCount { get; }
        public int MinSupportCountUsed { get; }
        public DateTime BuiltAtUtc { get; }
        public int ProductsCovered => _rulesByItem.Count;

        internal CoPurchaseModel(IReadOnlyCollection<AssociationRule> rules, int topPerProduct,
            int transactionCount, int itemsetCount, int minSupportCountUsed, DateTime builtAtUtc, int ruleCount)
        {
            TransactionCount = transactionCount;
            ItemsetCount = itemsetCount;
            MinSupportCountUsed = minSupportCountUsed;
            BuiltAtUtc = builtAtUtc;
            RuleCount = ruleCount == 0 ? rules.Count : ruleCount;

            // Index every rule under each antecedent item and keep only the strongest few per item.
            _rulesByItem = rules
                .SelectMany(r => r.Antecedent.Select(item => (item, rule: r)))
                .GroupBy(x => x.item)
                .ToDictionary(g => g.Key,
                    g => g.Select(x => x.rule).OrderByDescending(r => r.Lift).ThenByDescending(r => r.Confidence)
                          .ThenByDescending(r => r.Support).Take(Math.Max(1, topPerProduct)).ToArray());
        }

        /// <summary>
        /// Products to suggest for a basket. A rule applies only when its whole antecedent is in the basket,
        /// so a one-product basket uses just the "A then B" rules of that product.
        /// </summary>
        public IReadOnlyList<Recommendation> Recommend(IReadOnlyCollection<Guid> basket, int topN)
        {
            if (topN < 1 || basket.Count == 0 || _rulesByItem.Count == 0) return Array.Empty<Recommendation>();

            var set = basket as ISet<Guid> ?? new HashSet<Guid>(basket);
            var best = new Dictionary<Guid, Recommendation>();

            foreach (var item in set)
            {
                if (!_rulesByItem.TryGetValue(item, out var rules)) continue;
                foreach (var rule in rules)
                {
                    if (!rule.Antecedent.All(set.Contains)) continue;
                    foreach (var product in rule.Consequent)
                    {
                        if (set.Contains(product)) continue;
                        var candidate = new Recommendation(product, rule.Confidence, rule.Lift, rule.Support, rule.SupportRatio);
                        if (!best.TryGetValue(product, out var current) || Better(candidate, current))
                            best[product] = candidate;
                    }
                }
            }

            return best.Values
                .OrderByDescending(r => r.Lift).ThenByDescending(r => r.Confidence)
                .ThenByDescending(r => r.Support).ThenBy(r => r.ProductId)
                .Take(topN).ToList();
        }

        private static bool Better(Recommendation a, Recommendation b) =>
            a.Lift != b.Lift ? a.Lift > b.Lift
            : a.Confidence != b.Confidence ? a.Confidence > b.Confidence
            : a.Support > b.Support;
    }

    public static class CoPurchaseModelBuilder
    {
        /// <param name="baskets">One entry per purchase: the distinct products bought together.</param>
        public static CoPurchaseModel Build(IEnumerable<IReadOnlyCollection<Guid>> baskets, MiningOptions options,
            DateTime nowUtc, CancellationToken ct = default)
        {
            var usable = new List<IReadOnlyCollection<Guid>>();
            foreach (var basket in baskets)
            {
                var distinct = basket.Distinct().ToArray();
                if (distinct.Length == 0 || distinct.Length > options.MaxBasketSize) continue;
                usable.Add(distinct);
            }

            var n = usable.Count;
            if (n < options.MinTransactions)
                return new CoPurchaseModel(Array.Empty<AssociationRule>(), options.TopPerProduct, n, 0, 0, nowUtc, 0);

            var minCount = Math.Max(options.MinSupportCount, (int)Math.Ceiling(options.MinSupportRatio * n));
            var itemsets = FpGrowthMiner.Mine(usable, minCount, Math.Max(2, options.MaxItemsetSize), ct);
            var rules = AssociationRuleGenerator.Generate(itemsets, n, options.MinConfidence, options.MinLift, ct);

            return new CoPurchaseModel(rules, options.TopPerProduct, n, itemsets.Count, minCount, nowUtc, rules.Count);
        }
    }
}
