using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The <see cref="EntityFrameworkEntitlementStore"/> on SQL Server 2019 or later and Azure SQL Database.
/// The model must contain the tables of
/// <see cref="SqlServerEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlServer"/>.
/// <para>
/// A store grant write is one batch: an insert, and on a duplicate key a conditional update. It locks
/// only the rows that it writes, as on PostgreSQL. A subject deletion is one batch with its own
/// transaction when the host has none. Outside a host transaction, a batch that SQL Server ends as a
/// deadlock victim runs again (at most 5 times); inside one, the error goes to the host, because SQL
/// Server has rolled back the host's transaction.
/// </para>
/// <para>
/// A store key longer than 800 characters, a subject type longer than 64 or a subject ID longer than 768
/// characters is rejected with an <see cref="ArgumentException"/> before a write.
/// </para>
/// </summary>
public sealed class SqlServerEntitlementStore : EntityFrameworkEntitlementStore
{
    /// <summary>Creates the store.</summary>
    /// <param name="context">The host's context with the entitlements model.</param>
    /// <exception cref="StoreConfigurationException">The provider is not SQL Server, or the model has no entitlements tables for SQL Server.</exception>
    public SqlServerEntitlementStore(DbContext context)
        : base(context, SqlServerEntitlementsDialect.Instance)
    {
    }
}
