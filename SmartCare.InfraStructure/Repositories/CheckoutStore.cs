using Microsoft.EntityFrameworkCore;
using SmartCare.Domain.Entities;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Ordering;
using SmartCare.InfraStructure.DbContexts;

namespace SmartCare.InfraStructure.Repositories
{
    public class CheckoutStore : ICheckoutStore
    {
        private readonly ApplicationDBContext _db;

        public CheckoutStore(ApplicationDBContext db) => _db = db;

        public Task<Client?> GetClientAsync(string clientId, CancellationToken ct) =>
            _db.Set<Client>().AsNoTracking().Include(c => c.User).FirstOrDefaultAsync(c => c.Id == clientId, ct);

        public Task<Cart?> GetCartAsync(Guid cartId, CancellationToken ct) =>
            _db.Set<Cart>().AsNoTracking().Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == cartId, ct);

        public Task<Address?> GetAddressAsync(Guid addressId, CancellationToken ct) =>
            _db.Set<Address>().AsNoTracking().FirstOrDefaultAsync(a => a.Id == addressId, ct);

        public async Task<List<StockRecord>> GetStockAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct)
        {
            var rows = await _db.Set<Inventory>().AsNoTracking()
                .Where(i => productIds.Contains(i.ProductId)
                            && !i.Store.IsDeleted && !i.Product.IsDeleted
                            && i.StockQuantity - i.ReservedQuantity > 0)
                .Select(i => new
                {
                    i.Id, i.ProductId, i.Product.NameEn, Available = i.StockQuantity - i.ReservedQuantity,
                    StoreId = i.Store.Id, StoreName = i.Store.Name, i.Store.Latitude, i.Store.Longitude
                })
                .ToListAsync(ct);

            return rows.Select(r => new StockRecord(r.Id, r.ProductId, r.NameEn, r.Available,
                new StoreRef(r.StoreId, r.StoreName, r.Latitude, r.Longitude))).ToList();
        }

        public Task<List<Inventory>> GetInventoriesForUpdateAsync(IReadOnlyCollection<Guid> inventoryIds, CancellationToken ct) =>
            _db.Set<Inventory>().AsTracking().Where(i => inventoryIds.Contains(i.Id)).ToListAsync(ct);

        public Task<List<Order>> GetByCheckoutAsync(string clientId, Guid checkoutId, CancellationToken ct) =>
            _db.Set<Order>().AsNoTracking()
                .Include(o => o.Items).ThenInclude(i => i.Inventory).ThenInclude(v => v.Store)
                .Where(o => o.CheckoutId == checkoutId && o.ClientId == clientId && !o.IsDeleted)
                .ToListAsync(ct);

        public Task<Order?> GetOrderForExpiryAsync(Guid orderId, CancellationToken ct) =>
            _db.Set<Order>().AsTracking()
                .Include(o => o.Items).ThenInclude(i => i.Inventory)
                .Include(o => o.Items).ThenInclude(i => i.Reservation)
                .FirstOrDefaultAsync(o => o.Id == orderId, ct);

        public void Add(object entity) => _db.Add(entity);

        // A single SaveChanges is one transaction: every order of a checkout commits, or none.
        public Task SaveChangesAsync(CancellationToken ct) => _db.SaveChangesAsync(ct);
    }
}
