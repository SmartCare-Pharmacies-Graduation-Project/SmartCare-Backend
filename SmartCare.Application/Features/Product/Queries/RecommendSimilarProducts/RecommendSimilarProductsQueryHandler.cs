using SmartCare.Application.ExternalServiceInterfaces.AI.Response;
using SmartCare.Domain.Exceptions;
using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using SmartCare.Application.DTOs.Product.Responses;
using SmartCare.Application.ExternalServiceInterfaces.AI;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Domain.IRepositories;
using System.Collections.Immutable;

namespace SmartCare.Application.Features.Product.Queries.RecommendSimilarProducts
{
    public class RecommendSimilarProductsQueryHandler: IRequestHandler<RecommendSimilarProductsQuery, Response<List<ProductResponseDtoForClient>>>
    {
        private readonly IResponseHandler _responseHandler;
        private readonly ILogger<RecommendSimilarProductsQueryHandler> _logger;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IMapper _mapper;
        private readonly IAiServices _aiServices;

        public RecommendSimilarProductsQueryHandler(IResponseHandler responseHandler,ILogger<RecommendSimilarProductsQueryHandler> logger,IUnitOfWork unitOfWork,IMapper mapper,  IAiServices aiServices)
        {
            _responseHandler = responseHandler;
            _logger = logger;
            _unitOfWork = unitOfWork;
            _mapper = mapper;
            _aiServices = aiServices;
        }

        public async Task<Response<List<ProductResponseDtoForClient>>> Handle(RecommendSimilarProductsQuery request,CancellationToken cancellationToken)
        {
            // Recommendations are optional: an AI outage must not break the product page.
            SimilarProductsResult? similarIds;
            try
            {
                similarIds = await _aiServices.GetSimilarProductsAsync(request.ProductId, ct: cancellationToken);
            }
            catch (AiCoreException ex)
            {
                _logger.LogWarning(ex, "Similar products unavailable for {ProductId}", request.ProductId);
                similarIds = null;
            }

            if (similarIds == null || !similarIds.Results.Any())
            {
                _logger.LogInformation(
                    "AI returned no similar products for {ProductId}",
                    request.ProductId);

                return _responseHandler.Success<List<ProductResponseDtoForClient>>(
                    [],
                    "No similar products found.");
            }

            // Compare as Guids: the index may return ids in a different letter case.
            var rankMap = new Dictionary<Guid, int>();
            foreach (var hit in similarIds.Results)
                if (Guid.TryParse(hit.Id, out var hitId)) rankMap.TryAdd(hitId, rankMap.Count);
            var ids = rankMap.Keys.ToList();

            var products = await _unitOfWork.Products.FilterListAsync(
                p => ids.Contains(p.ProductId) && !p.IsDeleted);

            if (!products.Any())
            {
                _logger.LogWarning("AI returned {Count} ID(s) for {ProductId} but none resolved in DB",
                    ids.Count, request.ProductId);

                return _responseHandler.Success<List<ProductResponseDtoForClient>>(
                    [], "No similar products could be resolved.");
            }

            var orderedProducts = products.AsEnumerable().OrderBy(p => rankMap[p.ProductId]).ToList();

            var result = orderedProducts
                .Select(p => _mapper.Map<ProductResponseDtoForClient>(p))
                .ToList();

            _logger.LogInformation(
                "Returning {Count} similar products for {ProductId}",
                result.Count,
                request.ProductId);

            return _responseHandler.Success(result);
        }
    }
}