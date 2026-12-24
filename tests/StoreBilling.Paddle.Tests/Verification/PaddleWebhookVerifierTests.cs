// Fixture provenance. Most tests sign with PaddleWebhook.Sign, which follows the same scheme as the
// verifier, so a shared mistake in the scheme would pass them. Known_answer_vector uses values that
// were computed once outside this code base, from the documented scheme (HMAC-SHA256 over
// "{ts}:{raw body}", hex): the secret, ts and body below are made up (no real secret or ID), and the
// h1 was made with two tools that agree:
//   printf '%s' '<ts>:' | cat - body.json | openssl dgst -sha256 -hmac '<secret>'
//   python3: hmac.new(secret.encode(), f"{ts}:".encode() + body, hashlib.sha256).hexdigest()
// ts 1796378400 is 2026-12-04T10:00:00Z, the fixed clock of PaddleWebhook.Now.

using System.Text;
using StoreBilling.Paddle.Tests.Fakes;

namespace StoreBilling.Paddle.Tests.Verification;

public sealed class PaddleWebhookVerifierTests
{
    private readonly PaddleWebhook hook = new();

    private SignatureVerificationException Rejected(byte[] body, string? header)
    {
        var verifier = hook.Verifier();
        return Assert.Throws<SignatureVerificationException>(() => verifier.Verify(body, header));
    }

