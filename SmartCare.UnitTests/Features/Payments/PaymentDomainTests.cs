using SmartCare.Application.Options;
using SmartCare.Domain.Entities;
using SmartCare.Domain.Enums;
using SmartCare.Domain.Exceptions;
using SmartCare.Domain.Payments;
using Xunit;

namespace SmartCare.UnitTests.Features.Payments;

public class MoneyTests
{
    [Theory]
    [InlineData("100", "EGP", 10000L)]
    [InlineData("19.99", "EGP", 1999L)]
    [InlineData("1.005", "EGP", 101L)]       // rounds away from zero, never truncates
    [InlineData("0.29", "USD", 29L)]         // 0.29 * 100 must not become 28.999...
    [InlineData("500", "JPY", 500L)]
    [InlineData("1.234", "KWD", 1234L)]
    public void ToMinor_UsesTheCurrencysDecimals(string amount, string currency, long expected) =>
        Assert.Equal(expected, Money.ToMinor(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency));

    [Fact]
    public void FromMinor_IsTheInverse() =>
        Assert.Equal(19.99m, Money.FromMinor(Money.ToMinor(19.99m, "EGP"), "EGP"));
}

public class PaymentRoutingTests
{
    [Theory]
    [InlineData(PaymentChannel.Card, PaymentMethod.Stripe)]
    [InlineData(PaymentChannel.Wallet, PaymentMethod.Paymob)]
    [InlineData(PaymentChannel.Cash, PaymentMethod.Cash)]
    public void EachChannelHasExactlyOneProvider(PaymentChannel channel, PaymentMethod provider)
    {
        Assert.Equal(provider, PaymentRouting.ProviderFor(channel));
        Assert.Equal(channel, PaymentRouting.ChannelFor(provider));
    }

    [Fact]
    public void References_RoundTrip_AndRejectGarbage()
    {
        var id = Guid.NewGuid();

        Assert.True(PaymentReference.TryParse(PaymentReference.Format(id, 3), out var orderId, out var attempt));
        Assert.Equal(id, orderId);
        Assert.Equal(3, attempt);
        Assert.False(PaymentReference.TryParse("nonsense", out _, out _));
        Assert.False(PaymentReference.TryParse($"{id:N}-0", out _, out _));
        Assert.False(PaymentReference.TryParse(null, out _, out _));
    }
}

public class PaymentEntityTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);

    private static Payment Open()
    {
        var payment = new Payment(Guid.NewGuid());
        payment.BeginSession(1, PaymentMethod.Stripe, 100m, "egp", "pi_1", "secret", Now);
        return payment;
    }

    [Fact]
    public void BeginSession_RecordsTheSession()
    {
        var payment = Open();

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal("EGP", payment.Currency);
        Assert.Equal(1, payment.Version);
        Assert.True(payment.IsForSession("pi_1"));
        Assert.False(payment.IsForSession("pi_2"));
    }

    [Fact]
    public void ANewAttempt_ResetsFailuresAndMustHaveAHigherNumber()
    {
        var payment = Open();
        payment.RecordFailedAttempt("declined", Now);

        payment.BeginSession(2, PaymentMethod.Paymob, 120m, "EGP", "ref-2", "secret-2", Now);

        Assert.Equal(0, payment.FailedAttempts);
        Assert.Equal(PaymentMethod.Paymob, payment.Method);
        Assert.Throws<DomainException>(() => payment.BeginSession(2, PaymentMethod.Stripe, 120m, "EGP", "x", null, Now));
    }

    [Fact]
    public void FailedAttempts_AreCounted_ButDoNotCloseThePayment()
    {
        var payment = Open();

        payment.RecordFailedAttempt("card declined", Now);
        payment.RecordFailedAttempt("insufficient funds", Now);

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(2, payment.FailedAttempts);
        Assert.Equal("insufficient funds", payment.FailureReason);
    }

    [Fact]
    public void Complete_StoresTheTransaction_AndCannotRepeat()
    {
        var payment = Open();

        payment.Complete("txn-1", Now);

        Assert.Equal(PaymentStatus.Completed, payment.Status);
        Assert.Equal("txn-1", payment.ProviderTransactionId);
        Assert.Throws<DomainException>(() => payment.Complete("txn-2", Now));
    }

    [Fact]
    public void APaidPayment_CannotStartANewSession()
    {
        var payment = Open();
        payment.Complete("txn-1", Now);

        Assert.Throws<DomainException>(() => payment.BeginSession(2, PaymentMethod.Stripe, 100m, "EGP", "pi_2", "s", Now));
    }

    [Fact]
    public void RefundPath_GoesFromRequiredToRefunded()
    {
        var payment = Open();
        payment.Cancel(Now);

        payment.MarkRefundRequired("txn-1", Now);
        payment.MarkRefunded(Now);

        Assert.Equal(PaymentStatus.Refunded, payment.Status);
    }

    [Fact]
    public void CompletedPayments_CannotBeMarkedRefundRequired()
    {
        var payment = Open();
        payment.Complete("txn-1", Now);

        Assert.Throws<DomainException>(() => payment.MarkRefundRequired("txn-1", Now));
    }
}

