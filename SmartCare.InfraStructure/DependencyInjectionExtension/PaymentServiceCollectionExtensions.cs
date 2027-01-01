using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Features.Payments.Services;
using SmartCare.Application.Options;
using SmartCare.Domain.IRepositories;
using SmartCare.InfraStructure.ExternalServices.Payments;
using SmartCare.InfraStructure.ExternalServices.Payments.Paymob;
using SmartCare.InfraStructure.ExternalServices.Payments.Stripe;
using SmartCare.InfraStructure.Repositories;

namespace SmartCare.InfraStructure.DependencyInjectionExtension
{
    public static class PaymentServiceCollectionExtensions
    {
        /// <summary>
        /// Cards go through Stripe, mobile wallets through Paymob. Set <c>Payments:Stripe:Enabled</c> or
        /// <c>Payments:Paymob:Enabled</c> to false to switch a gateway off (for example on a developer machine without keys).
        /// </summary>
        public static IServiceCollection AddPayments(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddOptions<PaymentOptions>()
                .Bind(configuration.GetSection(PaymentOptions.Section))
                .ValidateOnStart();
            services.AddSingleton<IValidateOptions<PaymentOptions>, PaymentOptionsValidator>();

            var settings = configuration.GetSection(PaymentOptions.Section).Get<PaymentOptions>() ?? new PaymentOptions();

            if (settings.Stripe.Enabled)
                services.AddScoped<IPaymentGateway, StripeGateway>();

            if (settings.Paymob.Enabled)
            {
                services.AddHttpClient<PaymobGateway>((sp, client) =>
                {
                    var paymob = sp.GetRequiredService<IOptions<PaymentOptions>>().Value.Paymob;
                    client.BaseAddress = new Uri(paymob.BaseUrl.TrimEnd('/') + "/");
                    client.Timeout = TimeSpan.FromSeconds(paymob.TimeoutSeconds);
                });
                services.AddScoped<IPaymentGateway>(sp => sp.GetRequiredService<PaymobGateway>());
            }

            services.AddScoped<IPaymentGatewayFactory, PaymentGatewayFactory>();
            services.AddScoped<IPaymentStore, PaymentStore>();
            services.AddScoped<IPaymentSessionService, PaymentSessionService>();
            services.AddScoped<IPaymentSettlementService, PaymentSettlementService>();
            services.AddScoped<IPostPaymentEngine, PostPaymentEngine>();
            services.AddScoped<IPostPaymentJob, PostPaymentJob>();
            return services;
        }
    }
}
