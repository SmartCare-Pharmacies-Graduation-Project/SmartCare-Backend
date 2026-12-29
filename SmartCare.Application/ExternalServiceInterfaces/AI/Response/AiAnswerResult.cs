namespace SmartCare.Application.ExternalServiceInterfaces.AI.Response
{
    public record AiAnswerResult(
        List<string>? Ingredients,
        string? Question,
        string Answer);
}