public class PaymentOptionsValidatorTests
{
    private static PaymentOptions Valid() => new()
    {
        Currency = "EGP", SessionMinutes = 30,
        Stripe = { SecretKey = "sk_test_1", PublishableKey = "pk_test_1", WebhookSecret = "whsec_1" },
        Paymob =
        {
            SecretKey = "egy_sk_1", PublicKey = "egy_pk_1", HmacSecret = "h", WalletIntegrationId = 123,
            NotificationUrl = "https://api.example.com/api/payments/webhooks/paymob",
            RedirectionUrl = "https://app.example.com/payment/result"
        }
    };

    private static IReadOnlyCollection<string> Failures(PaymentOptions options)
    {
        var result = new PaymentOptionsValidator().Validate(null, options);
        return result.Failed ? result.Failures!.ToList() : new List<string>();
    }

    [Fact]
    public void ACompleteConfiguration_Passes() => Assert.Empty(Failures(Valid()));

    [Fact]
    public void MissingStripeKeys_AreReportedByName()
    {
        var options = Valid();
        options.Stripe.SecretKey = "";
        options.Stripe.WebhookSecret = "nope";

        var failures = Failures(options);

        Assert.Equal(2, failures.Count);
        Assert.True(failures.Any(f => f.Contains("Stripe:SecretKey")));
        Assert.True(failures.Any(f => f.Contains("Stripe:WebhookSecret")));
    }

    [Fact]
    public void PaymobNeedsHttpsNotificationUrl_AndAWalletIntegration()
    {
        var options = Valid();
        options.Paymob.NotificationUrl = "http://localhost/hook";
        options.Paymob.WalletIntegrationId = 0;

        var failures = Failures(options);

        Assert.True(failures.Any(f => f.Contains("NotificationUrl")));
        Assert.True(failures.Any(f => f.Contains("WalletIntegrationId")));
    }

    [Fact]
    public void ADisabledGateway_NeedsNoKeys()
    {
        var options = new PaymentOptions { Stripe = { Enabled = false }, Paymob = { Enabled = false } };

        Assert.Empty(Failures(options));
    }

    [Theory]
    [InlineData("EG")]
    [InlineData("12A")]
    [InlineData("JPY")]       // zero-decimal currencies are not supported
    [InlineData("KWD")]
    public void BadCurrencies_AreRejected(string currency)
    {
        var options = Valid();
        options.Currency = currency;

        Assert.True(Failures(options).Any(f => f.Contains("Currency")));
    }

    [Fact]
    public void SessionMinutes_HaveSaneBounds()
    {
        var options = Valid();
        options.SessionMinutes = 1;

        Assert.True(Failures(options).Any(f => f.Contains("SessionMinutes")));
    }
}
