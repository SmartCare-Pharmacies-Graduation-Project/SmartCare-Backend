namespace SmartCare.Domain.Exceptions
{
    /// <summary>A payment provider failed or refused a request. The message is safe to log, not to show to customers.</summary>
    public class PaymentGatewayException : Exception
    {
        public string Provider { get; }

        public PaymentGatewayException(string provider, string message, Exception? inner = null)
            : base($"{provider}: {message}", inner) => Provider = provider;
    }
}
