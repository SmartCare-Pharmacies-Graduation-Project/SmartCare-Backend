namespace SmartCare.Domain.IRepositories
{
    /// <summary>Where the "people also buy" model gets its data.</summary>
    public interface IPurchaseBasketSource
    {
        /// <summary>
        /// One entry per purchase: the distinct products of a completed order. Orders created by the same
        /// checkout (a basket split between pharmacies) are one purchase.
        /// </summary>
        Task<IReadOnlyList<IReadOnlyCollection<Guid>>> GetBasketsAsync(DateTime? sinceUtc, CancellationToken ct);
    }
}
