using Microsoft.Extensions.Options;

namespace StoreBilling.Entitlements;

/// <summary>Validates <see cref="EntitlementOptions"/> on start.</summary>
internal sealed class EntitlementOptionsValidator : IValidateOptions<EntitlementOptions>
{
    public ValidateOptionsResult Validate(string? name, EntitlementOptions options) =>
        options.CatalogCacheDuration < TimeSpan.Zero
            ? ValidateOptionsResult.Fail("EntitlementOptions.CatalogCacheDuration must not be negative.")
            : ValidateOptionsResult.Success;
}
