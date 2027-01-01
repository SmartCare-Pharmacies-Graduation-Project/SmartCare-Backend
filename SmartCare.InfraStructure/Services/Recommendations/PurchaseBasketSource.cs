using Microsoft.EntityFrameworkCore;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.IRepositories;
using SmartCare.InfraStructure.DbContexts;

namespace SmartCare.InfraStructure.Services.Recommendations
{
    public class PurchaseBasketSource : IPurchaseBasketSource
    {
        private readonly ApplicationDBContext _db;

        public PurchaseBasketSource(ApplicationDBContext db) => _db = db;

        public async Task<IReadOnlyList<IReadOnlyCollection<Guid>>> GetBasketsAsync(DateTime? sinceUtc, CancellationToken ct)
        {
            var query = _db.Set<Order>().AsNoTracking()
                .Where(o => o.Status == OrderStatus.Completed && !o.IsDeleted);
            if (sinceUtc is not null) query = query.Where(o => o.CreatedAt >= sinceUtc);

            var rows = await query
                .Select(o => new { Key = o.CheckoutId ?? o.Id, Products = o.Items.Select(i => i.ProductId) })
                .ToListAsync(ct);

            // The parcels of one split checkout were bought together.
            return rows
                .GroupBy(r => r.Key)
                .Select(g => (IReadOnlyCollection<Guid>)g.SelectMany(r => r.Products).Distinct().ToArray())
                .Where(b => b.Count > 0)
                .ToList();
        }
    }
}
