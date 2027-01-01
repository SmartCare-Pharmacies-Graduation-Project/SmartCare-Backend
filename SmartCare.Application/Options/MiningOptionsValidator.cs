using Microsoft.Extensions.Options;
using SmartCare.Domain.Mining;

namespace SmartCare.Application.Options
{
    /// <summary>Fails application start-up with a readable message when the Recommendations section is wrong.</summary>
    public sealed class MiningOptionsValidator : IValidateOptions<MiningOptions>
    {
        public ValidateOptionsResult Validate(string? name, MiningOptions o)
        {
            var errors = new List<string>();
            if (o.MinSupportCount < 1) errors.Add("Recommendations:MinSupportCount must be at least 1.");
            if (o.MinSupportRatio is < 0 or > 1) errors.Add("Recommendations:MinSupportRatio must be between 0 and 1.");
            if (o.MinConfidence is < 0 or > 1) errors.Add("Recommendations:MinConfidence must be between 0 and 1.");
            if (o.MinLift < 0) errors.Add("Recommendations:MinLift cannot be negative.");
            if (o.MaxItemsetSize is < 2 or > 5) errors.Add("Recommendations:MaxItemsetSize must be between 2 and 5.");
            if (o.MaxBasketSize is < 2 or > 100) errors.Add("Recommendations:MaxBasketSize must be between 2 and 100.");
            if (o.TopPerProduct < 1) errors.Add("Recommendations:TopPerProduct must be at least 1.");
            if (o.LookbackDays < 0) errors.Add("Recommendations:LookbackDays cannot be negative.");
            if (o.MinTransactions < 1) errors.Add("Recommendations:MinTransactions must be at least 1.");
            if (o.ModelTtlMinutes < 1) errors.Add("Recommendations:ModelTtlMinutes must be at least 1.");
            if (o.RetryAfterFailureMinutes < 1) errors.Add("Recommendations:RetryAfterFailureMinutes must be at least 1.");
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
