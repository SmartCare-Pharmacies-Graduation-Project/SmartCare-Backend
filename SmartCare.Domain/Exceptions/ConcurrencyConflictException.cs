namespace SmartCare.Domain.Exceptions
{
    public class ConcurrencyConflictException : Exception
    {
        public ConcurrencyConflictException(string message, Exception? inner = null) : base(message, inner) { }
    }
}
