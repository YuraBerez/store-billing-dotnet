using Microsoft.Extensions.Options;
using StoreBilling.GooglePlay.Api;

namespace StoreBilling.GooglePlay.DependencyInjection;

/// <summary>Validates <see cref="GooglePlayOptions"/> on start. Messages never contain the key.</summary>
internal sealed class GooglePlayOptionsValidator : IValidateOptions<GooglePlayOptions>
{
    public ValidateOptionsResult Validate(string? name, GooglePlayOptions options)
    {
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.PackageName))
        {
            failures.Add("GooglePlayOptions.PackageName is required.");
        }

        if (options.AcceptedEnvironments == StoreEnvironments.None)
        {
            failures.Add("GooglePlayOptions.AcceptedEnvironments must contain Production, Sandbox or both.");
        }

        if (!string.IsNullOrWhiteSpace(options.ServiceAccountJson))
        {
            try
            {
                _ = GoogleAccessTokenProvider.ReadServiceAccount(options.ServiceAccountJson);
            }
            catch (StoreConfigurationException e)
            {
                failures.Add(e.Message);
            }
        }
        else if (options.ResolveState)
        {
            failures.Add("GooglePlayOptions.ServiceAccountJson is required when ResolveState is true.");
        }

        var hasAudience = !string.IsNullOrWhiteSpace(options.PushAudience);
        var hasEmail = !string.IsNullOrWhiteSpace(options.PushServiceAccountEmail);
        if (hasAudience != hasEmail)
        {
            failures.Add("GooglePlayOptions.PushAudience and PushServiceAccountEmail must be set together, or neither.");
        }
        else if (hasEmail && !options.PushServiceAccountEmail.Contains('@', StringComparison.Ordinal))
        {
            failures.Add("GooglePlayOptions.PushServiceAccountEmail must be an email address.");
        }

        if (!IsHttps(options.ApiBaseUrl))
        {
            failures.Add("GooglePlayOptions.ApiBaseUrl must be an absolute https URL.");
        }

        if (options.PushCertificatesUrl is not null && !IsHttps(options.PushCertificatesUrl))
        {
            failures.Add("GooglePlayOptions.PushCertificatesUrl must be an absolute https URL.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsHttps(Uri? url) => url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps;
}
