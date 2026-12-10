using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Selects the SQL Server (and Azure SQL Database) store in <see cref="EntitlementsBuilder"/>.</summary>
public static class SqlServerEntitlementsBuilderExtensions
{
    /// <summary>
    /// Registers <see cref="SqlServerEntitlementStore"/> as <see cref="IEntitlementStore"/> and
    /// <see cref="IEntitlementAdminQueries"/>, and <see cref="SqlServerEntitlementCatalogStore"/> as
    /// <see cref="EntityFrameworkEntitlementCatalogStore"/>, <see cref="IEntitlementCatalogStore"/> and
    /// <see cref="IEntitlementCatalogProvider"/>, all scoped over the registered <typeparamref name="TContext"/>.
    /// Services that are already registered are kept. The model of <typeparamref name="TContext"/> must call
    /// <see cref="SqlServerEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlServer"/>.
    /// </summary>
    /// <typeparam name="TContext">The host's context, registered in the service collection (for example with <c>AddDbContext</c>).</typeparam>
    /// <param name="builder">The entitlements builder.</param>
    /// <param name="seedCatalogIfEmpty">
    /// <see langword="true"/>: the in-code catalog is written when the database has no catalog, and a
    /// stored catalog with other definitions logs a Warning (event 6011, once for each stored version
    /// and seed version in a process). <see langword="false"/>: the in-code catalog is not used.
    /// A host that edits the catalog at run time (for example in an admin tool) and keeps the seed for
    /// an empty database gets this Warning after each edit, because the in-code catalog is then older.
    /// To hide it, filter the log category
    /// <c>StoreBilling.Entitlements.EntityFrameworkCore.EntityFrameworkEntitlementCatalogStore</c>
    /// (6011 is its only event).
    /// </param>
    /// <returns>The same builder.</returns>
    public static EntitlementsBuilder UseSqlServerStore<TContext>(this EntitlementsBuilder builder, bool seedCatalogIfEmpty = true)
        where TContext : DbContext =>
        EntitlementsStoreRegistration.Add<TContext>(
            builder,
            seedCatalogIfEmpty,
            context => new SqlServerEntitlementStore(context),
            (context, seed, cache, logger) => new SqlServerEntitlementCatalogStore(context, seed, cache, logger));
}
