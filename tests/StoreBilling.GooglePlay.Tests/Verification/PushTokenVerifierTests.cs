using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Tests.TestOidc;

namespace StoreBilling.GooglePlay.Tests.Verification;

public sealed class PushTokenVerifierTests : IDisposable
{
    private readonly TestOidcKey key = new();
    private readonly PushVerifierHarness harness = new();

    public PushTokenVerifierTests()
    {
        harness.Handler.Serve(harness.CertificatesUrl, key.Jwks());
    }

    public void Dispose()
    {
        harness.Dispose();
        key.Dispose();
    }

    [Fact]
    public async Task Valid_token_is_accepted()
    {
        await harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid())));

        Assert.Single(harness.Handler.Requests);
    }

    [Fact]
    public async Task Keys_are_read_once_for_many_tokens()
    {
        await harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid())));
        await harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid())));

        Assert.Single(harness.Handler.Requests);
    }

    [Theory]
    [InlineData("bearer ")]
    [InlineData("BEARER ")]
    public async Task Scheme_is_case_insensitive(string scheme)
    {
        await harness.Verifier.VerifyAsync(scheme + key.Sign(PushClaims.Valid()));
    }

    [Theory]
    [InlineData("https://accounts.google.com")]
    [InlineData("accounts.google.com")]
    public async Task Both_google_issuers_are_accepted(string issuer)
    {
        var claims = PushClaims.Valid();
        claims["iss"] = issuer;

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(claims)));
    }

    [Fact]
    public async Task Audience_as_array_is_accepted()
    {
        var claims = PushClaims.Valid();
        claims["aud"] = new JsonArray(PushClaims.Audience);

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(claims)));
    }

    [Fact]
    public async Task Email_is_compared_without_case()
    {
        var claims = PushClaims.Valid();
        claims["email"] = PushClaims.Email.ToUpperInvariant();

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(claims)));
    }

    [Fact]
    public async Task Email_verified_as_string_is_accepted()
    {
        var claims = PushClaims.Valid();
        claims["email_verified"] = "true";

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(claims)));
    }

    [Fact]
    public async Task Token_expired_inside_the_clock_tolerance_is_accepted()
    {
        var claims = PushClaims.Valid(DateTimeOffset.UtcNow.AddHours(-1));
        claims["exp"] = DateTimeOffset.UtcNow.AddSeconds(-30).ToUnixTimeSeconds();

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(claims)));
    }

    [Fact]
    public async Task Key_id_is_not_needed_to_find_the_key()
    {
        // Google.Apis.Auth tries every Google key; the signature is still checked.
        await harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid(), keyId: "not-in-the-jwks")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("Bearer")]
    [InlineData("Bearer ")]
    [InlineData("Bearer    ")]
    [InlineData("Bearer not-a-jwt")]
    [InlineData("Bearer a.b")]
    [InlineData("Bearer a.b.c.d")]
    [InlineData("Bearer ..")]
    [InlineData("Bearer a*b.c.d")]
    [InlineData("Bearer a.b.c")]
    public async Task Malformed_header_is_rejected(string? header)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(header));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Empty(harness.Handler.Requests);
    }

    [Fact]
    public async Task Header_longer_than_8_KiB_is_rejected()
    {
        var header = "Bearer " + new string('a', PushTokenVerifier.MaxHeaderLength);

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(header));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
    }

    [Theory]
    [InlineData("[]", "{}")]
    [InlineData("{\"alg\":\"RS256\"}", "not json")]
    [InlineData("{\"alg\":\"RS256\"}", "null")]
    [InlineData("{\"alg\":\"RS256\"}", "{\"iat\":\"not a number\"}")]
    [InlineData("{\"alg\":\"RS256\"}", "{\"sub\":{\"nested\":true}}")]
    public async Task Token_with_unreadable_parts_is_rejected(string headerJson, string claimsJson)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(key.Sign(headerJson, claimsJson))));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Empty(harness.Handler.Requests);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("HS256")]
    [InlineData("ES256")]
    [InlineData("rs256")]
    public async Task Algorithm_other_than_RS256_is_rejected_before_the_keys_are_read(string alg)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid(), alg))));

        Assert.Equal(VerificationFailure.UnsupportedAlgorithm, e.Failure);
        Assert.Empty(harness.Handler.Requests);
    }

    [Theory]
    [InlineData("{\"alg\":\"RS256\",\"Alg\":\"ES256\"}")]
    [InlineData("{\"alg\":\"RS256\",\"alg\":\"ES256\"}")]
    [InlineData("{\"alg\":\"ES256\",\"ALG\":\"RS256\"}")]
    public async Task Duplicate_or_case_variant_algorithm_is_rejected(string headerJson)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(key.Sign(headerJson, PushClaims.Valid().ToJsonString()))));

        Assert.Equal(VerificationFailure.UnsupportedAlgorithm, e.Failure);
        Assert.Empty(harness.Handler.Requests);
    }

    [Theory]
    [InlineData("iat", 100000000000000)]
    [InlineData("exp", 100000000000000)]
    [InlineData("nbf", 100000000000000)]
    [InlineData("iat", 253402300800)]
    [InlineData("exp", long.MaxValue)]
    [InlineData("iat", -1)]
    [InlineData("exp", -1)]
    [InlineData("nbf", -1)]
    [InlineData("exp", long.MinValue)]
    public async Task Time_claim_out_of_range_is_malformed_not_a_key_outage(string claim, long value)
    {
        var claims = PushClaims.Valid();
        claims[claim] = value;

        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(key.Sign(claims))));

        Assert.Equal(VerificationFailure.MalformedData, e.Failure);
        Assert.Empty(harness.Handler.Requests);
        Assert.DoesNotContain(harness.Logger.Entries, x => x.EventId.Id == 1002);
    }

    [Fact]
    public async Task Missing_algorithm_is_rejected()
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(key.Sign("{\"typ\":\"JWT\"}", PushClaims.Valid().ToJsonString()))));

        Assert.Equal(VerificationFailure.UnsupportedAlgorithm, e.Failure);
    }

    [Fact]
    public async Task Changed_payload_is_rejected()
    {
        var token = key.Sign(PushClaims.Valid());
        var parts = token.Split('.');
        var claims = PushClaims.Valid();
        claims["email"] = "other@example.iam.gserviceaccount.com";
        var forged = parts[0] + "." + TestOidcKey.Base64Url(Encoding.UTF8.GetBytes(claims.ToJsonString())) + "." + parts[2];

        await AssertRejected(forged, VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Token_signed_with_another_key_is_rejected()
    {
        using var other = new TestOidcKey(key.KeyId);

        await AssertRejected(other.Sign(PushClaims.Valid()), VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Token_with_unknown_key_id_and_unknown_key_is_rejected()
    {
        using var other = new TestOidcKey("unknown-key");

        await AssertRejected(other.Sign(PushClaims.Valid()), VerificationFailure.InvalidSignature);
    }

    [Theory]
    [InlineData("aud", "https://other.example.com/push")]
    [InlineData("iss", "https://issuer.example.com")]
    public async Task Wrong_issuer_or_audience_is_rejected(string claim, string value)
    {
        var claims = PushClaims.Valid();
        claims[claim] = value;

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Audience_array_with_an_untrusted_value_is_rejected()
    {
        var claims = PushClaims.Valid();
        claims["aud"] = new JsonArray(PushClaims.Audience, "https://other.example.com/push");

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Missing_audience_is_rejected()
    {
        var claims = PushClaims.Valid();
        claims.Remove("aud");

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("[\"https://other.example.com/push\"]")]
    [InlineData("42")]
    [InlineData("{}")]
    public async Task Audience_that_is_not_the_configured_string_is_rejected(string audJson)
    {
        var claims = PushClaims.Valid();
        claims["aud"] = JsonNode.Parse(audJson);

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Expired_token_is_rejected()
    {
        var claims = PushClaims.Valid(DateTimeOffset.UtcNow.AddHours(-2));
        claims["exp"] = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Token_issued_in_the_future_is_rejected()
    {
        var claims = PushClaims.Valid(DateTimeOffset.UtcNow.AddMinutes(10));

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Theory]
    [InlineData("iat")]
    [InlineData("exp")]
    public async Task Token_without_time_claims_is_rejected(string claim)
    {
        var claims = PushClaims.Valid();
        claims.Remove(claim);

        await AssertRejected(key.Sign(claims), VerificationFailure.InvalidSignature);
    }

    [Fact]
    public async Task Wrong_email_is_rejected()
    {
        var claims = PushClaims.Valid();
        claims["email"] = "other@example.iam.gserviceaccount.com";

        await AssertRejected(key.Sign(claims), VerificationFailure.AppIdentityMismatch);
    }

    [Fact]
    public async Task Missing_email_is_rejected()
    {
        var claims = PushClaims.Valid();
        claims.Remove("email");

        await AssertRejected(key.Sign(claims), VerificationFailure.AppIdentityMismatch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData("false")]
    [InlineData("yes")]
    [InlineData(1)]
    [InlineData(null)]
    public async Task Email_not_verified_is_rejected(object? value)
    {
        var claims = PushClaims.Valid();
        claims["email_verified"] = value switch
        {
            bool b => JsonValue.Create(b),
            string s => JsonValue.Create(s),
            int i => JsonValue.Create(i),
            _ => null,
        };

        await AssertRejected(key.Sign(claims), VerificationFailure.AppIdentityMismatch);
    }

    [Fact]
    public async Task Missing_email_verified_is_rejected()
    {
        var claims = PushClaims.Valid();
        claims.Remove("email_verified");

        await AssertRejected(key.Sign(claims), VerificationFailure.AppIdentityMismatch);
    }

    [Theory]
    [InlineData("", PushClaims.Email)]
    [InlineData(PushClaims.Audience, "")]
    [InlineData("", "")]
    public async Task Push_options_not_set_is_a_configuration_error(string audience, string email)
    {
        using var unconfigured = new PushVerifierHarness(o =>
        {
            o.PushAudience = audience;
            o.PushServiceAccountEmail = email;
        });

        await Assert.ThrowsAsync<StoreConfigurationException>(() => unconfigured.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));
    }

    [Fact]
    public async Task Key_endpoint_error_is_transient_after_one_request()
    {
        using var failing = new PushVerifierHarness();
        failing.Handler.Route(failing.CertificatesUrl, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => failing.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));

        Assert.True(e.IsTransient);
        Assert.Equal(Store.GooglePlay, e.Store);
        Assert.Single(failing.Handler.Requests);
    }

    [Fact]
    public async Task Network_error_is_transient()
    {
        using var failing = new PushVerifierHarness();
        failing.Handler.Route(failing.CertificatesUrl, _ => throw new HttpRequestException("Synthetic network error."));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => failing.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));

        Assert.True(e.IsTransient);
        Assert.Single(failing.Handler.Requests);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"keys\":[]}")]
    [InlineData("{\"keys\":[{\"kty\":\"RSA\"}]}")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public async Task Invalid_key_document_is_transient(string body)
    {
        using var failing = new PushVerifierHarness();
        failing.Handler.Route(failing.CertificatesUrl, _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }));

        var e = await Assert.ThrowsAsync<StoreApiException>(() => failing.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));

        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Key_endpoint_that_does_not_answer_times_out()
    {
        using var slow = new PushVerifierHarness(timeout: TimeSpan.FromMilliseconds(300));
        slow.Handler.Route(slow.CertificatesUrl, async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Not reached.");
        });
        var started = DateTime.UtcNow;

        var e = await Assert.ThrowsAsync<StoreApiException>(() => slow.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));

        Assert.True(e.IsTransient);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(20));
        Assert.Single(slow.Handler.Requests);
    }

    [Fact]
    public async Task Timeout_from_a_host_handler_is_transient_and_logged_as_a_timeout()
    {
        using var failing = new PushVerifierHarness();
        failing.Handler.Route(failing.CertificatesUrl, _ => throw new Polly.Timeout.TimeoutRejectedException());

        var e = await Assert.ThrowsAsync<StoreApiException>(() => failing.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));

        Assert.True(e.IsTransient);
        Assert.Contains(failing.Logger.Entries, x => x.Message.Contains("timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var slow = new PushVerifierHarness();
        slow.Handler.Route(slow.CertificatesUrl, async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Not reached.");
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slow.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid())), cts.Token));
    }

    [Fact]
    public async Task Keys_are_cached_per_url()
    {
        using var otherKey = new TestOidcKey("test-key-2");
        var otherUrl = PushVerifierHarness.UniqueUrl();
        harness.Handler.Serve(otherUrl, otherKey.Jwks());
        var otherVerifier = harness.CreateVerifier(otherUrl);

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid())));
        await otherVerifier.VerifyAsync(Bearer(otherKey.Sign(PushClaims.Valid())));

        // Each URL keeps only its own keys.
        await AssertRejected(otherKey.Sign(PushClaims.Valid()), VerificationFailure.InvalidSignature);
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => otherVerifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid()))));
        Assert.Equal(VerificationFailure.InvalidSignature, e.Failure);
        Assert.Equal(2, harness.Handler.Requests.Count);
    }

    [Fact]
    public async Task Handler_from_the_factory_stays_usable_after_a_key_download()
    {
        var otherUrl = PushVerifierHarness.UniqueUrl();
        harness.Handler.Serve(otherUrl, key.Jwks());

        await harness.Verifier.VerifyAsync(Bearer(key.Sign(PushClaims.Valid())));
        await harness.CreateVerifier(otherUrl).VerifyAsync(Bearer(key.Sign(PushClaims.Valid())));

        Assert.False(harness.Handler.Disposed);
        Assert.Equal(2, harness.Handler.Requests.Count);
    }

    [Fact]
    public async Task Token_and_claims_never_appear_in_exceptions_or_logs()
    {
        var claims = PushClaims.Valid();
        claims["email"] = "secret-sender@example.iam.gserviceaccount.com";
        var wrongAudience = PushClaims.Valid();
        wrongAudience["aud"] = "https://secret-audience.example.com";
        var tokens = new[]
        {
            key.Sign(claims),
            key.Sign(PushClaims.Valid(), "HS256"),
            key.Sign(wrongAudience),
        };

        foreach (var token in tokens)
        {
            var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(token)));
            for (Exception? current = e; current is not null; current = current.InnerException)
            {
                Assert.DoesNotContain(token, current.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(token.Split('.')[1], current.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("secret-", current.Message, StringComparison.Ordinal);
            }
        }

        Assert.NotEmpty(harness.Logger.Entries);
        Assert.All(harness.Logger.Entries, entry =>
        {
            Assert.DoesNotContain("secret-", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("eyJ", entry.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Rejection_is_logged_with_the_failure()
    {
        var claims = PushClaims.Valid();
        claims["email"] = "other@example.iam.gserviceaccount.com";

        await AssertRejected(key.Sign(claims), VerificationFailure.AppIdentityMismatch);

        var entry = Assert.Single(harness.Logger.Entries);
        Assert.Equal(1001, entry.EventId.Id);
        Assert.Contains(nameof(VerificationFailure.AppIdentityMismatch), entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_checks_arguments()
    {
        var options = Options.Create(new GooglePlayOptions());
        Assert.Throws<ArgumentNullException>(() => new PushTokenVerifier(null!, harness.HandlerFactory, NullLogger<PushTokenVerifier>.Instance));
        Assert.Throws<ArgumentNullException>(() => new PushTokenVerifier(options, null!, NullLogger<PushTokenVerifier>.Instance));
        Assert.Throws<ArgumentNullException>(() => new PushTokenVerifier(options, harness.HandlerFactory, null!));
    }

    private static string Bearer(string token) => "Bearer " + token;

    private async Task AssertRejected(string token, VerificationFailure failure)
    {
        var e = await Assert.ThrowsAsync<SignatureVerificationException>(() => harness.Verifier.VerifyAsync(Bearer(token)));
        Assert.Equal(failure, e.Failure);
    }
}
