namespace SmartCare.Application.ExternalServiceInterfaces.AI.Request
{
    public record ContradictionRequest(
        Guid ProductId,
        List<Guid> CandidateIds,
        double SimilarityThreshold,
        bool ExcludeSelf);
}
