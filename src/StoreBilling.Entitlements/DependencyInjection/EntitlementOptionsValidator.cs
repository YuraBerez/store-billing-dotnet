using Microsoft.Extensions.Options;

namespace StoreBilling.Entitlements;

/// <summary>Validates <see cref="EntitlementOptions"/> on start.</summary>
internal sealed class EntitlementOptionsValidator : IValidateOptions<EntitlementOptions>
{
    public ValidateOptionsResult Validate(string? name, EntitlementOptions options)
    {
        var failures = new List<string>();
        if (options.CatalogCacheDuration < TimeSpan.Zero)
        {
            failures.Add("EntitlementOptions.CatalogCacheDuration must not be negative.");
        }

        if ((options.AcceptedEnvironments & (StoreEnvironments.Production | StoreEnvironments.Sandbox)) == StoreEnvironments.None)
        {
            failures.Add("EntitlementOptions.AcceptedEnvironments must contain Production or Sandbox.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
