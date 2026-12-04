using StoreBilling.Stripe.DependencyInjection;
using StoreBilling.Stripe.Tests.Fakes;

namespace StoreBilling.Stripe.Tests.DependencyInjection;

public sealed class StripeOptionsValidatorTests
{
    private static StripeOptions Valid()
    {
        var options = new StripeOptions { SecretKey = StripeWebhook.Key("rk_test_") };
        options.WebhookSecrets.Add(StripeWebhook.NewSecret());
        return options;
    }

    private static string? Validate(StripeOptions options)
    {
        var result = new StripeOptionsValidator().Validate(null, options);
        return result.Succeeded ? null : result.FailureMessage;
    }

    [Fact]
    public void Defaults_with_a_key_and_a_secret_pass()
    {
        var options = Valid();

        Assert.Null(Validate(options));
        Assert.Equal(TimeSpan.FromMinutes(5), options.WebhookTolerance);
        Assert.Equal(StripeApiVersion.Default, options.ApiVersion);
        Assert.Equal("2026-11-18.endive", StripeApiVersion.Default);
        Assert.Equal("account_token", options.AccountTokenMetadataKey);
        Assert.Equal(new Uri("https://api.stripe.com/"), options.ApiBaseUrl);
    }

    [Theory]
    [InlineData("sk_live_")]
    [InlineData("sk_test_")]
    [InlineData("rk_live_")]
    [InlineData("rk_test_")]
    public void Supported_key_kinds_pass(string prefix)
    {
        var options = Valid();
        options.SecretKey = StripeWebhook.Key(prefix);

        Assert.Null(Validate(options));
    }

    [Theory]
    [InlineData("", "SecretKey is required")]
    [InlineData("pk_test_", "publishable key cannot read purchases")]
    [InlineData("pk_live_", "publishable key cannot read purchases")]
    [InlineData("sk_org_", "organization keys are not supported")]
    [InlineData("whsec_", "must start with")]
    [InlineData("sk_", "must start with")]
    public void Unsupported_keys_fail_without_the_key_in_the_message(string prefix, string expected)
    {
        var options = Valid();
        options.SecretKey = prefix.Length == 0 ? "" : StripeWebhook.Key(prefix);

        var message = Validate(options);

        Assert.NotNull(message);
        Assert.Contains(expected, message, StringComparison.Ordinal);
        if (options.SecretKey.Length > 0)
        {
            Assert.DoesNotContain(options.SecretKey, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Webhook_secrets_are_required()
    {
        var options = new StripeOptions { SecretKey = StripeWebhook.Key("rk_test_") };

        Assert.Contains("at least one", Validate(options), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("sk_test_000000")]
    public void Each_webhook_secret_must_be_a_whsec_value(string secret)
    {
        var options = Valid();
        options.WebhookSecrets.Add(secret);

        var message = Validate(options);

        Assert.NotNull(message);
        Assert.Contains("whsec_", message, StringComparison.Ordinal);
        Assert.DoesNotContain(options.WebhookSecrets[0], message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(3600, true)]
    [InlineData(3601, false)]
    public void Tolerance_is_positive_and_at_most_one_hour(int seconds, bool ok)
    {
        var options = Valid();
        options.WebhookTolerance = TimeSpan.FromSeconds(seconds);

        Assert.Equal(ok, Validate(options) is null);
    }

    [Theory]
    [InlineData("2026-11-18.endive", true)]
    [InlineData("2025-03-31.basil", true)]
    [InlineData("2024-06-20", true)]
    [InlineData("", false)]
    [InlineData("2026-11-18.Endive", false)]
    [InlineData("2026-11-18.", false)]
    [InlineData("latest", false)]
    [InlineData("2026-11-18.endive\n", false)]
    public void Api_version_shape(string version, bool ok)
    {
        var options = Valid();
        options.ApiVersion = version;

        Assert.Equal(ok, Validate(options) is null);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("a", true)]
    [InlineData("account_token", true)]
    public void Account_token_metadata_key_length(string key, bool ok)
    {
        var options = Valid();
        options.AccountTokenMetadataKey = key;

        Assert.Equal(ok, Validate(options) is null);
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public void Account_token_metadata_key_limit(int length, bool ok)
    {
        var options = Valid();
        options.AccountTokenMetadataKey = new string('k', length);

        Assert.Equal(ok, Validate(options) is null);
    }

    [Fact]
    public void Api_base_url_must_be_absolute_https()
    {
        var options = Valid();
        options.ApiBaseUrl = new Uri("http://api.stripe.com/");
        Assert.Contains("ApiBaseUrl", Validate(options), StringComparison.Ordinal);

        options.ApiBaseUrl = new Uri("/v1", UriKind.Relative);
        Assert.Contains("ApiBaseUrl", Validate(options), StringComparison.Ordinal);
    }

    [Fact]
    public void All_failures_are_reported_together()
    {
        var options = new StripeOptions { SecretKey = "", WebhookTolerance = TimeSpan.Zero, ApiVersion = "x" };

        var message = Validate(options);

        Assert.Contains("SecretKey", message, StringComparison.Ordinal);
        Assert.Contains("WebhookSecrets", message, StringComparison.Ordinal);
        Assert.Contains("WebhookTolerance", message, StringComparison.Ordinal);
        Assert.Contains("ApiVersion", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_options_throw()
    {
        Assert.Throws<ArgumentNullException>(() => new StripeOptionsValidator().Validate(null, null!));
    }
}
