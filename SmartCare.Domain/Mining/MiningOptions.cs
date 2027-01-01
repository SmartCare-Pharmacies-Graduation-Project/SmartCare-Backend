namespace SmartCare.Domain.Mining
{
    /// <summary>Settings of the "people also buy" model. Bound to the <c>Recommendations</c> section of appsettings.json.</summary>
    public class MiningOptions
    {
        /// <summary>Absolute floor: an itemset must appear in at least this many baskets.</summary>
        public int MinSupportCount { get; set; } = 3;

        /// <summary>Relative floor (share of all baskets). The larger of the two floors applies.</summary>
        public double MinSupportRatio { get; set; } = 0.0005;

        /// <summary>P(consequent | antecedent) must reach this.</summary>
        public double MinConfidence { get; set; } = 0.2;

        /// <summary>1.0 keeps only positively correlated pairs. Lower values admit "popular anyway" products.</summary>
        public double MinLift { get; set; } = 1.0;

        /// <summary>Longest itemset mined. Rules are generated from it, so 3 means "A and B, then C".</summary>
        public int MaxItemsetSize { get; set; } = 3;

        /// <summary>Baskets with more distinct products are ignored: they add noise and explode the search.</summary>
        public int MaxBasketSize { get; set; } = 30;

        /// <summary>Rules kept per product in the lookup index.</summary>
        public int TopPerProduct { get; set; } = 20;

        /// <summary>Only orders from the last N days are mined. 0 means all history.</summary>
        public int LookbackDays { get; set; } = 365;

        /// <summary>Below this many baskets no model is built, because the numbers would be noise.</summary>
        public int MinTransactions { get; set; } = 20;

        /// <summary>How long a model is served before a background rebuild starts.</summary>
        public int ModelTtlMinutes { get; set; } = 360;

        /// <summary>Wait after a failed build before trying again.</summary>
        public int RetryAfterFailureMinutes { get; set; } = 5;
    }
}
