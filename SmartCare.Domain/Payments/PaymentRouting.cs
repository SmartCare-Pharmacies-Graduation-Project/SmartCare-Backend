using SmartCare.Domain.Enums;

namespace SmartCare.Domain.Payments
{
    /// <summary>The one place that says which provider serves which channel.</summary>
    public static class PaymentRouting
    {
        public static PaymentMethod ProviderFor(PaymentChannel channel) => channel switch
        {
            PaymentChannel.Card => PaymentMethod.Stripe,
            PaymentChannel.Wallet => PaymentMethod.Paymob,
            PaymentChannel.Cash => PaymentMethod.Cash,
            _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown payment channel.")
        };

        public static PaymentChannel ChannelFor(PaymentMethod provider) => provider switch
        {
            PaymentMethod.Stripe => PaymentChannel.Card,
            PaymentMethod.Paymob => PaymentChannel.Wallet,
            PaymentMethod.Cash => PaymentChannel.Cash,
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown payment provider.")
        };
    }
}
