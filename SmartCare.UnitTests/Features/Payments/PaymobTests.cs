using System.Text.Json;
using SmartCare.Application.ExternalServiceInterfaces.Payments;
using SmartCare.Application.Options;
using SmartCare.Domain.Entities;
using SmartCare.Domain.IRepositories;
using SmartCare.Domain.Payments;
using SmartCare.InfraStructure.ExternalServices.Payments.Paymob;
using Xunit;

namespace SmartCare.UnitTests.Features.Payments;

public class PaymobHmacTests
{
    // The sample transaction printed in Paymob's "HMAC Transaction Callback" documentation, and the string
    // they say it must be concatenated into.
    private const string OfficialSample = """
        {"amount_cents":100000,"created_at":"2024-06-13T11:33:44.592345","currency":"EGP","error_occured":false,
         "has_parent_transaction":false,"id":192036465,"integration_id":4097558,"is_3d_secure":true,"is_auth":false,
         "is_capture":false,"is_refunded":false,"is_standalone_payment":true,"is_voided":false,
         "order":{"id":217503754,"merchant_order_id":null},"owner":302852,"pending":false,
         "source_data":{"pan":"2346","sub_type":"MasterCard","type":"card"},"success":true}
        """;

    private const string OfficialConcatenation =
        "1000002024-06-13T11:33:44.592345EGPfalsefalse1920364654097558truefalsefalsefalsetruefalse217503754302852false2346MasterCardcardtrue";

    [Fact]
    public void ConcatenatesTheTwentyFieldsInPaymobsOrder()
    {
        using var json = JsonDocument.Parse(OfficialSample);

        Assert.Equal(OfficialConcatenation, PaymobHmac.Concatenate(json.RootElement));
    }

    [Fact]
    public void Verify_AcceptsTheRightSignature_AndRejectsEverythingElse()
    {
        using var json = JsonDocument.Parse(OfficialSample);
        var good = PaymobHmac.Compute(OfficialConcatenation, "the-secret");

        Assert.True(PaymobHmac.Verify(json.RootElement, good, "the-secret"));
        Assert.True(PaymobHmac.Verify(json.RootElement, good.ToUpperInvariant(), "the-secret"));
        Assert.False(PaymobHmac.Verify(json.RootElement, good, "another-secret"));
        Assert.False(PaymobHmac.Verify(json.RootElement, null, "the-secret"));
        Assert.False(PaymobHmac.Verify(json.RootElement, "", "the-secret"));
        Assert.False(PaymobHmac.Verify(json.RootElement, good[..^1] + "0", "the-secret"));
        Assert.False(PaymobHmac.Verify(json.RootElement, good, ""));
    }

    [Fact]
    public void ChangingAnySignedField_BreaksTheSignature()
    {
        var good = PaymobHmac.Compute(OfficialConcatenation, "s");
        foreach (var tampered in new[] { "\"amount_cents\":100000", "\"success\":true", "\"id\":192036465" })
        {
            var replacement = tampered switch
            {
                "\"amount_cents\":100000" => "\"amount_cents\":1",
                "\"success\":true" => "\"success\":false",
                _ => "\"id\":1"
            };
            using var json = JsonDocument.Parse(OfficialSample.Replace(tampered, replacement));

            Assert.False(PaymobHmac.Verify(json.RootElement, good, "s"));
        }
    }
}

public class PaymobWebhookParserTests
{
    private const string Secret = "unit-test-hmac-secret";
    private static readonly Guid OrderId = Guid.Parse("3f2a1b4c-0000-4000-8000-000000000001");
    private static readonly string Reference = PaymentReference.Format(OrderId, 2);

