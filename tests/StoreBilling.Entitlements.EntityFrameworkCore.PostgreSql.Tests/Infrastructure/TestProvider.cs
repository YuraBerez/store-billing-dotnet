using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>The model method of the database of this test project, for the shared test contexts.</summary>
internal static class TestProvider
{
    public const bool SupportsSchemas = true;

    public static void ApplyEntitlements(ModelBuilder modelBuilder, string? schema, string tablePrefix) =>
        modelBuilder.ApplyStoreBillingEntitlementsForPostgreSql(schema, tablePrefix);

    public static void ApplyOtherEntitlements(ModelBuilder modelBuilder) => modelBuilder.ApplyStoreBillingEntitlementsForSqlServer();
}
