using SmartCare.Domain.Mining;

namespace SmartCare.Application.IServices
{
    public interface IRecommendationModelProvider
    {
        /// <summary>The current model. Builds it on first use and refreshes it in the background afterwards.</summary>
        Task<CoPurchaseModel> GetAsync(CancellationToken ct = default);

        /// <summary>Builds a new model now and returns it.</summary>
        Task<CoPurchaseModel> RebuildAsync(CancellationToken ct = default);
    }
}
