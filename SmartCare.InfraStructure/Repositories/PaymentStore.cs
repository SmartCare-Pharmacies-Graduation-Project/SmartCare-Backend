using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;
using SmartCare.InfraStructure.DbContexts;

namespace SmartCare.InfraStructure.Repositories
{
    public class PaymentStore : IPaymentStore
    {
        private readonly ApplicationDBContext _db;

        public PaymentStore(ApplicationDBContext db) => _db = db;

        public Task<Order?> GetOrderAsync(Guid orderId, CancellationToken ct) =>
            _db.Set<Order>().AsTracking()
                .Include(o => o.Payment)
                .Include(o => o.Items).ThenInclude(i => i.Inventory)
                .Include(o => o.Items).ThenInclude(i => i.Reservation)
                .AsSplitQuery()
                .FirstOrDefaultAsync(o => o.Id == orderId && !o.IsDeleted, ct);

        public Task<PaymentCustomer?> GetCustomerAsync(string clientId, CancellationToken ct) =>
            _db.Set<ApplictionUser>().AsNoTracking()
                .Where(u => u.Id == clientId)
                .Select(u => new PaymentCustomer(u.Id, u.FirstName, u.LastName, u.Email, u.PhoneNumber))
                .FirstOrDefaultAsync(ct);

        public Task<List<Payment>> GetByStatusAsync(PaymentStatus status, int max, CancellationToken ct) =>
            _db.Set<Payment>().AsNoTracking()
                .Where(p => p.Status == status)
                .OrderBy(p => p.CompletedAt)
                .Take(max)
                .ToListAsync(ct);

        public void Add(Payment payment) => _db.Add(payment);

        public async Task SaveChangesAsync(CancellationToken ct)
        {
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _db.ChangeTracker.Clear();
                throw new ConcurrencyConflictException("The payment or stock was changed by someone else.", ex);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                _db.ChangeTracker.Clear();
                throw new ConcurrencyConflictException("A conflicting payment already exists.", ex);
            }
        }
    }
}
