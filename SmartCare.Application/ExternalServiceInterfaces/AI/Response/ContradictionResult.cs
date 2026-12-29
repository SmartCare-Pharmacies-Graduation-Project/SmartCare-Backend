namespace SmartCare.Application.ExternalServiceInterfaces.AI.Response
{
    /// <param name="Unverified">Candidates the AI could not check. They must never be read as safe.</param>
    public record ContradictionResult(
        string ProductId,
        int CandidatesChecked,
        double SimilarityThreshold,
        List<ContradictionResultItem> Contradictions,
        int Total,
        List<string>? Unverified = null);
}
