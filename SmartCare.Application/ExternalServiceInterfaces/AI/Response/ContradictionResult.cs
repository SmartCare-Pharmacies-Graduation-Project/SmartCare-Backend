namespace SmartCare.Application.ExternalServiceInterfaces.AI.Response
{
    /// <summary>
    /// The service skips candidates it has no chemical structure for, without saying which.
    /// An empty list therefore means "none predicted", never "proven safe".
    /// </summary>
    public record ContradictionResult(
        string ProductId,
        int CandidatesChecked,
        double ProbabilityThreshold,
        List<ContradictionResultItem> Contradictions,
        int Total);
}
