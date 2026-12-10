using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Adds the entitlements tables for SQLite to the model of the host's <see cref="DbContext"/>.</summary>
public static class SqliteEntitlementsModelBuilderExtensions
{
    /// <summary>
    /// Adds the tables <c>store_grants</c>, <c>manual_grants</c> and <c>catalog</c> for SQLite to the
    /// model. Call it in <see cref="DbContext.OnModelCreating"/>; the host creates the tables with its own
    /// migrations (the package ships none). The entity types are internal: read and write the data only
    /// through <see cref="SqliteEntitlementStore"/> and <see cref="SqliteEntitlementCatalogStore"/>.
    /// <para>
    /// SQLite has no schemas. Times are <c>INTEGER</c> columns with the UTC microseconds since
    /// 1970-01-01, so SQLite can compare and order them; your own SQL must convert them.
    /// </para>
    /// </summary>
    /// <param name="modelBuilder">The model builder of the host's context.</param>
    /// <param name="tablePrefix">A prefix for the table and index names, for example <c>billing_</c>.</param>
    /// <returns>The same model builder.</returns>
    public static ModelBuilder ApplyStoreBillingEntitlementsForSqlite(this ModelBuilder modelBuilder, string tablePrefix = "") =>
        EntitlementsModel.Apply(modelBuilder, null, tablePrefix, SqliteEntitlementsDialect.Instance);
}
