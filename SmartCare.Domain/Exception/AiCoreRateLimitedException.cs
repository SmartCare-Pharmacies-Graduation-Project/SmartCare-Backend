namespace SmartCare.Domain.Exceptions
{
    /// <summary>The AI service answered 429. Not retried automatically.</summary>
    public class AiCoreRateLimitedException : AiCoreException
    {
        public TimeSpan? RetryAfter { get; }

        public AiCoreRateLimitedException(string endpoint, TimeSpan? retryAfter)
            : base($"AI Core is rate limiting requests ({endpoint}).")
            => RetryAfter = retryAfter;
    }
}
