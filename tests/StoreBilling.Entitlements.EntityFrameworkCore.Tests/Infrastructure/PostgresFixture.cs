using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>
/// One PostgreSQL container for the test run; each test gets its own new database. Connection
/// pooling is off, so the idle pools of many databases do not use up the server's connections.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=300")
        .Build();

    private int databases;

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    /// <summary>Creates a new database with the test model (schema <c>billing</c>, prefix <c>sb_</c>).</summary>
    public Task<TestDatabase<TestDbContext>> CreateDatabaseAsync() => CreateDatabaseAsync<TestDbContext>(o => new TestDbContext(o));

    /// <summary>Creates a new database with the model of <typeparamref name="TContext"/>.</summary>
    public async Task<TestDatabase<TContext>> CreateDatabaseAsync<TContext>(Func<DbContextOptions<TContext>, TContext> create, bool createTables = true)
        where TContext : DbContext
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
}

[CollectionDefinition(Name)]
public sealed class PostgresTests : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}

/// <summary>A test database and a factory of contexts on it.</summary>
public class TestDatabase<TContext>(string connectionString, DbContextOptions<TContext> options, Func<DbContextOptions<TContext>, TContext> create)
    where TContext : DbContext
{
    public string ConnectionString { get; } = connectionString;

    public DbContextOptions<TContext> Options { get; } = options;

    public TContext CreateContext() => create(Options);
}
