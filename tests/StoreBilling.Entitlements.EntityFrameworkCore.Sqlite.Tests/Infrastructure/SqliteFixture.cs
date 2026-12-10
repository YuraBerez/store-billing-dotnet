using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Sqlite.Tests;

/// <summary>
/// In-process SQLite: each test gets a new database file in a temporary folder, in WAL mode. Not a
/// <c>:memory:</c> database: the per-call stores and the parallel tests use many connections, and a
/// shared-cache memory database has table locks, which a host on a file does not get. Pooling is off,
/// so the files can be deleted at the end.
/// </summary>
public sealed class SqliteFixture : EntitlementsDatabase, IAsyncLifetime
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "storebilling-sqlite-" + Guid.NewGuid().ToString("N"));

    public override string DisplayName => "SQLite";

    public override string ModelMethodName => nameof(SqliteEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlite);

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(folder);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(folder, recursive: true);
        return Task.CompletedTask;
    }

    /// <summary>The connection string of a new database file.</summary>
    public string NewConnectionString(int timeoutSeconds = 30) =>
        new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".db"), Pooling = false, DefaultTimeout = timeoutSeconds }.ConnectionString;

    public override async Task<TestDatabase<TContext>> CreateDatabaseAsync<TContext>(Func<DbContextOptions<TContext>, TContext> create, bool createTables = true)
    {
        var connectionString = NewConnectionString();
        await using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL";
            await command.ExecuteNonQueryAsync();
        }

        var options = new DbContextOptionsBuilder<TContext>().UseSqlite(connectionString).Options;
        var database = new TestDatabase<TContext>(connectionString, options, create);
        if (createTables)
        {
            await using var context = database.CreateContext();
            await context.Database.EnsureCreatedAsync();
        }

        return database;
    }

    public override DbContextOptions<TContext> OptionsWithoutDatabase<TContext>() =>
        new DbContextOptionsBuilder<TContext>().UseSqlite("Data Source=not-opened.db").Options;

    public override async Task BlockStoreGrantDeletesAsync(DbContext context) =>
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER block_delete BEFORE DELETE ON sb_store_grants BEGIN SELECT RAISE(ABORT, 'blocked'); END");

    public override EntityFrameworkEntitlementStore CreateStore(DbContext context) => new SqliteEntitlementStore(context);

    public override EntityFrameworkEntitlementCatalogStore CreateCatalogStore(DbContext context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null) =>
        new SqliteEntitlementCatalogStore(context, seed, cache, logger);

    public override EntitlementsBuilder UseStore<TContext>(EntitlementsBuilder builder, bool seedCatalogIfEmpty = true) =>
        builder.UseSqliteStore<TContext>(seedCatalogIfEmpty);
}

[CollectionDefinition(Name)]
public sealed class SqliteTests : ICollectionFixture<SqliteFixture>
{
    public const string Name = "sqlite";
}
