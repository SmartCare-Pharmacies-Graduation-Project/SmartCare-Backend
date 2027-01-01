using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Payments;

namespace SmartCare.InfraStructure.ExternalServices.Payments
{
    /// <summary>Finds the gateway for a channel or provider. Gateways that are disabled in configuration are simply not registered.</summary>
    public class PaymentGatewayFactory : IPaymentGatewayFactory
    {
        private readonly Dictionary<PaymentMethod, IPaymentGateway> _gateways;

        public PaymentGatewayFactory(IEnumerable<IPaymentGateway> gateways) =>
            _gateways = gateways.ToDictionary(g => g.Provider);

        public bool TryForProvider(PaymentMethod provider, out IPaymentGateway gateway) =>
            _gateways.TryGetValue(provider, out gateway!);

        public bool TryForChannel(PaymentChannel channel, out IPaymentGateway gateway) =>
            _gateways.TryGetValue(PaymentRouting.ProviderFor(channel), out gateway!);

        public IReadOnlyList<PaymentChannelInfo> Describe() =>
            Enum.GetValues<PaymentChannel>().Select(channel =>
            {
                var provider = PaymentRouting.ProviderFor(channel);
                // cash needs no gateway
                return new PaymentChannelInfo(channel, provider.ToString(), channel == PaymentChannel.Cash || _gateways.ContainsKey(provider));
            }).ToList();
    }
}
