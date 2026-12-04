using System.Text;
using StoreBilling.Stripe.Tests.Fakes;

namespace StoreBilling.Stripe.Tests.Verification;

public sealed class StripeWebhookVerifierTests
{
    private readonly StripeWebhook hook = new();

    private static byte[] SubscriptionEvent(bool livemode = false, string? account = null) =>
        StripeWebhook.Event("customer.subscription.updated", StripeWebhook.Subscription(), livemode: livemode, account: account);

    private SignatureVerificationException Rejected(byte[] body, string? header)
    {
        var verifier = hook.Verifier();
        return Assert.Throws<SignatureVerificationException>(() => verifier.Verify(body, header));
    }

    [Fact]
    public void Valid_signature_returns_the_envelope()
    {
        var body = SubscriptionEvent();

        var stripeEvent = hook.Verifier().Verify(body, hook.Header(body));

        Assert.Equal(StripeWebhook.EventId, stripeEvent.Id);
        Assert.Equal("customer.subscription.updated", stripeEvent.Type);
        Assert.False(stripeEvent.Livemode);
        Assert.Equal(StripeWebhook.ApiVersion, stripeEvent.ApiVersion);
        Assert.Equal(StripeWebhook.Now.AddSeconds(-2), stripeEvent.Created);
        Assert.Equal(StripeWebhook.SubscriptionId, stripeEvent.DataObject.Id);
        Assert.Equal("subscription", stripeEvent.DataObject.ObjectType);
        Assert.Equal(StripeWebhook.CustomerId, stripeEvent.DataObject.CustomerId);
        Assert.Equal("active", stripeEvent.DataObject.Status);
        Assert.False(stripeEvent.DataObject.CancelAtPeriodEnd);
        Assert.Null(stripeEvent.DataObject.CancelAt);
        Assert.Null(stripeEvent.PreviousAttributes);
        Assert.Empty(hook.VerifierLog.Entries);
    }

    [Fact]
    public void Body_changed_by_one_byte_is_rejected()
    {
        var body = SubscriptionEvent();
        var header = hook.Header(body);
        body[^2] ^= 0x01;

        Assert.Equal(VerificationFailure.InvalidSignature, Rejected(body, header).Failure);
    }

