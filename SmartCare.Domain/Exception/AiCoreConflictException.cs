namespace SmartCare.Domain.Exceptions
{
    /// <summary>The AI service answered 409, for example a sync that is already running.</summary>
    public class AiCoreConflictException : AiCoreException
    {
        public AiCoreConflictException(string endpoint) : base($"AI Core reported a conflict ({endpoint}).") { }
    }
}
