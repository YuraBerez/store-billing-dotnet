using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The <see cref="EntityFrameworkEntitlementStore"/> on PostgreSQL (the Npgsql provider). The model must
/// contain the tables of <see cref="PostgreSqlEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForPostgreSql"/>.
/// Each write is one statement (<c>INSERT … ON CONFLICT</c>, a conditional <c>UPDATE</c>, or a
/// <c>DELETE</c> of both tables in one statement).
/// </summary>
public sealed class PostgreSqlEntitlementStore : EntityFrameworkEntitlementStore
{
    /// <summary>Creates the store.</summary>
    /// <param name="context">The host's context with the entitlements model.</param>
    /// <exception cref="StoreConfigurationException">The provider is not PostgreSQL, or the model has no entitlements tables for PostgreSQL.</exception>
    public PostgreSqlEntitlementStore(DbContext context)
        : base(context, PostgreSqlEntitlementsDialect.Instance)
    {
    }
}
