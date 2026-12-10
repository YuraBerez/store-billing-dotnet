using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Adds the entitlements tables for PostgreSQL to the model of the host's <see cref="DbContext"/>.</summary>
public static class PostgreSqlEntitlementsModelBuilderExtensions
{
    /// <summary>
    /// Adds the tables <c>store_grants</c>, <c>manual_grants</c> and <c>catalog</c> for PostgreSQL (the
    /// Npgsql provider) to the model. Call it in <see cref="DbContext.OnModelCreating"/>; the host creates
    /// the tables with its own migrations (the package ships none). The entity types are internal: read
    /// and write the data only through <see cref="PostgreSqlEntitlementStore"/> and
    /// <see cref="PostgreSqlEntitlementCatalogStore"/>. The tables are the same as the ones of
    /// <c>ApplyStoreBillingEntitlements</c> in version 0.3.
    /// </summary>
    /// <param name="modelBuilder">The model builder of the host's context.</param>
    /// <param name="schema">The schema of the tables; <see langword="null"/> is the default schema of the model.</param>
    /// <param name="tablePrefix">A prefix for the table and index names, for example <c>billing_</c>.</param>
    /// <returns>The same model builder.</returns>
    /// <exception cref="ArgumentException"><paramref name="schema"/> is empty or white space.</exception>
    public static ModelBuilder ApplyStoreBillingEntitlementsForPostgreSql(this ModelBuilder modelBuilder, string? schema = null, string tablePrefix = "") =>
        EntitlementsModel.Apply(modelBuilder, schema, tablePrefix, PostgreSqlEntitlementsDialect.Instance);
}
