using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>The model method of the database of this test project, for the shared test contexts. SQLite has no schemas.</summary>
internal static class TestProvider
{
    public const bool SupportsSchemas = false;

    public static void ApplyEntitlements(ModelBuilder modelBuilder, string? schema, string tablePrefix) =>
        modelBuilder.ApplyStoreBillingEntitlementsForSqlite(tablePrefix);

    public static void ApplyOtherEntitlements(ModelBuilder modelBuilder) => modelBuilder.ApplyStoreBillingEntitlementsForPostgreSql();
}
