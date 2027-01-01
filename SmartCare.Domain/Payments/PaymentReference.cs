namespace SmartCare.Domain.Payments
{
    /// <summary>
    /// Merchant reference sent to a gateway: the order plus the attempt number. Gateways such as Paymob require a
    /// reference that was never used before, so a retry needs a new one.
    /// </summary>
    public static class PaymentReference
    {
        public static string Format(Guid orderId, int attempt) => $"{orderId:N}-{attempt}";

        public static bool TryParse(string? reference, out Guid orderId, out int attempt)
        {
            orderId = Guid.Empty;
            attempt = 0;
            if (string.IsNullOrWhiteSpace(reference)) return false;

            var dash = reference.LastIndexOf('-');
            return dash > 0
                   && Guid.TryParseExact(reference[..dash], "N", out orderId)
                   && int.TryParse(reference[(dash + 1)..], out attempt)
                   && attempt > 0;
        }
    }
}
