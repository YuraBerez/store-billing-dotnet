using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using Testcontainers.MsSql;

namespace StoreBilling.Entitlements.EntityFrameworkCore.SqlServer.Tests;

/// <summary>
/// One SQL Server container for the test run; each test gets its own new database with
/// <c>READ_COMMITTED_SNAPSHOT ON</c>, the default of Azure SQL Database. The image is
/// <c>mcr.microsoft.com/mssql/server:2019-latest</c> (linux/amd64 only); set the environment variable
/// <c>STOREBILLING_TEST_MSSQL_IMAGE</c> to use another image, for example on an arm64 computer.
/// </summary>
public sealed class SqlServerFixture : EntitlementsDatabase, IAsyncLifetime
{
    public const string DefaultImage = "mcr.microsoft.com/mssql/server:2019-latest";

    private readonly MsSqlContainer container = new MsSqlBuilder(Environment.GetEnvironmentVariable("STOREBILLING_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : DefaultImage)
        .Build();

    private int databases;

    public override string DisplayName => "SQL Server";

    public override string ModelMethodName => nameof(SqlServerEntitlementsModelBuilderExtensions.ApplyStoreBillingEntitlementsForSqlServer);

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    public override Task<TestDatabase<TContext>> CreateDatabaseAsync<TContext>(Func<DbContextOptions<TContext>, TContext> create, bool createTables = true) =>
        CreateDatabaseAsync(create, createTables, readCommittedSnapshot: true);

    /// <summary>Creates a new database; <paramref name="configure"/> changes the provider options (for example a retry strategy).</summary>
    public async Task<TestDatabase<TContext>> CreateDatabaseAsync<TContext>(
        Func<DbContextOptions<TContext>, TContext> create,
        bool createTables,
        bool readCommittedSnapshot,
        Action<Microsoft.EntityFrameworkCore.Infrastructure.SqlServerDbContextOptionsBuilder>? configure = null)
        where TContext : DbContext
    {
        var name = $"test_{Interlocked.Increment(ref databases):D4}_{Guid.NewGuid():N}"[..40];
        await using (var admin = new SqlConnection(container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var command = admin.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}]; ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT {(readCommittedSnapshot ? "ON" : "OFF")};";
            await command.ExecuteNonQueryAsync();
        }

        var connectionString = new SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = name, Pooling = false }.ConnectionString;
        var options = new DbContextOptionsBuilder<TContext>().UseSqlServer(connectionString, o => configure?.Invoke(o)).Options;
        var database = new TestDatabase<TContext>(connectionString, options, create);
        if (createTables)
        {
            await using var context = database.CreateContext();
            await context.Database.EnsureCreatedAsync();
        }

        return database;
    }

    public override DbContextOptions<TContext> OptionsWithoutDatabase<TContext>() =>
        new DbContextOptionsBuilder<TContext>().UseSqlServer("Server=localhost;Database=not_opened;TrustServerCertificate=True").Options;

    public override async Task BlockStoreGrantDeletesAsync(DbContext context) =>
        await context.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER billing.block_delete ON billing.sb_store_grants AFTER DELETE AS BEGIN THROW 50000, 'blocked', 1; END");

    public override EntityFrameworkEntitlementStore CreateStore(DbContext context) => new SqlServerEntitlementStore(context);

    public override EntityFrameworkEntitlementCatalogStore CreateCatalogStore(DbContext context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null) =>
        new SqlServerEntitlementCatalogStore(context, seed, cache, logger);

    public override EntitlementsBuilder UseStore<TContext>(EntitlementsBuilder builder, bool seedCatalogIfEmpty = true) =>
        builder.UseSqlServerStore<TContext>(seedCatalogIfEmpty);
}

[CollectionDefinition(Name)]
public sealed class SqlServerTests : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "sqlserver";
}
