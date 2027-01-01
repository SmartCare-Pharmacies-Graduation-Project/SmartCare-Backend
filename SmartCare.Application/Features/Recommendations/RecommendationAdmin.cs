using MediatR;
using SmartCare.Application.Handlers.ResponseHandler;
using SmartCare.Application.IServices;
using SmartCare.Domain.Mining;

namespace SmartCare.Application.Features.Recommendations
{
    public record GetRecommendationModelStatusQuery() : IRequest<Response<RecommendationModelStatusDto>>;
    public record RebuildRecommendationModelCommand() : IRequest<Response<RecommendationModelStatusDto>>;

    public record RecommendationModelStatusDto(DateTime? BuiltAtUtc, int TransactionCount, int FrequentItemsets,
        int Rules, int ProductsCovered, int MinSupportCountUsed);

    public class RecommendationAdminHandlers :
        IRequestHandler<GetRecommendationModelStatusQuery, Response<RecommendationModelStatusDto>>,
        IRequestHandler<RebuildRecommendationModelCommand, Response<RecommendationModelStatusDto>>
    {
        private readonly IRecommendationModelProvider _models;
        private readonly IResponseHandler _respond;

        public RecommendationAdminHandlers(IRecommendationModelProvider models, IResponseHandler respond)
        {
            _models = models;
            _respond = respond;
        }

        public async Task<Response<RecommendationModelStatusDto>> Handle(GetRecommendationModelStatusQuery r, CancellationToken ct) =>
            _respond.Success(ToDto(await _models.GetAsync(ct)));

        public async Task<Response<RecommendationModelStatusDto>> Handle(RebuildRecommendationModelCommand r, CancellationToken ct) =>
            _respond.Success(ToDto(await _models.RebuildAsync(ct)), "Model rebuilt.");

        private static RecommendationModelStatusDto ToDto(CoPurchaseModel m) => new(
            m.BuiltAtUtc == DateTime.MinValue ? null : m.BuiltAtUtc, m.TransactionCount, m.ItemsetCount,
            m.RuleCount, m.ProductsCovered, m.MinSupportCountUsed);
    }
}
