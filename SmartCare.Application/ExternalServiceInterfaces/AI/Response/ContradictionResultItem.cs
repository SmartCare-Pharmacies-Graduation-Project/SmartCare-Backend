namespace SmartCare.Application.ExternalServiceInterfaces.AI.Response
{
    /// <param name="Score">Minus the probability, so the strongest interaction sorts first.</param>
    /// <param name="Confidence">"high", "medium" or "low": how sure the model is, not how severe the interaction is.</param>
    public record ContradictionResultItem(
        string Id,
        double Score,
        double Probability,
        string Confidence);
}