    private static (string Body, string Hmac) Callback(bool success = true, bool pending = false, bool refunded = false,
        bool voided = false, string? reference = null, long amount = 15000, string type = "TRANSACTION", bool isAuth = false, bool isCapture = false)
    {
        var merchant = reference ?? Reference;
        var transaction = $$"""
            {"amount_cents":{{amount}},"created_at":"2026-12-31T10:00:00.1","currency":"EGP","error_occured":false,
             "has_parent_transaction":false,"id":555,"integration_id":7,"is_3d_secure":false,"is_auth":{{Lower(isAuth)}},
             "is_capture":{{Lower(isCapture)}},"is_refunded":{{Lower(refunded)}},"is_standalone_payment":true,
             "is_voided":{{Lower(voided)}},"order":{"id":99,"merchant_order_id":"{{merchant}}"},"owner":1,
             "pending":{{Lower(pending)}},"source_data":{"pan":"01012345678","sub_type":"Wallet","type":"wallet"},
             "success":{{Lower(success)}},"data":{"message":"Insufficient wallet balance"},"txn_response_code":"DECLINED"}
            """;
        using var json = JsonDocument.Parse(transaction);
        var hmac = PaymobHmac.Compute(PaymobHmac.Concatenate(json.RootElement), Secret);
        return ($$"""{"type":"{{type}}","obj":{{transaction}}}""", hmac);
    }

    private static string Lower(bool b) => b ? "true" : "false";

    private static WebhookParseResult Parse((string Body, string Hmac) c, string? hmac = null) =>
        PaymobWebhookParser.Parse(c.Body, hmac ?? c.Hmac, Secret);

    [Fact]
    public void ASuccessfulWalletPayment_BecomesASucceededEvent()
    {
        var result = Parse(Callback());

        Assert.True(result.IsAuthentic);
        Assert.Equal(PaymentEventKind.Succeeded, result.Event!.Kind);
        Assert.Equal(OrderId, result.Event.OrderId);
        Assert.Equal(2, result.Event.Attempt);
        Assert.Equal(Reference, result.Event.ProviderReference);
        Assert.Equal("555", result.Event.TransactionId);
        Assert.Equal(15000L, result.Event.AmountMinor);
        Assert.Equal("EGP", result.Event.Currency);
    }

    [Fact]
    public void ABadOrMissingSignature_IsNotAuthentic()
    {
        var callback = Callback();

        Assert.False(Parse(callback, "deadbeef").IsAuthentic);
        Assert.False(PaymobWebhookParser.Parse(callback.Body, null, Secret).IsAuthentic);
        Assert.False(PaymobWebhookParser.Parse(callback.Body, callback.Hmac, "wrong-secret").IsAuthentic);
    }

    [Fact]
    public void ATamperedAmount_IsNotAuthentic()
    {
        var callback = Callback(amount: 15000);
        var tampered = callback.Body.Replace("\"amount_cents\":15000", "\"amount_cents\":100");

        Assert.False(PaymobWebhookParser.Parse(tampered, callback.Hmac, Secret).IsAuthentic);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"type\":\"TRANSACTION\"}")]
    public void MalformedBodies_AreNotAuthentic_AndNeverThrow(string body) =>
        Assert.False(PaymobWebhookParser.Parse(body, "x", Secret).IsAuthentic);

    [Fact]
    public void AFailedTransaction_CarriesTheReason()
    {
        var result = Parse(Callback(success: false));

        Assert.Equal(PaymentEventKind.Failed, result.Event!.Kind);
        Assert.Equal("Insufficient wallet balance", result.Event.FailureReason);
    }

    [Fact]
    public void APendingTransaction_IsIgnored() =>
        Assert.Equal(PaymentEventKind.Ignored, Parse(Callback(success: false, pending: true)).Event!.Kind);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RefundsAndVoids_BecomeRefundedEvents(bool refunded, bool voided) =>
        Assert.Equal(PaymentEventKind.Refunded, Parse(Callback(refunded: refunded, voided: voided)).Event!.Kind);

    [Fact]
    public void AnAuthorisationThatWasNotCaptured_IsNotAPayment() =>
        Assert.Equal(PaymentEventKind.Ignored, Parse(Callback(isAuth: true, isCapture: false)).Event!.Kind);

    [Fact]
    public void CardTokenNotifications_AreIgnored_WithoutNeedingASignature()
    {
        var result = PaymobWebhookParser.Parse("""{"type":"TOKEN","obj":{"token":"abc"}}""", null, Secret);

        Assert.True(result.IsAuthentic);
        Assert.Equal(PaymentEventKind.Ignored, result.Event!.Kind);
    }

    [Fact]
    public void AReferenceThatIsNotOurs_IsIgnored_EvenWithAValidSignature() =>
        Assert.Equal(PaymentEventKind.Ignored, Parse(Callback(reference: "someone-elses-order")).Event!.Kind);
}

