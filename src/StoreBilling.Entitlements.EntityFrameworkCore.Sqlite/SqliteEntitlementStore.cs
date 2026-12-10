using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The <see cref="EntityFrameworkEntitlementStore"/> on SQLite. The model must contain the tables of
/// <see cref="SqliteEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlite"/>.
/// <para>
/// SQLite has one write lock for each database file. Each write is atomic, but writers do not run in
/// parallel: a second writer waits up to the command timeout of the connection, then fails with
/// <c>SQLITE_BUSY</c>. A host transaction holds the write lock until its end. Use the store for one
/// process or several processes on a local disk (WAL mode is recommended), not for several servers.
/// </para>
/// </summary>
public sealed class SqliteEntitlementStore : EntityFrameworkEntitlementStore
{
    /// <summary>Creates the store.</summary>
    /// <param name="context">The host's context with the entitlements model.</param>
    /// <exception cref="StoreConfigurationException">The provider is not SQLite, or the model has no entitlements tables for SQLite.</exception>
    public SqliteEntitlementStore(DbContext context)
        : base(context, SqliteEntitlementsDialect.Instance)
    {
    }
}
