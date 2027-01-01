using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;

namespace SmartCare.Domain.Entities
{
    /// <summary>
    /// The payment of one order. There is exactly one per order; each new attempt (a new gateway session)
    /// reuses it and raises <see cref="Version"/>, so history of attempts lives in the gateway, not here.
    /// </summary>
    public class Payment
    {
        public Guid Id { get; private set; }
        public Guid OrderId { get; private set; }
        public Order Order { get; private set; } = default!;

        /// <summary>The gateway session this payment is waiting on. Stripe: payment intent id. Paymob: our reference.</summary>
        public string ProviderReferenceId { get; private set; } = default!;
        /// <summary>The gateway's id of the transaction that was actually paid. Used to recognise repeated notifications.</summary>
        public string? ProviderTransactionId { get; private set; }

        public decimal Amount { get; private set; }
        public string Currency { get; private set; } = "EGP";
        public PaymentStatus Status { get; set; }
        public PaymentMethod Method { get; private set; }

        public DateTime CreatedAt { get; private set; }
        public DateTime? UpdatedAt { get; private set; }
        public DateTime? CompletedAt { get; private set; }

        /// <summary>Secret the browser or app needs to open the gateway's payment form.</summary>
        public string? ClientPaymentToken { get; private set; }

        /// <summary>Attempt counter: 1 for the first gateway session, then +1 for every new one.</summary>
        public int Version { get; set; }
        public int FailedAttempts { get; private set; }
        public string? FailureReason { get; private set; }

        public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

        public Payment() { }

        /// <summary>A payment with no gateway session yet. Call <see cref="BeginSession"/> next.</summary>
        public Payment(Guid orderId)
        {
            Id = Guid.NewGuid();
            OrderId = orderId;
            Status = PaymentStatus.Pending;
            CreatedAt = DateTime.UtcNow;
            ProviderReferenceId = string.Empty;
        }

        /// <summary>Used for cash, which has no gateway session.</summary>
        public Payment(Guid orderId, decimal amount, PaymentMethod provider, string providerReferenceId, string? clientPaymentToken)
            : this(orderId)
        {
            Amount = amount;
            Method = provider;
            ProviderReferenceId = providerReferenceId;
            ClientPaymentToken = clientPaymentToken;
            Version = 1;
        }

        public bool IsOpen => Status == PaymentStatus.Pending;

        /// <summary>Whether this payment is still waiting on the session with this reference.</summary>
        public bool IsForSession(string? reference) =>
            !string.IsNullOrEmpty(reference) && string.Equals(ProviderReferenceId, reference, StringComparison.Ordinal);

        /// <summary>Starts (or restarts) the payment on a gateway session. Not allowed once money has moved.</summary>
        public void BeginSession(int attempt, PaymentMethod provider, decimal amount, string currency,
            string providerReferenceId, string? clientPaymentToken, DateTime now)
        {
            if (Status is PaymentStatus.Completed or PaymentStatus.Refunded or PaymentStatus.RefundRequired)
                throw new DomainException("This order is already paid.");
            if (attempt <= Version) throw new DomainException("Attempt numbers must increase.");
            if (amount <= 0) throw new DomainException("Amount must be positive.");
            if (string.IsNullOrWhiteSpace(providerReferenceId)) throw new DomainException("Provider reference cannot be empty.");

            Version = attempt;
            Method = provider;
            Amount = amount;
            Currency = currency.ToUpperInvariant();
            ProviderReferenceId = providerReferenceId;
            ClientPaymentToken = clientPaymentToken;
            Status = PaymentStatus.Pending;
            FailedAttempts = 0;
            FailureReason = null;
            ProviderTransactionId = null;
            CompletedAt = null;
            UpdatedAt = now;
        }

        /// <summary>A card was declined, a wallet timed out... The customer may try again on the same session.</summary>
        public void RecordFailedAttempt(string? reason, DateTime now)
        {
            if (Status != PaymentStatus.Pending) throw new DomainException("Only an open payment can record a failed attempt.");
            FailedAttempts++;
            FailureReason = reason is { Length: > 500 } ? reason[..500] : reason;
            UpdatedAt = now;
        }

        public void Complete(string transactionId, DateTime now)
        {
            if (Status is not (PaymentStatus.Pending or PaymentStatus.Failed or PaymentStatus.Cancelled))
                throw new DomainException("This payment cannot be completed.");
            if (string.IsNullOrWhiteSpace(transactionId)) throw new DomainException("Transaction id is required.");
            Status = PaymentStatus.Completed;
            ProviderTransactionId = transactionId;
            FailureReason = null;
            CompletedAt = now;
            UpdatedAt = now;
        }

        public void Cancel(DateTime now)
        {
            if (Status != PaymentStatus.Pending) throw new DomainException("Only a pending payment can be cancelled.");
            Status = PaymentStatus.Cancelled;
            UpdatedAt = now;
        }

        /// <summary>Money arrived for an order that can no longer be served.</summary>
        public void MarkRefundRequired(string transactionId, DateTime now)
        {
            if (Status is not (PaymentStatus.Pending or PaymentStatus.Cancelled))
                throw new DomainException("Only an unsettled payment can be marked for refund.");
            Status = PaymentStatus.RefundRequired;
            ProviderTransactionId = transactionId;
            CompletedAt = now;
            UpdatedAt = now;
        }

        public void MarkRefunded(DateTime now)
        {
            if (Status is not (PaymentStatus.Completed or PaymentStatus.RefundRequired))
                throw new DomainException("Only a paid payment can be refunded.");
            Status = PaymentStatus.Refunded;
            UpdatedAt = now;
        }

        // Cash and counter payments settle immediately, outside the gateway flow.
        public void MarkCompleted()
        {
            if (Status != PaymentStatus.Pending) throw new DomainException("Only pending payments can be completed.");
            Status = PaymentStatus.Completed;
            CompletedAt = DateTime.UtcNow;
        }

        public void MarkFailed()
        {
            if (Status != PaymentStatus.Pending) throw new DomainException("Only pending payments can be failed.");
            Status = PaymentStatus.Failed;
            CompletedAt = DateTime.UtcNow;
        }
    }
}