public class PaymobIntentionBuilderTests
{
    private static readonly PaymobOptions Paymob = new()
    {
        SecretKey = "egy_sk", PublicKey = "egy_pk_1", HmacSecret = "h", WalletIntegrationId = 4242,
        BaseUrl = "https://accept.paymob.com", FallbackPhone = "01000000000",
        NotificationUrl = "https://api.example.com/api/payments/webhooks/paymob",
        RedirectionUrl = "https://app.example.com/payment/result"
    };

    private static PaymentSessionRequest Request(PaymentCustomer? customer = null) => new(
        Guid.Parse("3f2a1b4c-0000-4000-8000-000000000001"), 2, 149.5m, "EGP",
        customer ?? new PaymentCustomer("c1", "Mona", "Ali", "mona@example.com", "01112223334"), "SmartCare order 3f2a1b4c");

    [Fact]
    public void TheBody_UsesTheWalletIntegration_AndABalancedItemList()
    {
        using var json = JsonDocument.Parse(PaymobIntentionBuilder.BuildBody(Request(), Paymob, 30));
        var root = json.RootElement;

        Assert.Equal(14950L, root.GetProperty("amount").GetInt64());
        Assert.Equal(4242L, root.GetProperty("payment_methods")[0].GetInt64());
        Assert.Equal(14950L, root.GetProperty("items")[0].GetProperty("amount").GetInt64());
        Assert.Equal(1800, root.GetProperty("expiration").GetInt32());
    }

    [Fact]
    public void TheReference_IsUniquePerAttempt_AndUrlsComeFromConfiguration()
    {
        using var json = JsonDocument.Parse(PaymobIntentionBuilder.BuildBody(Request(), Paymob, 30));
        var root = json.RootElement;

        Assert.Equal("3f2a1b4c000040008000000000000001-2", root.GetProperty("special_reference").GetString());
        Assert.Equal(Paymob.NotificationUrl, root.GetProperty("notification_url").GetString());
        Assert.Equal(Paymob.RedirectionUrl, root.GetProperty("redirection_url").GetString());
    }

    [Fact]
    public void BillingData_IsTheRealCustomers()
    {
        using var json = JsonDocument.Parse(PaymobIntentionBuilder.BuildBody(Request(), Paymob, 30));
        var billing = json.RootElement.GetProperty("billing_data");

        Assert.Equal("Mona", billing.GetProperty("first_name").GetString());
        Assert.Equal("mona@example.com", billing.GetProperty("email").GetString());
        Assert.Equal("01112223334", billing.GetProperty("phone_number").GetString());
    }

    [Fact]
    public void ACustomerWithoutAPhoneOrName_GetsSafeFallbacks_NotEmptyFields()
    {
        var bare = new PaymentCustomer("c1", "", "", null, null);

        using var json = JsonDocument.Parse(PaymobIntentionBuilder.BuildBody(Request(bare), Paymob, 30));
        var billing = json.RootElement.GetProperty("billing_data");

        Assert.Equal("01000000000", billing.GetProperty("phone_number").GetString());
        Assert.Equal("Customer", billing.GetProperty("first_name").GetString());
        Assert.Equal("NA", billing.GetProperty("last_name").GetString());
    }

    [Fact]
    public void TheCheckoutUrl_EscapesTheSecret() =>
        Assert.Equal("https://accept.paymob.com/unifiedcheckout/?publicKey=egy_pk_1&clientSecret=a%2Bb%26c",
            PaymobIntentionBuilder.CheckoutUrl(Paymob, "a+b&c"));
}
