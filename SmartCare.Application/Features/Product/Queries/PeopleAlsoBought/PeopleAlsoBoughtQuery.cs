using MediatR;
using SmartCare.Application.DTOs.Product.Responses;
using SmartCare.Application.Handlers.ResponseHandler;

namespace SmartCare.Application.Features.Product.Queries.PeopleAlsoBought
{
    public record PeopleAlsoBoughtQuery(Guid ProductId, int TopN = 10) : IRequest<Response<List<PeopleAlsoBoughtItemDto>>>;

    /// <param name="Confidence">Share of the buyers of the viewed product who also bought this one (0 to 1).</param>
    /// <param name="Lift">How much likelier than average. Above 1 means a real affinity.</param>
    /// <param name="TimesBoughtTogether">Number of purchases that contained both products.</param>
    public record PeopleAlsoBoughtItemDto(ProductResponseDtoForClient Product, double Confidence, double Lift, int TimesBoughtTogether);
}
