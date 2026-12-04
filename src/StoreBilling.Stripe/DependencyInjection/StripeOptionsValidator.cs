using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace StoreBilling.Stripe.DependencyInjection;

/// <summary>Validates <see cref="StripeOptions"/> on start. Messages never contain the key or a secret.</summary>
internal sealed partial class StripeOptionsValidator : IValidateOptions<StripeOptions>
{
    private const int MaxMetadataKeyLength = 40;

    public ValidateOptionsResult Validate(string? name, StripeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        var key = options.SecretKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            failures.Add("StripeOptions.SecretKey is required.");
        }
        else if (key.StartsWith("pk_", StringComparison.Ordinal))
        {
            failures.Add("StripeOptions.SecretKey: a publishable key cannot read purchases; use a restricted key (rk_live_ or rk_test_).");
        }
        else if (key.StartsWith("sk_org_", StringComparison.Ordinal))
        {
            failures.Add("StripeOptions.SecretKey: organization keys are not supported; use a restricted key of one account.");
        }
        else if (StripeWebhookVerifier.KeyMode(key) is null)
        {
            failures.Add("StripeOptions.SecretKey must start with sk_live_, sk_test_, rk_live_ or rk_test_.");
        }

        if (options.WebhookSecrets.Count == 0)
        {
            failures.Add("StripeOptions.WebhookSecrets must have at least one webhook signing secret (whsec_).");
        }
        else if (options.WebhookSecrets.Any(s => !StripeWebhookVerifier.IsWebhookSecret(s)))
        {
            failures.Add("StripeOptions.WebhookSecrets: each secret must start with whsec_ and have no blank characters.");
        }

        if (options.WebhookTolerance <= TimeSpan.Zero || options.WebhookTolerance > StripeWebhookVerifier.MaxTolerance)
        {
            failures.Add("StripeOptions.WebhookTolerance must be more than 0 and at most 1 hour.");
        }

        if (options.ApiVersion is null || !ApiVersionPattern().IsMatch(options.ApiVersion))
        {
            failures.Add("StripeOptions.ApiVersion must look like 2026-11-18.endive.");
        }

        if (string.IsNullOrEmpty(options.AccountTokenMetadataKey) || options.AccountTokenMetadataKey.Length > MaxMetadataKeyLength)
        {
            failures.Add("StripeOptions.AccountTokenMetadataKey must have 1 to 40 characters.");
        }

        if (options.ApiBaseUrl is not { IsAbsoluteUri: true } url || url.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("StripeOptions.ApiBaseUrl must be an absolute https URL.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    [GeneratedRegex(@"\A\d{4}-\d{2}-\d{2}(\.[a-z]+)?\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ApiVersionPattern();
}
