using SmartCare.Application.IServices;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Checkout.Engines
{
    public interface IStockStatusJob
    {
        Task PublishAsync(List<Guid> productIds);
    }

    /// <summary>Tells connected clients when a product goes in or out of stock.</summary>
    public class StockStatusJob : IStockStatusJob
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEventPublisherService _events;

        public StockStatusJob(IUnitOfWork unitOfWork, IEventPublisherService events)
        {
            _unitOfWork = unitOfWork;
            _events = events;
        }

        public async Task PublishAsync(List<Guid> productIds)
        {
            foreach (var id in productIds.Distinct())
            {
                var product = await _unitOfWork.Products.GetByIdAsync(id);
                if (product is null) continue;
                var before = product.IsAvailable;
                var after = await _unitOfWork.Products.CalculateProductAvailabilty(id);
                if (after != before)
                    await _events.PublishProductStockStatusChanged(id, after);
            }
        }
    }
}
