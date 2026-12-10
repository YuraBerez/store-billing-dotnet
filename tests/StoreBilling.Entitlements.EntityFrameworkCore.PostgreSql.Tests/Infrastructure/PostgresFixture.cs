using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using Testcontainers.PostgreSql;

namespace StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql.Tests;

/// <summary>
/// One PostgreSQL container for the test run; each test gets its own new database. Connection
/// pooling is off, so the idle pools of many databases do not use up the server's connections.
/// </summary>
public sealed class PostgresFixture : EntitlementsDatabase, IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=300")
        .Build();

    private int databases;

    public override string DisplayName => "PostgreSQL";

    public override string ModelMethodName => nameof(PostgreSqlEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForPostgreSql);

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    public override async Task<TestDatabase<TContext>> CreateDatabaseAsync<TContext>(Func<DbContextOptions<TContext>, TContext> create, bool createTables = true)
    {
        var name = $"test_{Interlocked.Increment(ref databases):D4}_{Guid.NewGuid():N}"[..40];
        await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var command = admin.CreateCommand();
            command.CommandText = "CREATE DATABASE \"" + name + "\"";
            await command.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name, Pooling = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<TContext>().UseNpgsql(connectionString).Options;
        var database = new TestDatabase<TContext>(connectionString, options, create);
        if (createTables)
        {
            await using var context = database.CreateContext();
            await context.Database.EnsureCreatedAsync();
        }

        return database;
    }

    public override DbContextOptions<TContext> OptionsWithoutDatabase<TContext>() =>
        new DbContextOptionsBuilder<TContext>().UseNpgsql("Host=localhost").Options;

    public override async Task BlockStoreGrantDeletesAsync(DbContext context) =>
        await context.Database.ExecuteSqlRawAsync(
            "CREATE FUNCTION billing.block_delete() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'blocked'; END $$; " +
            "CREATE TRIGGER block_delete BEFORE DELETE ON billing.sb_store_grants FOR EACH ROW EXECUTE FUNCTION billing.block_delete();");

    public override EntityFrameworkEntitlementStore CreateStore(DbContext context) => new PostgreSqlEntitlementStore(context);

    public override EntityFrameworkEntitlementCatalogStore CreateCatalogStore(DbContext context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null) =>
        new PostgreSqlEntitlementCatalogStore(context, seed, cache, logger);

    public override EntitlementsBuilder UseStore<TContext>(EntitlementsBuilder builder, bool seedCatalogIfEmpty = true) =>
        builder.UsePostgreSqlStore<TContext>(seedCatalogIfEmpty);
}

[CollectionDefinition(Name)]
public sealed class PostgresTests : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