    [Fact]
    public void Valid_signature_returns_the_envelope()
    {
        var body = PaddleWebhook.Event();

        var paddleEvent = hook.Verifier().Verify(body, hook.Header(body));

        Assert.Equal(PaddleWebhook.EventId, paddleEvent.EventId);
        Assert.Equal("subscription.activated", paddleEvent.EventType);
        Assert.Equal(PaddleWebhook.NotificationId, paddleEvent.NotificationId);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 59, 58, TimeSpan.Zero).AddTicks(1234560), paddleEvent.OccurredAt);
        Assert.Equal(PaddleWebhook.SubscriptionId, paddleEvent.Data.Id);
        Assert.Empty(hook.VerifierLog.Entries);
    }

    [Fact]
    public void Notification_id_is_optional_and_data_without_id_reads_as_null()
    {
        var body = PaddleWebhook.Event(data: "{\"status\":\"active\"}", notificationId: null);

        var paddleEvent = hook.Verifier().Verify(body, hook.Header(body));

        Assert.Null(paddleEvent.NotificationId);
        Assert.Null(paddleEvent.Data.Id);
    }

    [Fact]
    public void Known_answer_vector()
    {
        const string secret = "pdl_ntfset_00000000000000000000000000000000";
        const string body = "{\"event_id\":\"evt_01hv8x4k2n3p5q6r7s8t9v0w1x\",\"event_type\":\"subscription.activated\",\"occurred_at\":\"2026-12-04T09:59:58.123456Z\",\"notification_id\":\"ntf_01hv8x4k2n3p5q6r7s8t9v0w1x\",\"data\":{\"id\":\"sub_01hv8x4k2n3p5q6r7s8t9v0w1x\",\"status\":\"active\"}}";
        const string h1 = "7a21a8e0017b3a0f157fe0e88c6a27bde6cecb14013eeedf04d3a5858b4c1263";
        hook.Options.WebhookSecrets.Clear();
        hook.Options.WebhookSecrets.Add(secret);

        var paddleEvent = hook.Verifier().Verify(Encoding.UTF8.GetBytes(body), $"ts=1796378400;h1={h1}");

        Assert.Equal("subscription.activated", paddleEvent.EventType);
        Assert.Equal(PaddleWebhook.SubscriptionId, paddleEvent.Data.Id);
    }

    [Fact]
    public void Known_answer_vector_with_one_changed_digit_is_rejected()
    {
        const string secret = "pdl_ntfset_00000000000000000000000000000000";
        const string body = "{\"event_id\":\"evt_01hv8x4k2n3p5q6r7s8t9v0w1x\",\"event_type\":\"subscription.activated\",\"occurred_at\":\"2026-12-04T09:59:58.123456Z\",\"notification_id\":\"ntf_01hv8x4k2n3p5q6r7s8t9v0w1x\",\"data\":{\"id\":\"sub_01hv8x4k2n3p5q6r7s8t9v0w1x\",\"status\":\"active\"}}";
        hook.Options.WebhookSecrets.Clear();
        hook.Options.WebhookSecrets.Add(secret);

        var e = Rejected(Encoding.UTF8.GetBytes(body), $"ts=1796378400;h1=7a21a8e0017b3a0f157fe0e88c6a27bde6cecb14013eeedf04d3a5858b4c1262");

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
    }

    [Fact]
    public void Signature_is_over_ts_colon_body()
    {
        var body = PaddleWebhook.Event();
        var ts = PaddleWebhook.UnixNow;
        // A "." separator (the Stripe form) must not verify.
        var dot = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(hook.Secret),
            Encoding.UTF8.GetBytes($"{ts}.{Encoding.UTF8.GetString(body)}"))).ToLowerInvariant();
        var wrong = $"ts={ts};h1={dot}";

        Assert.Equal(VerificationFailure.InvalidSignature, Rejected(body, wrong).Failure);
    }

    [Fact]
    public void Body_changed_by_one_byte_is_rejected()
    {
        var body = PaddleWebhook.Event();
        var header = hook.Header(body);
        body[^2] ^= 0x01;

        Assert.Equal(VerificationFailure.InvalidSignature, Rejected(body, header).Failure);
    }

    [Fact]
    public void Added_whitespace_in_the_body_is_rejected()
    {
        var body = PaddleWebhook.Event();
        var header = hook.Header(body);

        Assert.Equal(VerificationFailure.InvalidSignature, Rejected([.. body, (byte)'\n'], header).Failure);
    }

    [Fact]
    public void Wrong_secret_is_rejected_and_logged_without_values()
    {
        var body = PaddleWebhook.Event();

        var e = Rejected(body, PaddleWebhook.Header(PaddleWebhook.NewSecret(), body));

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
        var entry = Assert.Single(hook.VerifierLog.Entries);
        Assert.Equal(1001, entry.EventId.Id);
        Assert.DoesNotContain(hook.Secret, entry.Message + e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(PaddleWebhook.EventId, entry.Message + e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Second_h1_matches_during_rotation()
    {
        var body = PaddleWebhook.Event();
        var ts = PaddleWebhook.UnixNow;
        var header = $"ts={ts};h1={PaddleWebhook.Sign(PaddleWebhook.NewSecret(), ts, body)};h1={PaddleWebhook.Sign(hook.Secret, ts, body)}";

        Assert.Equal(PaddleWebhook.EventId, hook.Verifier().Verify(body, header).EventId);
    }

    [Fact]
    public void Second_configured_secret_matches()
    {
        var other = PaddleWebhook.NewSecret();
        hook.Options.WebhookSecrets.Add(other);
        var body = PaddleWebhook.Event();

        Assert.Equal(PaddleWebhook.EventId, hook.Verifier().Verify(body, PaddleWebhook.Header(other, body)).EventId);
    }

    [Fact]
    public void Unknown_fields_and_spaces_in_the_header_are_ignored()
    {
        var body = PaddleWebhook.Event();
        var ts = PaddleWebhook.UnixNow;
        var header = $" h0=zz ; ts={ts} ; h1={PaddleWebhook.Sign(hook.Secret, ts, body)} ;future=1";

        Assert.Equal(PaddleWebhook.EventId, hook.Verifier().Verify(body, header).EventId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("garbage")]
    [InlineData("ts=abc;h1=00")]
    [InlineData("ts=1")]
    [InlineData("h1=0000000000000000000000000000000000000000000000000000000000000000")]
    public void Missing_or_malformed_header_is_rejected(string? header)
    {
        var body = PaddleWebhook.Event();

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, header).Failure);
    }

    [Fact]
    public void Header_over_eight_kibibytes_is_rejected_even_with_a_valid_signature()
    {
        var body = PaddleWebhook.Event();
        var header = hook.Header(body) + ";pad=" + new string('x', 8 * 1024);

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, header).Failure);
    }

    [Theory]
    [InlineData("zz")]
    [InlineData("0000")]
    public void A_bad_h1_next_to_a_good_one_is_ignored(string bad)
    {
        var body = PaddleWebhook.Event();
        var ts = PaddleWebhook.UnixNow;
        var header = $"ts={ts};h1={bad};h1={PaddleWebhook.Sign(hook.Secret, ts, body)}";

        Assert.Equal(PaddleWebhook.EventId, hook.Verifier().Verify(body, header).EventId);
    }

    [Fact]
    public void Two_timestamps_are_rejected()
    {
        var body = PaddleWebhook.Event();
        var ts = PaddleWebhook.UnixNow;
        var header = $"ts={ts};ts={ts};h1={PaddleWebhook.Sign(hook.Secret, ts, body)}";

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, header).Failure);
    }

    [Fact]
    public void Non_hex_h1_is_rejected()
    {
        var body = PaddleWebhook.Event();
        var header = $"ts={PaddleWebhook.UnixNow};h1={new string('z', 64)}";

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, header).Failure);
    }

    [Fact]
    public void Body_over_one_mebibyte_is_rejected()
    {
        var body = new byte[(1024 * 1024) + 1];

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Fact]
    public void Invalid_json_with_valid_signature_is_malformed()
    {
        var body = Encoding.UTF8.GetBytes("{not json");

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    [Theory]
    [InlineData("{\"event_type\":\"a.b\",\"occurred_at\":\"2026-12-04T09:59:58Z\",\"data\":{}}")]
    [InlineData("{\"event_id\":\"bad id\",\"event_type\":\"a.b\",\"occurred_at\":\"2026-12-04T09:59:58Z\",\"data\":{}}")]
    [InlineData("{\"event_id\":\"evt_01hv8x4k2n\",\"occurred_at\":\"2026-12-04T09:59:58Z\",\"data\":{}}")]
    [InlineData("{\"event_id\":\"evt_01hv8x4k2n\",\"event_type\":\"a.b\",\"occurred_at\":\"yesterday\",\"data\":{}}")]
    [InlineData("{\"event_id\":\"evt_01hv8x4k2n\",\"event_type\":\"a.b\",\"occurred_at\":\"2026-12-04T09:59:58Z\"}")]
    [InlineData("{\"event_id\":\"evt_01hv8x4k2n\",\"event_type\":\"a.b\",\"occurred_at\":\"2026-12-04T09:59:58Z\",\"data\":[]}")]
    public void Envelope_without_a_valid_field_is_malformed(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);

        Assert.Equal(VerificationFailure.MalformedData, Rejected(body, hook.Header(body)).Failure);
    }

    // Clock skew

    [Theory]
    [InlineData(-5)]
    [InlineData(5)]
    [InlineData(0)]
    public void Timestamp_at_exactly_the_tolerance_passes(int offsetSeconds)
    {
        var body = PaddleWebhook.Event();

        var paddleEvent = hook.Verifier().Verify(body, hook.Header(body, PaddleWebhook.UnixNow + offsetSeconds));

        Assert.Equal(PaddleWebhook.EventId, paddleEvent.EventId);
    }

    [Theory]
    [InlineData(-6)]
    [InlineData(6)]
    public void Timestamp_one_second_over_the_tolerance_fails(int offsetSeconds)
    {
        var body = PaddleWebhook.Event();

        var e = Rejected(body, hook.Header(body, PaddleWebhook.UnixNow + offsetSeconds));

        Assert.Equal(VerificationFailure.TimestampOutOfTolerance, e.Failure);
    }

    [Fact]
    public void Tolerance_follows_the_clock_of_the_host()
    {
        var body = PaddleWebhook.Event();
        var header = hook.Header(body);
        var verifier = hook.Verifier();

        hook.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(PaddleWebhook.EventId, verifier.Verify(body, header).EventId);

        hook.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(
            VerificationFailure.TimestampOutOfTolerance,
            Assert.Throws<SignatureVerificationException>(() => verifier.Verify(body, header)).Failure);
    }

    [Fact]
    public void Custom_tolerance_is_used()
    {
        hook.Options.WebhookTolerance = TimeSpan.FromMinutes(10);
        var body = PaddleWebhook.Event();

        Assert.Equal(PaddleWebhook.EventId, hook.Verifier().Verify(body, hook.Header(body, PaddleWebhook.UnixNow - 600)).EventId);
        Assert.Equal(
            VerificationFailure.TimestampOutOfTolerance,
            Rejected(body, hook.Header(body, PaddleWebhook.UnixNow - 601)).Failure);
    }

    [Fact]
    public void Bad_signature_with_an_old_timestamp_is_an_invalid_signature()
    {
        var body = PaddleWebhook.Event();

        var e = Rejected(body, PaddleWebhook.Header(PaddleWebhook.NewSecret(), body, PaddleWebhook.UnixNow - 3600));

        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
    }

    [Fact]
    public void Timestamp_beyond_the_date_range_is_out_of_tolerance()
    {
        var body = PaddleWebhook.Event();

        var e = Rejected(body, hook.Header(body, long.MaxValue));

        Assert.Equal(VerificationFailure.TimestampOutOfTolerance, e.Failure);
    }

    // Constructor checks

    [Fact]
    public void No_secret_is_a_configuration_error()
    {
        hook.Options.WebhookSecrets.Clear();

        Assert.Throws<StoreConfigurationException>(() => hook.Verifier());
    }

    [Theory]
    [InlineData("whsec_abc")]
    [InlineData("pdl_ntfset_")]
    [InlineData("pdl_ntfset_a b")]
    [InlineData("")]
    public void Secret_with_a_wrong_shape_is_a_configuration_error(string secret)
    {
        hook.Options.WebhookSecrets.Clear();
        hook.Options.WebhookSecrets.Add(secret);

        var e = Assert.Throws<StoreConfigurationException>(() => hook.Verifier());
        Assert.DoesNotContain("whsec_abc", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3601)]
    public void Tolerance_out_of_range_is_a_configuration_error(int seconds)
    {
        hook.Options.WebhookTolerance = TimeSpan.FromSeconds(seconds);

        Assert.Throws<StoreConfigurationException>(() => hook.Verifier());
    }

    [Fact]
    public void Default_tolerance_is_five_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), new PaddleOptions().WebhookTolerance);
    }
}
