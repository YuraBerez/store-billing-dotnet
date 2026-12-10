using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

namespace StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql.Tests;

public class ModelTests
{
    [Fact]
    public void The_model_has_three_tables_in_the_schema_with_the_prefix()
    {
        using var context = Context();
        var tables = context.Model.GetRelationalModel().Tables.Where(t => t.Schema == "billing").ToDictionary(t => t.Name);

        Assert.Equal(["sb_catalog", "sb_manual_grants", "sb_store_grants"], tables.Keys.Order(StringComparer.Ordinal));
        var grants = tables["sb_store_grants"];
        Assert.Equal(
            ["account_token", "environment", "expires_at", "grace_period_ends_at", "id", "items", "kind", "linked_store_key", "observed_at", "purchase_state", "store", "store_key", "subject_id", "subject_type", "subscription_status", "superseded_by", "updated_at"],
            grants.Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal("text", grants.FindColumn("items")!.StoreType);
        Assert.Equal("timestamp with time zone", grants.FindColumn("observed_at")!.StoreType);
        Assert.Equal("text", grants.FindColumn("store")!.StoreType);
        Assert.Equal(["definition", "id", "version"], tables["sb_catalog"].Columns.Select(c => c.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_store_grant_indexes_serve_the_writes_and_the_queries()
    {
        using var context = Context();
        var table = context.Model.GetRelationalModel().Tables.Single(t => t.Name == "sb_store_grants");
        var indexes = table.Indexes.ToDictionary(i => string.Join(",", i.Columns.Select(c => c.Name)) + (i.Filter is null ? "" : " WHERE " + i.Filter));

        Assert.True(indexes["store,store_key"].IsUnique);
        Assert.False(indexes["subject_type,subject_id"].IsUnique);
        Assert.Contains("subject_type,subject_id WHERE \"superseded_by\" IS NULL", indexes.Keys);
        Assert.Contains("expires_at,observed_at", indexes.Keys);
        Assert.Equal(4, indexes.Count);
        Assert.Contains("subject_type,subject_id", context.Model.GetRelationalModel().Tables.Single(t => t.Name == "sb_manual_grants").Indexes.Select(i => string.Join(",", i.Columns.Select(c => c.Name))));
    }

    [Fact]
    public void The_entities_are_not_public()
    {
        using var context = Context();

        Assert.All(
            context.Model.GetEntityTypes().Where(t => t.ClrType.Assembly == typeof(EntityFrameworkEntitlementStore).Assembly),
            t => Assert.False(t.ClrType.IsPublic));
        Assert.Equal(3, context.Model.GetEntityTypes().Count(t => t.ClrType.Assembly == typeof(EntityFrameworkEntitlementStore).Assembly));
    }

    [Fact]
    public void The_create_script_is_the_one_of_version_0_3_0()
    {
        // A host that updates from 0.3 gets an empty migration: the tables, columns, types and indexes do not change.
        using var context = Context();
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "create-script-0.3.0.sql"));

        Assert.Equal(expected.ReplaceLineEndings(), context.Database.GenerateCreateScript().ReplaceLineEndings());
    }

    [Fact]
    public void Bad_arguments_are_rejected()
    {
        var builder = new ModelBuilder();

        Assert.Throws<ArgumentNullException>(() => PostgreSqlEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForPostgreSql(null!));
        Assert.Throws<ArgumentNullException>(() => builder.ApplyStoreBillingEntitlementsForPostgreSql(tablePrefix: null!));
        Assert.Throws<ArgumentException>(() => builder.ApplyStoreBillingEntitlementsForPostgreSql(schema: " "));
    }

    private static TestDbContext Context() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseNpgsql("Host=localhost").Options);
}
