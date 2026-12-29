using SmartCare.Domain.Entities;
using SmartCare.Domain.Ordering;

namespace SmartCare.Domain.IRepositories
{
    /// <summary>Persistence needed to quote, place and expire orders.</summary>
    public interface ICheckoutStore
    {
        /// <summary>Client with its Identity user.</summary>
        Task<Client?> GetClientAsync(string clientId, CancellationToken ct);
        /// <summary>Cart with its items.</summary>
        Task<Cart?> GetCartAsync(Guid cartId, CancellationToken ct);
        Task<Address?> GetAddressAsync(Guid addressId, CancellationToken ct);
        /// <summary>Untracked stock snapshot of these products in open stores.</summary>
        Task<List<StockRecord>> GetStockAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct);
        /// <summary>Tracked rows, re-read so they can be reserved under a lock.</summary>
        Task<List<Inventory>> GetInventoriesForUpdateAsync(IReadOnlyCollection<Guid> inventoryIds, CancellationToken ct);
        /// <summary>Orders already created by this checkout, with items, inventory and store.</summary>
        Task<List<Order>> GetByCheckoutAsync(string clientId, Guid checkoutId, CancellationToken ct);
        /// <summary>Tracked order with items, inventory and reservations.</summary>
        Task<Order?> GetOrderForExpiryAsync(Guid orderId, CancellationToken ct);
        void Add(object entity);
        /// <summary>Saves everything atomically.</summary>
        Task SaveChangesAsync(CancellationToken ct);
    }
}
