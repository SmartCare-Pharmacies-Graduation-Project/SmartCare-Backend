using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartCare.Application.Features.Recommendations;
using Routes = SmartCare.API.Helpers.ApplicationRouting.Recommendations;

namespace SmartCare.API.Controllers
{
    /// <summary>Operations on the "people also buy" model.</summary>
    [Authorize(Roles = "DASHBOARD_ADMIN")]
    public class RecommendationsController : MediatorController
    {
        public RecommendationsController(IMediator mediator) : base(mediator) { }

        /// <summary>When the model was built and how big it is.</summary>
        [HttpGet(Routes.Status)]
        public Task<IActionResult> Status(CancellationToken ct) => Send(new GetRecommendationModelStatusQuery(), ct);

        /// <summary>Mines the order history again now instead of waiting for the next scheduled refresh.</summary>
        [HttpPost(Routes.Rebuild)]
        public Task<IActionResult> Rebuild(CancellationToken ct) => Send(new RebuildRecommendationModelCommand(), ct);
    }
}
