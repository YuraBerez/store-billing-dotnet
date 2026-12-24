using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace StoreBilling.Paddle.DependencyInjection;

/// <summary>Validates <see cref="PaddleOptions"/> on start. Messages never contain the key or a secret.</summary>
internal sealed partial class PaddleOptionsValidator : IValidateOptions<PaddleOptions>
{
    private const int MaxCustomDataKeyLength = 40;

    public ValidateOptionsResult Validate(string? name, PaddleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        if (options.Environment is not (StoreEnvironment.Production or StoreEnvironment.Sandbox))
        {
            failures.Add("PaddleOptions.Environment is required (Production or Sandbox).");
        }

        var key = options.ApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            failures.Add("PaddleOptions.ApiKey is required.");
        }
        else if (!ApiKeyPattern().IsMatch(key))
        {
            failures.Add("PaddleOptions.ApiKey must start with pdl_live_apikey_ or pdl_sdbx_apikey_; keys without the pdl_ prefix are not supported.");
        }
        else if (options.Environment is { } environment
            && key.StartsWith(environment == StoreEnvironment.Production ? "pdl_live_" : "pdl_sdbx_", StringComparison.Ordinal) is false)
        {
            failures.Add("PaddleOptions.ApiKey does not belong to PaddleOptions.Environment (live keys: Production; sandbox keys: Sandbox).");
        }

        if (options.WebhookSecrets.Count == 0)
        {
            failures.Add("PaddleOptions.WebhookSecrets must have at least one notification destination secret (pdl_ntfset_).");
        }
        else if (options.WebhookSecrets.Any(s => !PaddleWebhookVerifier.IsWebhookSecret(s)))
        {
            failures.Add("PaddleOptions.WebhookSecrets: each secret must start with pdl_ntfset_ and have no blank characters.");
        }

        if (options.WebhookTolerance <= TimeSpan.Zero || options.WebhookTolerance > PaddleWebhookVerifier.MaxTolerance)
        {
            failures.Add("PaddleOptions.WebhookTolerance must be more than 0 and at most 1 hour.");
        }

        if (options.ApiVersion < 1)
        {
            failures.Add("PaddleOptions.ApiVersion must be 1 or more.");
        }

        if (string.IsNullOrEmpty(options.AccountTokenCustomDataKey) || options.AccountTokenCustomDataKey.Length > MaxCustomDataKeyLength)
        {
            failures.Add("PaddleOptions.AccountTokenCustomDataKey must have 1 to 40 characters.");
        }

        if (options.ApiBaseUrl is { } url && (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps))
        {
            failures.Add("PaddleOptions.ApiBaseUrl must be an absolute https URL.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // Prefix and a sane body only (as the Stripe validator checks the prefix only): the body format of a
    // key is Paddle's to change. The prefix gives the environment check and rejects keys without pdl_.
    [GeneratedRegex(@"\Apdl_(live|sdbx)_apikey_[A-Za-z0-9_]{16,128}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ApiKeyPattern();
}
