using Microsoft.Extensions.Options;
using StoreBilling.AppStore.Api;

namespace StoreBilling.AppStore.DependencyInjection;

/// <summary>Validates <see cref="AppStoreOptions"/> on start. Messages never contain the key.</summary>
internal sealed class AppStoreOptionsValidator : IValidateOptions<AppStoreOptions>
{
    public ValidateOptionsResult Validate(string? name, AppStoreOptions options)
    {
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.BundleId))
        {
            failures.Add("AppStoreOptions.BundleId is required.");
        }

        if (options.AcceptedEnvironments == StoreEnvironments.None)
        {
            failures.Add("AppStoreOptions.AcceptedEnvironments must contain Production, Sandbox or both.");
        }

        if (options.AcceptedEnvironments.Includes(StoreEnvironment.Production) && options.AppAppleId is not > 0)
        {
            failures.Add("AppStoreOptions.AppAppleId is required when Production is accepted.");
        }

        switch (Credentials.Count(options))
        {
            case 0:
                break;
            case 3:
                try
                {
                    AppStoreTokenGenerator.ImportKey(options.PrivateKeyPem).Dispose();
                }
                catch (StoreConfigurationException e)
                {
                    failures.Add(e.Message);
                }

                break;
            default:
                failures.Add(Credentials.PartialMessage);
                break;
        }

        if (options.OnlineCheckTimeout <= TimeSpan.Zero)
        {
            failures.Add("AppStoreOptions.OnlineCheckTimeout must be greater than zero.");
        }

        if (!IsHttps(options.ProductionBaseUrl) || !IsHttps(options.SandboxBaseUrl))
        {
            failures.Add("AppStoreOptions.ProductionBaseUrl and SandboxBaseUrl must be absolute https URLs.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsHttps(Uri? url) => url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps;
}
