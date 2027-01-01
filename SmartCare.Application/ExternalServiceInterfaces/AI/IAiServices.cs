using Microsoft.AspNetCore.Http;
using SmartCare.Application.ExternalServiceInterfaces.AI.Response;

namespace SmartCare.Application.ExternalServiceInterfaces.AI
{
    public interface IAiServices
    {
        Task<SemanticSearchResult> SemanticSearchAsync(string query, int topK = 25, bool withVectors = false, CancellationToken ct = default);
        Task<VoiceSearchResponse> VoiceSearchAsync(IFormFile audioFile, int topK = 25, CancellationToken ct = default);
        Task<SimilarProductsResult> GetSimilarProductsAsync(Guid productId, int topK = 25, double? scoreThreshold = null, bool excludeSelf = true, CancellationToken ct = default);
        Task<ContradictionResult> CheckContradictionsAsync(Guid productId, List<Guid> candidateIds, double probabilityThreshold = 0.5, bool excludeSelf = true, CancellationToken ct = default);
        Task<AiAnswerResult> AskAIAsync(string? question, List<string>? ingredients = null, IFormFile? audio = null, CancellationToken ct = default);
        Task<DrugExtractionResponse> DrugInformationExtractorAsync(IFormFile image, CancellationToken ct = default);
        /// <summary>True when the AI service reports it can take traffic (GET health/ready).</summary>
        Task<bool> IsReadyAsync(CancellationToken ct = default);
        /// <summary>Asks the AI service to refresh its vector index from the product catalogue.</summary>
        Task SyncCatalogAsync(bool full = false, CancellationToken ct = default);
    }
}
