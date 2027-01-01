namespace SmartCare.Domain.Mining
{
    /// <summary>Rule "people who bought Antecedent also bought Consequent". Metrics derive from raw counts, so they are exact.</summary>
    public sealed record AssociationRule(
        Guid[] Antecedent, Guid[] Consequent,
        int Support, int AntecedentSupport, int ConsequentSupport, int TransactionCount)
    {
        /// <summary>Share of all baskets containing both sides.</summary>
        public double SupportRatio => (double)Support / TransactionCount;

        /// <summary>P(consequent | antecedent).</summary>
        public double Confidence => (double)Support / AntecedentSupport;

        /// <summary>Confidence relative to the consequent's overall popularity. Above 1 means a real affinity.</summary>
        public double Lift => Confidence / ((double)ConsequentSupport / TransactionCount);

        /// <summary>Observed co-occurrence minus what independence would predict.</summary>
        public double Leverage => SupportRatio
            - ((double)AntecedentSupport / TransactionCount) * ((double)ConsequentSupport / TransactionCount);
    }

    public static class AssociationRuleGenerator
    {
        /// <param name="itemsets">All frequent itemsets up to some size, as returned by <see cref="FpGrowthMiner"/>.</param>
        /// <param name="transactionCount">Number of baskets that were mined (the denominator of every ratio).</param>
        public static IReadOnlyList<AssociationRule> Generate(
            IReadOnlyCollection<FrequentItemset> itemsets, int transactionCount,
            double minConfidence, double minLift, CancellationToken ct = default)
        {
            if (transactionCount < 1) return Array.Empty<AssociationRule>();

            var support = new Dictionary<string, int>(itemsets.Count);
            foreach (var set in itemsets) support[Key(set.Items)] = set.Support;

            var rules = new List<AssociationRule>();
            foreach (var set in itemsets)
            {
                if (set.Items.Length < 2) continue;
                ct.ThrowIfCancellationRequested();

                var n = set.Items.Length;
                for (var mask = 1; mask < (1 << n) - 1; mask++)
                {
                    var antecedent = new List<Guid>();
                    var consequent = new List<Guid>();
                    for (var i = 0; i < n; i++)
                        (((mask >> i) & 1) == 1 ? antecedent : consequent).Add(set.Items[i]);

                    // Every subset of a frequent itemset is frequent, so both lookups succeed
                    // as long as the itemsets were mined up to this size.
                    if (!support.TryGetValue(Key(antecedent), out var aSupport) ||
                        !support.TryGetValue(Key(consequent), out var cSupport))
                        continue;

                    var rule = new AssociationRule(antecedent.ToArray(), consequent.ToArray(),
                        set.Support, aSupport, cSupport, transactionCount);
                    if (rule.Confidence >= minConfidence && rule.Lift >= minLift)
                        rules.Add(rule);
                }
            }
            return rules;
        }

        // Items are already sorted ascending inside itemsets; subsets inherit that order.
        private static string Key(IEnumerable<Guid> sortedItems) => string.Join(",", sortedItems);
    }
}
