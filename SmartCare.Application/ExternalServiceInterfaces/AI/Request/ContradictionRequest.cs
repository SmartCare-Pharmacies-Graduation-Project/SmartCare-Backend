namespace SmartCare.Application.ExternalServiceInterfaces.AI.Request
{
    /// <param name="ProbabilityThreshold">Minimum predicted interaction probability to report (0 to 1).</param>
    public record ContradictionRequest(
        Guid ProductId,
        List<Guid> CandidateIds,
        double ProbabilityThreshold,
        bool ExcludeSelf);
}
