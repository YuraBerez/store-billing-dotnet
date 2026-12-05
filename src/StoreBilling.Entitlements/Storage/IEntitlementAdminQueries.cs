namespace StoreBilling.Entitlements;

/// <summary>
/// Queries over all subjects, for an admin tool: the products that the store grants show, and how
/// many subjects a catalog change touches. Optional: <see cref="InMemoryEntitlementStore"/> and the
/// EF Core store implement it; a host store can implement it too. The store selection methods
/// register it (scoped) over the registered <see cref="IEntitlementStore"/>; when that store does not
/// implement it, <c>GetService&lt;IEntitlementAdminQueries&gt;()</c> returns <see langword="null"/>.
/// The queries can read the whole store grant table; do not call them on a request path.
/// </summary>
public interface IEntitlementAdminQueries
{
    /// <summary>
    /// The distinct products (store, product, plan, offer) of the line items of all store grants,
    /// superseded and ended grants included. Newest <see cref="ObservedProduct.LastObservedAt"/>
    /// first, then by store name, product, plan and offer (ordinal, no value first).
    /// </summary>
    /// <param name="limit">The most products to return (1 to 1000).</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is not 1 to 1000.</exception>
    Task<IReadOnlyList<ObservedProduct>> ListObservedProductsAsync(int limit, CancellationToken ct = default);

    /// <summary>
    /// The number of distinct subjects with a manual grant of the key that is not revoked and has not
    /// ended at <paramref name="now"/> (<see cref="ManualGrant.EndsAt"/> is <see langword="null"/> or
    /// after now). A grant that starts later counts.
    /// </summary>
    /// <param name="entitlementKey">The entitlement key.</param>
    /// <param name="now">The moment to check.</param>
    /// <param name="ct">Cancels the read.</param>
    Task<int> CountManualGrantSubjectsAsync(string entitlementKey, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// The number of distinct subjects with a store grant that gives access at <paramref name="now"/>
    /// (<see cref="StoreGrant.GrantsAccess"/>) and has a line item that one of the products matches
    /// (the same <see cref="ProductRef.Store"/> and <see cref="ProductRef.Matches"/>). Pass all
    /// products of an entitlement to count each subject once.
    /// </summary>
    /// <param name="products">The products (1 or more).</param>
    /// <param name="now">The moment to check.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="products"/> is empty or contains <see langword="null"/>.</exception>
    Task<int> CountStoreGrantSubjectsAsync(IReadOnlyCollection<ProductRef> products, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>A product as the store grants show it.</summary>
/// <param name="Product">
/// The product. <see cref="ProductRef.PlanId"/> or <see cref="ProductRef.OfferId"/> is
/// <see langword="null"/> when the line item had none.
/// </param>
/// <param name="LastObservedAt">The newest <see cref="StoreGrant.ObservedAt"/> of the grants with the product.</param>
public sealed record ObservedProduct(ProductRef Product, DateTimeOffset LastObservedAt);

/// <summary>The argument checks of <see cref="IEntitlementAdminQueries"/>, shared by the shipped stores.</summary>
internal static class AdminQueryArguments
{
    public const int MaxObservedProducts = 1000;

    public static void CheckLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxObservedProducts);
    }

    public static void CheckProducts(IReadOnlyCollection<ProductRef> products)
    {
        ArgumentNullException.ThrowIfNull(products);
        if (products.Count == 0)
        {
            throw new ArgumentException("Give at least one product.", nameof(products));
        }

        foreach (var product in products)
        {
            ArgumentNullException.ThrowIfNull(product, nameof(products));
        }
    }
}
