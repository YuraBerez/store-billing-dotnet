using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Adds the entitlements tables for SQL Server and Azure SQL Database to the model of the host's <see cref="DbContext"/>.</summary>
public static class SqlServerEntitlementsModelBuilderExtensions
{
    /// <summary>
    /// Adds the tables <c>store_grants</c>, <c>manual_grants</c> and <c>catalog</c> for SQL Server 2019 or
    /// later and Azure SQL Database to the model. Call it in <see cref="DbContext.OnModelCreating"/>; the
    /// host creates the tables with its own migrations (the package ships none). The entity types are
    /// internal: read and write the data only through <see cref="SqlServerEntitlementStore"/> and
    /// <see cref="SqlServerEntitlementCatalogStore"/>.
    /// <para>
    /// Every text column has the collation <c>Latin1_General_100_BIN2</c> (ordinal and case-sensitive).
    /// The indexed keys have length limits: store key 800, subject type 64 and subject ID 768 characters.
    /// Times are <c>datetimeoffset(6)</c> in UTC. <c>OPENJSON</c> needs the database compatibility level 130 or higher.
    /// </para>
    /// </summary>
    /// <param name="modelBuilder">The model builder of the host's context.</param>
    /// <param name="schema">The schema of the tables; <see langword="null"/> is the default schema of the model.</param>
    /// <param name="tablePrefix">A prefix for the table and index names, for example <c>billing_</c>.</param>
    /// <returns>The same model builder.</returns>
    /// <exception cref="ArgumentException"><paramref name="schema"/> is empty or white space.</exception>
    public static ModelBuilder ApplyStoreBillingEntitlementsForSqlServer(this ModelBuilder modelBuilder, string? schema = null, string tablePrefix = "") =>
        EntitlementsModel.Apply(modelBuilder, schema, tablePrefix, SqlServerEntitlementsDialect.Instance);
}
