using SmartCare.Domain.Exceptions;
using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using SmartCare.Application.DTOs.Contradictions.Response;
using SmartCare.Application.ExternalServiceInterfaces.AI;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.IRepositories;

namespace SmartCare.Application.Features.Product.Queries.GetContradictionsFromUserHistory
{
    public class GetContradictionsFromUserHistoryQueryHandler : IRequestHandler<GetContradictionsFromUserHistoryQuery, Response<List<ContradictionDetail>>>
    {
        private readonly IResponseHandler _responseHandler;
        private readonly IMediator _mediator;
        private readonly IMapper _mapper;
        private readonly ILogger<GetContradictionsFromUserHistoryQueryHandler> _logger;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IAiServices _aiServices;

        public GetContradictionsFromUserHistoryQueryHandler(
            IResponseHandler responseHandler,
            IMediator mediator,
            ILogger<GetContradictionsFromUserHistoryQueryHandler> logger,
            IUnitOfWork unitOfWork,
            IMapper mapper,
            IAiServices aiServices)
        {
            _responseHandler = responseHandler;
            _mediator = mediator;
            _logger = logger;
            _unitOfWork = unitOfWork;
            _mapper = mapper;
            _aiServices = aiServices;
        }

        public async Task<Response<List<ContradictionDetail>>> Handle(
            GetContradictionsFromUserHistoryQuery request,
            CancellationToken cancellationToken)
        {
            try
            {
                // 1. Fetch purchase history with dates
                var userHistory = await _unitOfWork.Clients
                    .GetClientPurchasesHistoryWithDatesAsync(request.UserId);

                if (userHistory is null || !userHistory.Any())
                {
                    _logger.LogInformation(
                        "No purchase history found for client {UserId}", request.UserId);

                    return _responseHandler.Success<List<ContradictionDetail>>(
                        [],
                        "No previous purchases found for this client.");
                }

                // 2. Get the requested product with its ingredients
                var requestedProduct = await _unitOfWork.Products.GetByIdAsync(request.ProductId);
                if (requestedProduct == null)
                {
                    return _responseHandler.NotFound<List<ContradictionDetail>>(
                        "Product not found.");
                }

                // Parse active ingredients from the product
                var requestedIngredients = ParseIngredients(requestedProduct.ActiveIngredients);

                // 3. Check each history product for contradictions
                var contradictionDetails = new List<ContradictionDetail>();
                var processedProductIds = new HashSet<Guid>();

                foreach (var historyItem in userHistory)
                {
                    var historyProduct = await _unitOfWork.Products.GetByIdAsync(historyItem.ProductId);
                    if (historyProduct == null || processedProductIds.Contains(historyProduct.ProductId))
                        continue;

                    var historyIngredients = ParseIngredients(historyProduct.ActiveIngredients);

                    // Check for contradictions between ingredients
                    foreach (var reqIngredient in requestedIngredients)
                    {
                        foreach (var histIngredient in historyIngredients)
                        {
                            var contradiction = await _unitOfWork.Contradictions
                                .ContradictionExistsAsync(reqIngredient, histIngredient);

                            if (contradiction != null)
                            {
                                // Use AutoMapper to create the base DTO from Product
                                var contradictionDetail = _mapper.Map<ContradictionDetail>(historyProduct);

                                // Manually set the contradiction-specific properties
                                contradictionDetail.IngredientA = reqIngredient;
                                contradictionDetail.IngredientB = histIngredient;
                                contradictionDetail.Reason = contradiction.Reason;
                                contradictionDetail.Severity = contradiction.Severity;
                                contradictionDetail.SeverityLevel = MapSeverityToLevel(contradiction.Severity);
                                contradictionDetail.PurchaseDate = historyItem.PurchaseDate;

                                contradictionDetails.Add(contradictionDetail);
                                processedProductIds.Add(historyProduct.ProductId);
                                break; // Found contradiction for this product, move to next
                            }
                        }

                        if (processedProductIds.Contains(historyProduct.ProductId))
                            break;
                    }
                }

       

                // Second layer. The curated database rules above always stand; the AI can only add warnings.
                var aiComplete = await AddAiWarningsAsync(
                    request.ProductId, userHistory.Select(x => (x.ProductId, (DateTime?)x.PurchaseDate)).ToList(),
                    processedProductIds, contradictionDetails, cancellationToken);
                var aiNote = aiComplete
                    ? " Automated screening only covers products with chemical data, so ask a pharmacist if unsure."
                    : " Automated screening was unavailable, so please also ask a pharmacist.";

                if (!contradictionDetails.Any())
                {
                    _logger.LogInformation(
                        "No contradictions found for product {ProductId} against {Count} history item(s)",
                        request.ProductId, userHistory.Count);

                    return _responseHandler.Success<List<ContradictionDetail>>(
                        [],
                        "No known contradictions found with your previous purchases." + aiNote);
                }

                _logger.LogInformation(
                    "Product {ProductId} contradicts {Count} item(s) in client {UserId} history",
                    request.ProductId, contradictionDetails.Count, request.UserId);

                return _responseHandler.Success(
                    contradictionDetails,
                    "Some of your previous purchases may conflict with this product." + aiNote);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error checking contradictions for product {ProductId} and user {UserId}",
                    request.ProductId, request.UserId);

                return _responseHandler.Failed<List<ContradictionDetail>>(
                    "An error occurred while checking for contradictions.");
            }
        }