    [Fact]
    public void Wrong_secret_is_rejected()
    {
        var body = SubscriptionEvent();

        var e = Rejected(body, StripeWebhook.Header(StripeWebhook.NewSecret(), body));

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
        var entry = Assert.Single(hook.VerifierLog.Entries);
        Assert.Equal(1001, entry.EventId.Id);
        Assert.Contains("InvalidSignature", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Any_matching_v1_is_accepted()
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;
        var other = StripeWebhook.Sign(StripeWebhook.NewSecret(), t, body);
        var header = $"t={t},v1={other},v1={StripeWebhook.Sign(hook.Secret, t, body)}";

        Assert.Equal(StripeWebhook.EventId, hook.Verifier().Verify(body, header).Id);
    }

    [Fact]
    public void Second_configured_secret_is_accepted_during_a_rotation()
    {
        var newSecret = StripeWebhook.NewSecret();
        hook.Options.WebhookSecrets.Add(newSecret);
        var body = SubscriptionEvent();

        Assert.Equal(StripeWebhook.EventId, hook.Verifier().Verify(body, StripeWebhook.Header(newSecret, body)).Id);
    }

    [Fact]
    public void Only_v0_is_rejected_as_malformed()
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;

        var e = Rejected(body, $"t={t},v0={StripeWebhook.Sign(hook.Secret, t, body)}");

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public void Valid_v0_next_to_a_wrong_v1_does_not_pass()
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;
        var header = $"t={t},v1={new string('a', 64)},v0={StripeWebhook.Sign(hook.Secret, t, body)}";

        Assert.Equal(VerificationFailure.InvalidSignature, Rejected(body, header).Failure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_header_is_rejected(string? header)
    {
        Assert.Equal(VerificationFailure.MalformedData, Rejected(SubscriptionEvent(), header).Failure);
    }

    [Fact]
    public void Missing_t_is_rejected()
    {
        var body = SubscriptionEvent();

        var e = Rejected(body, $"v1={StripeWebhook.Sign(hook.Secret, StripeWebhook.UnixNow, body)}");

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Fact]
    public void Two_t_values_are_rejected()
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;

        var e = Rejected(body, $"t={t},t={t},v1={StripeWebhook.Sign(hook.Secret, t, body)}");

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("+1764842400")]
    [InlineData("1.5")]
    [InlineData("99999999999999999999999")]
    public void Invalid_t_is_rejected(string t)
    {
        var body = SubscriptionEvent();

        var e = Rejected(body, $"t={t},v1={StripeWebhook.Sign(hook.Secret, StripeWebhook.UnixNow, body)}");

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Theory]
    [InlineData("zz")]
    [InlineData("abc")]
    public void Non_hex_or_short_v1_is_ignored(string bad)
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;
        var badHex = bad == "zz" ? new string('z', 64) : bad;

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, $"t={t},v1={badHex}").Failure);
        Assert.Equal(StripeWebhook.EventId, hook.Verifier().Verify(body, $"t={t},v1={badHex},v1={StripeWebhook.Sign(hook.Secret, t, body)}").Id);
    }

    [Fact]
    public void Spaces_and_unknown_keys_are_ignored()
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;
        var header = $" t={t} , foo=bar,novalue, v1={StripeWebhook.Sign(hook.Secret, t, body)} ";

        Assert.Equal(StripeWebhook.EventId, hook.Verifier().Verify(body, header).Id);
    }

    [Fact]
    public void Uppercase_hex_is_accepted()
    {
        var body = SubscriptionEvent();
        var t = StripeWebhook.UnixNow;

        Assert.Equal(StripeWebhook.EventId, hook.Verifier().Verify(body, $"t={t},v1={StripeWebhook.Sign(hook.Secret, t, body).ToUpperInvariant()}").Id);
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public void Timestamp_at_exactly_the_tolerance_passes(int offsetSeconds)
    {
        var body = SubscriptionEvent();

        Assert.Equal(StripeWebhook.EventId, hook.Verifier().Verify(body, hook.Header(body, StripeWebhook.UnixNow + offsetSeconds)).Id);
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void Timestamp_one_second_over_the_tolerance_fails(int offsetSeconds)
    {
        var body = SubscriptionEvent();

        var e = Rejected(body, hook.Header(body, StripeWebhook.UnixNow + offsetSeconds));

        Assert.Equal(VerificationFailure.TimestampOutOfTolerance, e.Failure);
        Assert.True(hook.VerifierLog.HasEvent(1001));
    }

    [Fact]
    public void Tolerance_follows_the_option()
    {
        hook.Options.WebhookTolerance = TimeSpan.FromSeconds(30);
        var body = SubscriptionEvent();

        Assert.Equal(VerificationFailure.TimestampOutOfTolerance, Rejected(body, hook.Header(body, StripeWebhook.UnixNow - 31)).Failure);
    }

    [Fact]
    public void Timestamp_far_in_the_future_fails_after_the_signature()
    {
        var body = SubscriptionEvent();
        var t = 253402300800L * 10;

        Assert.Equal(VerificationFailure.TimestampOutOfTolerance, Rejected(body, hook.Header(body, t)).Failure);
    }

    [Fact]
    public void Tolerance_is_checked_after_the_signature()
    {
        var body = SubscriptionEvent();
        var old = StripeWebhook.UnixNow - 3600;

        var e = Rejected(body, $"t={old},v1={new string('0', 64)}");

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
    }

    [Fact]
    public void Livemode_event_with_a_test_key_is_rejected()
    {
        var body = SubscriptionEvent(livemode: true);

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, Rejected(body, hook.Header(body)).Failure);
    }

    [Fact]
    public void Test_event_with_a_live_key_is_rejected()
    {
        var live = new StripeWebhook(live: true);
        var body = SubscriptionEvent();

        var e = Assert.Throws<SignatureVerificationException>(() => live.Verifier().Verify(body, live.Header(body)));

        Assert.Equal(VerificationFailure.EnvironmentNotAccepted, e.Failure);
    }

    [Fact]
    public void Live_event_with_a_live_key_is_accepted()
    {
        var live = new StripeWebhook(live: true);
        var body = SubscriptionEvent(livemode: true);

        Assert.True(live.Verifier().Verify(body, live.Header(body)).Livemode);
    }

    [Fact]
    public void Connect_event_is_rejected()
    {
        var body = SubscriptionEvent(account: "acct_1QaBcD2eFgH3iJ4k");

        Assert.Equal(VerificationFailure.AppIdentityMismatch, Rejected(body, hook.Header(body)).Failure);
    }

    [Fact]
    public void Body_over_1_MiB_is_rejected_before_the_hmac()
    {
        var body = new byte[(1024 * 1024) + 1];

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Fact]
    public void Body_of_exactly_1_MiB_reaches_the_json_check()
    {
        var body = Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024));

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Fact]
    public void Header_over_the_limit_is_rejected()
    {
        var body = SubscriptionEvent();
        var header = hook.Header(body) + "," + string.Join(',', Enumerable.Repeat("x=" + new string('a', 100), 100));

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, header).Failure);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k"}""")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k","type":"x.y","created":1,"livemode":false}""")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k","type":"x.y","created":1,"data":{"object":{"id":"ch_3QaBcD2eFgH3iJ4k","object":"charge"}}}""")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k","type":"","created":1,"livemode":false,"data":{"object":{"id":"ch_3QaBcD2eFgH3iJ4k","object":"charge"}}}""")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k","type":"x.y","created":-99999999999999,"livemode":false,"data":{"object":{"id":"ch_3QaBcD2eFgH3iJ4k","object":"charge"}}}""")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k","type":"x.y","created":1,"livemode":false,"data":{"object":"ch_3QaBcD2eFgH3iJ4k"}}""")]
    [InlineData("""{"id":"evt_1QaBcD2eFgH3iJ4k","type":"x.y","created":"1","livemode":false,"data":{"object":{"id":"ch_3QaBcD2eFgH3iJ4k","object":"charge"}}}""")]
    public void Invalid_or_incomplete_json_with_a_valid_signature_is_malformed(string json)
    {
        var body = StripeWebhook.Body(json);

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Theory]
    [InlineData("evt_")]
    [InlineData("evt 1QaBcD")]
    [InlineData("evt_1Qa/BcD")]
    [InlineData("evt_1Qa%2FBcD")]
    [InlineData("evt_..")]
    [InlineData("EVT_1QaBcD")]
    [InlineData("_1QaBcD")]
    public void Event_id_with_an_invalid_shape_is_malformed(string id)
    {
        var body = StripeWebhook.Event("customer.subscription.updated", StripeWebhook.Subscription(), id: id);

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Fact]
    public void Over_long_event_id_is_malformed()
    {
        var body = StripeWebhook.Event("customer.subscription.updated", StripeWebhook.Subscription(), id: "evt_" + new string('a', 252));

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Theory]
    [InlineData("""{"object":"invoice","billing_reason":"upcoming","customer":"cus_QaBcD2eFgH3iJ4"}""", "invoice")]
    [InlineData("""{"id":"ch_3Qa/../x","object":"charge"}""", "charge")]
    [InlineData("""{"id":"","object":""}""", null)]
    [InlineData("""{"id":"ch_3QaBcD2eFgH3iJ4k"}""", null)]
    public void Signed_event_with_a_missing_or_invalid_object_id_is_accepted(string dataObject, string? objectType)
    {
        var body = StripeWebhook.Event("invoice.upcoming", dataObject);

        var stripeEvent = hook.Verifier().Verify(body, hook.Header(body));

        Assert.Equal(StripeWebhook.EventId, stripeEvent.Id);
        Assert.Equal(objectType, stripeEvent.DataObject.ObjectType);
        Assert.True(stripeEvent.DataObject.Id is null || stripeEvent.DataObject.Id == "ch_3QaBcD2eFgH3iJ4k");
        Assert.Empty(hook.VerifierLog.Entries);
    }

    [Fact]
    public void Referenced_id_with_an_invalid_shape_reads_as_null()
    {
        var body = StripeWebhook.Event("charge.refunded", """{"id":"ch_3QaBcD2eFgH3iJ4k","object":"charge","payment_intent":"pi_3Qa BcD","customer":"cus_a/b"}""");

        var data = hook.Verifier().Verify(body, hook.Header(body)).DataObject;

        Assert.Equal(StripeWebhook.ChargeId, data.Id);
        Assert.Null(data.PaymentIntentId);
        Assert.Null(data.CustomerId);
    }

    [Fact]
    public void Unexpected_field_types_are_read_as_missing()
    {
        var body = StripeWebhook.Event(
            "checkout.session.completed",
            """{"id":"cs_test_a1B2c3D4e5","object":"checkout.session","customer":{"id":"cus_QaBcD2eFgH3iJ4"},"subscription":null,"payment_intent":7,"mode":["payment"],"status":false,"cancel_at_period_end":"yes","cancel_at":"soon"}""");

        var stripeEvent = hook.Verifier().Verify(body, hook.Header(body));

        Assert.Null(stripeEvent.DataObject.CustomerId);
        Assert.Null(stripeEvent.DataObject.SubscriptionId);
        Assert.Null(stripeEvent.DataObject.PaymentIntentId);
        Assert.Null(stripeEvent.DataObject.Mode);
        Assert.Null(stripeEvent.DataObject.Status);
        Assert.Null(stripeEvent.DataObject.CancelAtPeriodEnd);
        Assert.Null(stripeEvent.DataObject.CancelAt);
    }

    [Fact]
    public void Invoice_subscription_is_read_from_the_basil_parent_path()
    {
        var body = StripeWebhook.Event(
            "invoice.paid",
            $$$"""{"id":"{{{StripeWebhook.InvoiceId}}}","object":"invoice","billing_reason":"subscription_cycle","parent":{"type":"subscription_details","subscription_details":{"subscription":"{{{StripeWebhook.SubscriptionId}}}"}} }""");

        var stripeEvent = hook.Verifier().Verify(body, hook.Header(body));

        Assert.Equal(StripeWebhook.SubscriptionId, stripeEvent.DataObject.SubscriptionId);
        Assert.Equal("subscription_cycle", stripeEvent.DataObject.BillingReason);
    }

    [Fact]
    public void Invoice_subscription_is_read_from_the_pre_basil_field()
    {
        var body = StripeWebhook.Event(
            "invoice.paid",
            $$"""{"id":"{{StripeWebhook.InvoiceId}}","object":"invoice","subscription":"{{StripeWebhook.SubscriptionId}}"}""");

        Assert.Equal(StripeWebhook.SubscriptionId, hook.Verifier().Verify(body, hook.Header(body)).DataObject.SubscriptionId);
    }

    [Fact]
    public void Previous_attributes_give_the_keys_and_the_old_status()
    {
        var body = StripeWebhook.Event(
            "customer.subscription.updated",
            StripeWebhook.Subscription(),
            """{"status":"past_due","cancel_at":null,"items":{"object":"list","data":[]}}""");

        var previous = hook.Verifier().Verify(body, hook.Header(body)).PreviousAttributes;

        Assert.NotNull(previous);
        Assert.Equal(["status", "cancel_at", "items"], previous.Keys);
        Assert.Equal("past_due", previous.Status);
        Assert.True(previous.PlanChanged); // no old items, one current item
    }

    [Fact]
    public void Cancel_at_is_read_as_a_time()
    {
        var body = StripeWebhook.Event("customer.subscription.updated", StripeWebhook.Subscription(cancelAt: "1767520800"));

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1767520800), hook.Verifier().Verify(body, hook.Header(body)).DataObject.CancelAt);
    }

    [Fact]
    public void Nothing_secret_is_logged_or_put_in_a_message()
    {
        var body = SubscriptionEvent();
        var header = StripeWebhook.Header(StripeWebhook.NewSecret(), body);

        var e = Rejected(body, header);

        var texts = hook.VerifierLog.Entries.Select(x => x.Message).Append(e.Message).ToList();
        foreach (var text in texts)
        {
            Assert.DoesNotContain(hook.Secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(hook.Options.SecretKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain(header, text, StringComparison.Ordinal);
            Assert.DoesNotContain(StripeWebhook.SubscriptionId, text, StringComparison.Ordinal);
            Assert.DoesNotContain(StripeWebhook.CustomerId, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Constructor_rejects_missing_configuration()
    {
        var clock = TimeProvider.System;
        var log = new ListLogger<StripeWebhookVerifier>();

        var noSecrets = new StripeOptions { SecretKey = StripeWebhook.Key("sk_test_") };
        Assert.Throws<StoreConfigurationException>(() => new StripeWebhookVerifier(Microsoft.Extensions.Options.Options.Create(noSecrets), clock, log));

        var badKey = new StripeOptions { SecretKey = StripeWebhook.Key("pk_test_") };
        badKey.WebhookSecrets.Add(StripeWebhook.NewSecret());
        var e = Assert.Throws<StoreConfigurationException>(() => new StripeWebhookVerifier(Microsoft.Extensions.Options.Options.Create(badKey), clock, log));
        Assert.DoesNotContain(badKey.SecretKey, e.Message, StringComparison.Ordinal);

        var zeroTolerance = new StripeOptions { SecretKey = StripeWebhook.Key("sk_test_"), WebhookTolerance = TimeSpan.Zero };
        zeroTolerance.WebhookSecrets.Add(StripeWebhook.NewSecret());
        Assert.Throws<StoreConfigurationException>(() => new StripeWebhookVerifier(Microsoft.Extensions.Options.Options.Create(zeroTolerance), clock, log));

        Assert.Throws<ArgumentNullException>(() => new StripeWebhookVerifier(null!, clock, log));
    }

    [Fact]
    public void Test_secret_key_kinds_set_the_expected_mode()
    {
        foreach (var (prefix, live) in new[] { ("sk_test_", false), ("rk_test_", false), ("sk_live_", true), ("rk_live_", true) })
        {
            var options = new StripeOptions { SecretKey = StripeWebhook.Key(prefix) };
            var secret = StripeWebhook.NewSecret();
            options.WebhookSecrets.Add(secret);
            var verifier = new StripeWebhookVerifier(Microsoft.Extensions.Options.Options.Create(options), new Microsoft.Extensions.Time.Testing.FakeTimeProvider(StripeWebhook.Now), new ListLogger<StripeWebhookVerifier>());
            var body = SubscriptionEvent(livemode: live);

            Assert.Equal(live, verifier.Verify(body, StripeWebhook.Header(secret, body)).Livemode);
        }
    }
}
