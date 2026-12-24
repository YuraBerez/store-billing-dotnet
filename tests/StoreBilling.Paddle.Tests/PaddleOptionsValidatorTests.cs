using StoreBilling.Paddle.DependencyInjection;

namespace StoreBilling.Paddle.Tests;

public sealed class PaddleOptionsValidatorTests
{
    // Synthetic keys with the documented shape; never real.
    private static readonly string LiveKey = "pdl_live_apikey_" + new string('a', 26) + "_" + new string('B', 22) + "_" + "c1d";
    private static readonly string SandboxKey = "pdl_sdbx_apikey_" + new string('a', 26) + "_" + new string('B', 22) + "_" + "c1d";

    private static PaddleOptions Valid(StoreEnvironment environment = StoreEnvironment.Sandbox)
    {
        var options = new PaddleOptions
        {
            Environment = environment,
            ApiKey = environment == StoreEnvironment.Sandbox ? SandboxKey : LiveKey,
        };
        options.WebhookSecrets.Add("pdl_ntfset_" + new string('0', 32));
        return options;
    }

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(PaddleOptions options) =>
        new PaddleOptionsValidator().Validate(null, options);

    [Theory]
    [InlineData(StoreEnvironment.Sandbox)]
    [InlineData(StoreEnvironment.Production)]
    public void Valid_options_pass(StoreEnvironment environment)
    {
        Assert.True(Validate(Valid(environment)).Succeeded);
    }

    [Fact]
    public void Environment_is_required()
    {
        var options = Valid();
        options.Environment = null;

        Assert.Contains("Environment", Assert.Single(Validate(options).Failures!), StringComparison.Ordinal);
    }

    [Fact]
    public void Live_key_with_sandbox_environment_fails()
    {
        var options = Valid();
        options.ApiKey = LiveKey;

        Assert.False(Validate(options).Succeeded);
    }

    [Fact]
    public void Sandbox_key_with_production_environment_fails()
    {
        var options = Valid(StoreEnvironment.Production);
        options.ApiKey = SandboxKey;

        Assert.False(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0123456789abcdefghij0123456789abcdefghij0123456789")] // legacy key: no pdl_ prefix
    [InlineData("pdl_sdbx_apikey_short")]
    [InlineData("pdl_sdbx_client_aaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("pdl_sdbx_apikey_has space0123456789")]
    public void Bad_or_legacy_api_key_fails_without_echoing_it(string key)
    {
        var options = Valid();
        options.ApiKey = key;

        var result = Validate(options);

        Assert.False(result.Succeeded);
        if (!string.IsNullOrWhiteSpace(key))
        {
            Assert.All(result.Failures!, f => Assert.DoesNotContain(key, f, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Key_body_format_is_not_pinned()
    {
        var options = Valid();
        options.ApiKey = "pdl_sdbx_apikey_" + new string('Z', 40);

        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(-1)]
    public void Undefined_environment_value_fails(int value)
    {
        var options = Valid();
        options.Environment = (StoreEnvironment)value;

        Assert.Contains("Environment", Assert.Single(Validate(options).Failures!), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pdl_ntfset_ab cd")]
    [InlineData("pdl_ntfset_\tabcd")]
    [InlineData("pdl_ntfset_abcd\n")]
    public void Whitespace_in_a_webhook_secret_fails_without_echoing_it(string secret)
    {
        var options = Valid();
        options.WebhookSecrets.Add(secret);

        var result = Validate(options);

        Assert.False(result.Succeeded);
        Assert.All(result.Failures!, f => Assert.DoesNotContain("abcd", f, StringComparison.Ordinal));
    }

    [Fact]
    public void Webhook_secret_rules_fail()
    {
        var options = Valid();
        options.WebhookSecrets.Clear();
        Assert.False(Validate(options).Succeeded);

        options.WebhookSecrets.Add("whsec_wrong");
        Assert.False(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(3601)]
    public void Tolerance_out_of_range_fails(int seconds)
    {
        var options = Valid();
        options.WebhookTolerance = TimeSpan.FromSeconds(seconds);

        Assert.False(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Api_version_must_be_positive(int version)
    {
        var options = Valid();
        options.ApiVersion = version;

        Assert.False(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    public void Custom_data_key_length_is_checked(string key)
    {
        var options = Valid();
        options.AccountTokenCustomDataKey = key;
        Assert.Equal(key.Length == 1, Validate(options).Succeeded);

        options.AccountTokenCustomDataKey = new string('k', 41);
        Assert.False(Validate(options).Succeeded);
    }

    [Fact]
    public void Base_url_must_be_absolute_https_when_set()
    {
        var options = Valid();
        options.ApiBaseUrl = new Uri("http://localhost/");
        Assert.False(Validate(options).Succeeded);

        options.ApiBaseUrl = new Uri("https://proxy.example.com/");
        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData(StoreEnvironment.Production, "https://api.paddle.com/")]
    [InlineData(StoreEnvironment.Sandbox, "https://sandbox-api.paddle.com/")]
    public void Base_url_follows_the_environment(StoreEnvironment environment, string expected)
    {
        var options = Valid(environment);

        Assert.Equal(new Uri(expected), options.EffectiveApiBaseUrl);
        options.ApiBaseUrl = new Uri("https://proxy.example.com/");
        Assert.Equal(new Uri("https://proxy.example.com/"), options.EffectiveApiBaseUrl);
    }
}
