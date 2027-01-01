using System.Text.Json.Serialization;

namespace SmartCare.Domain.Enums
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    /// <summary>How the customer chooses to pay. The provider behind each channel is decided in <c>PaymentRouting</c>.</summary>
    public enum PaymentChannel
    {
        /// <summary>Debit or credit card, processed by Stripe.</summary>
        Card = 0,
        /// <summary>Mobile wallet (Vodafone Cash and similar), processed by Paymob.</summary>
        Wallet = 1,
        /// <summary>Paid to the rider on delivery or at the pharmacy counter.</summary>
        Cash = 2
    }
}
