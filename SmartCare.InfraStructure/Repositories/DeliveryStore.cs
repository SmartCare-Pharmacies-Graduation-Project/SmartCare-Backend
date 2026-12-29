using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.IRepositories;
using SmartCare.InfraStructure.DbContexts;

namespace SmartCare.InfraStructure.Repositories
{
    public class DeliveryStore : IDeliveryStore
    {
        private readonly ApplicationDBContext _db;

        public DeliveryStore(ApplicationDBContext db) => _db = db;

        private IQueryable<DeliveryAssignment> Assignments => _db.DeliveryAssignments
            .AsTracking()
            .Include(a => a.Driver).ThenInclude(d => d.User)
            .Include(a => a.Order).ThenInclude(o => o.Address)
            .Include(a => a.Order).ThenInclude(o => o.Client).ThenInclude(c => c.User)
            .Include(a => a.Order).ThenInclude(o => o.Payment)
            .Include(a => a.Order).ThenInclude(o => o.Items).ThenInclude(i => i.Product)
            .Include(a => a.Order).ThenInclude(o => o.Items).ThenInclude(i => i.Reservation)
            .Include(a => a.Order).ThenInclude(o => o.Items).ThenInclude(i => i.Inventory).ThenInclude(v => v.Store)
            .AsSplitQuery();

        private IQueryable<OnlineOrder> Orders => _db.OnlineOrders
            .AsTracking()
            .Include(o => o.Address)
            .Include(o => o.Payment)
            .Include(o => o.Items).ThenInclude(i => i.Inventory).ThenInclude(v => v.Store)
            .AsSplitQuery();

        public Task<Delivery?> GetDriverAsync(string driverId, CancellationToken ct) =>
            _db.Deliveries.AsTracking().Include(d => d.User).FirstOrDefaultAsync(d => d.Id == driverId, ct);

        public Task<List<Delivery>> GetDriversAsync(DriverShiftStatus? status, CancellationToken ct) =>
            _db.Deliveries.AsTracking().Include(d => d.User)
                .Where(d => !d.User.IsDeleted && (status == null || d.ShiftStatus == status))
                .ToListAsync(ct);

        public Task<DeliveryAssignment?> GetAssignmentAsync(Guid assignmentId, CancellationToken ct) =>
            Assignments.FirstOrDefaultAsync(a => a.Id == assignmentId, ct);

        public Task<List<DeliveryAssignment>> GetActiveAssignmentsAsync(string? driverId, CancellationToken ct) =>
            Assignments
                .Where(a => a.Status <= AssignmentStatus.ArrivedAtCustomer && (driverId == null || a.DriverId == driverId))
                .OrderBy(a => a.OfferedAt)
                .ToListAsync(ct);

        public Task<List<DeliveryAssignment>> GetAssignmentsForOrderAsync(Guid orderId, CancellationToken ct) =>
            Assignments.Where(a => a.OrderId == orderId).ToListAsync(ct);

        public Task<List<DeliveryAssignment>> GetDeliveredAsync(string driverId, DateTime fromUtc, DateTime toUtc, CancellationToken ct) =>
            _db.DeliveryAssignments.AsNoTracking()
                .Where(a => a.DriverId == driverId && a.Status == AssignmentStatus.Delivered
                            && a.ClosedAt >= fromUtc && a.ClosedAt < toUtc)
                .ToListAsync(ct);

        public Task<OnlineOrder?> GetOrderAsync(Guid orderId, CancellationToken ct) =>
            Orders.FirstOrDefaultAsync(o => o.Id == orderId && !o.IsDeleted, ct);

        public Task<List<OnlineOrder>> GetOrdersAwaitingDriverAsync(int max, CancellationToken ct) =>
            Orders
                .Where(o => o.Status == OrderStatus.Ready_To_Ship && !o.IsDeleted
                            && !_db.DeliveryAssignments.Any(a => a.OrderId == o.Id
                                                                 && a.Status <= AssignmentStatus.ArrivedAtCustomer))
                .OrderBy(o => o.CreatedAt)
                .Take(max)
                .ToListAsync(ct);

        public Task<DriverShift?> GetOpenShiftAsync(string driverId, CancellationToken ct) =>
            _db.DriverShifts.AsTracking().FirstOrDefaultAsync(s => s.DriverId == driverId && s.EndedAt == null, ct);

        public void Add(object entity) => _db.Add(entity);

        public async Task SaveChangesAsync(CancellationToken ct)
        {
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                _db.ChangeTracker.Clear();
                throw new ConcurrencyConflictException("The data was modified by someone else.", ex);
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            {
                _db.ChangeTracker.Clear();
                throw new ConcurrencyConflictException("A conflicting record already exists.", ex);
            }
        }
    }
}
