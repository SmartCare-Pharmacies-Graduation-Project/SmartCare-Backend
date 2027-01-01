using AutoMapper;
using MediatR;
using Microsoft.Extensions.Logging;
using SmartCare.Application.DTOs.Product.Responses;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Application.IServices;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Mining;

namespace SmartCare.Application.Features.Product.Queries.PeopleAlsoBought
{
    public class PeopleAlsoBoughtQueryHandler : IRequestHandler<PeopleAlsoBoughtQuery, Response<List<PeopleAlsoBoughtItemDto>>>
    {
        public const int DefaultTopN = 10;
        public const int MaxTopN = 20;
        private const int HeadroomFactor = 3; // some suggestions may be deleted or out of stock by now

        private readonly IUnitOfWork _unitOfWork;
        private readonly IResponseHandler _responseHandler;
        private readonly IMapper _mapper;
        private readonly ILogger<PeopleAlsoBoughtQueryHandler> _logger;
        private readonly IRecommendationModelProvider _models;

        public PeopleAlsoBoughtQueryHandler(IUnitOfWork unitOfWork, IResponseHandler responseHandler, IMapper mapper,
            ILogger<PeopleAlsoBoughtQueryHandler> logger, IRecommendationModelProvider models)
        {
            _unitOfWork = unitOfWork;
            _responseHandler = responseHandler;
            _mapper = mapper;
            _logger = logger;
            _models = models;
        }

        public async Task<Response<List<PeopleAlsoBoughtItemDto>>> Handle(PeopleAlsoBoughtQuery request, CancellationToken ct)
        {
            var topN = Math.Clamp(request.TopN <= 0 ? DefaultTopN : request.TopN, 1, MaxTopN);

            // Suggestions are a bonus: a problem here must never break the product page.
            CoPurchaseModel model;
            try
            {
                model = await _models.GetAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Recommendation model unavailable for product {ProductId}", request.ProductId);
                return _responseHandler.Success(new List<PeopleAlsoBoughtItemDto>(), "Suggestions are not available right now.");
            }

            var candidates = model.Recommend(new[] { request.ProductId }, topN * HeadroomFactor);
            if (candidates.Count == 0)
                return _responseHandler.Success(new List<PeopleAlsoBoughtItemDto>());

            var products = (await _unitOfWork.Products.GetProductsByIds(candidates.Select(c => c.ProductId).ToList()))
                .ToDictionary(p => p.ProductId);

            // Keep the model's ranking; the database returns rows in its own order.
            var items = candidates
                .Where(c => products.ContainsKey(c.ProductId))
                .Take(topN)
                .Select(c => new PeopleAlsoBoughtItemDto(
                    _mapper.Map<ProductResponseDtoForClient>(products[c.ProductId]),
                    Math.Round(c.Confidence, 3), Math.Round(c.Lift, 2), c.Support))
                .ToList();

            return _responseHandler.Success(items);
        }
    }
}