        private async Task<bool> AddAiWarningsAsync(
            Guid productId,
            List<(Guid ProductId, DateTime? PurchaseDate)> history,
            HashSet<Guid> alreadyFlagged,
            List<ContradictionDetail> results,
            CancellationToken ct)
        {
            var candidates = history.Select(h => h.ProductId)
                .Where(id => id != productId && !alreadyFlagged.Contains(id))
                .Distinct().ToList();
            if (candidates.Count == 0) return true;

            try
            {
                foreach (var batch in candidates.Chunk(200)) // the service's limit per request
                {
                    var ai = await _aiServices.CheckContradictionsAsync(productId, batch.ToList(), ct: ct);
                    if (ai is null) return false;

                    foreach (var item in ai.Contradictions ?? [])
                    {
                        if (!Guid.TryParse(item.Id, out var id) || results.Any(r => r.ProductId == id)) continue;
                        var product = await _unitOfWork.Products.GetByIdAsync(id);
                        if (product is null) continue;

                        var detail = _mapper.Map<ContradictionDetail>(product);
                        detail.Source = "AI";
                        detail.Probability = Math.Round(item.Probability, 2);
                        detail.Reason = $"Predicted interaction ({item.Probability:P0}, {item.Confidence} model confidence). Confirm with a pharmacist.";
                        detail.Severity = "AI-predicted";
                        // "confidence" is how sure the model is, so severity comes from the probability.
                        detail.SeverityLevel = item.Probability >= 0.85 ? 3 : item.Probability >= 0.70 ? 2 : 1;
                        detail.PurchaseDate = history.First(h => h.ProductId == id).PurchaseDate;
                        results.Add(detail);
                    }
                }
            }
            catch (AiCoreException ex)
            {
                _logger.LogWarning(ex, "AI contradiction screening unavailable for product {ProductId}", productId);
                return false;
            }

            return true;
        }

        private List<string> ParseIngredients(string? ingredients)
        {
            if (string.IsNullOrWhiteSpace(ingredients))
                return new List<string>();

            return ingredients.Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(i => i.Trim())
                .Where(i => !string.IsNullOrWhiteSpace(i))
                .ToList();
        }

        private int MapSeverityToLevel(string? severity)
        {
            return severity?.ToLower() switch
            {
                "high" => 3,
                "medium" => 2,
                "low" => 1,
                _ => 0
            };
        }
    }
}