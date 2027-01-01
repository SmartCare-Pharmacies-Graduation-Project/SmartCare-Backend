namespace SmartCare.Domain.Payments
{
    /// <summary>Conversion between decimal amounts and the integer minor units gateways exchange.</summary>
    public static class Money
    {
        private static readonly HashSet<string> ZeroDecimal = new(StringComparer.OrdinalIgnoreCase)
            { "BIF", "CLP", "DJF", "GNF", "JPY", "KMF", "KRW", "MGA", "PYG", "RWF", "UGX", "VND", "VUV", "XAF", "XOF", "XPF" };

        private static readonly HashSet<string> ThreeDecimal = new(StringComparer.OrdinalIgnoreCase)
            { "BHD", "JOD", "KWD", "OMR", "TND" };

        public static int DecimalPlaces(string currency) =>
            ZeroDecimal.Contains(currency) ? 0 : ThreeDecimal.Contains(currency) ? 3 : 2;

        /// <summary>1.005 EGP is 101 piastres, never 100: money rounds away from zero.</summary>
        public static long ToMinor(decimal amount, string currency) =>
            (long)Math.Round(amount * Pow10(DecimalPlaces(currency)), 0, MidpointRounding.AwayFromZero);

        public static decimal FromMinor(long minor, string currency) => minor / Pow10(DecimalPlaces(currency));

        private static decimal Pow10(int places) => places switch { 0 => 1m, 3 => 1000m, _ => 100m };
    }
}
