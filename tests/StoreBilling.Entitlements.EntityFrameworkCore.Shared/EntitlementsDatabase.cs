using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>
/// A database for the shared EF Core suites. Each provider test project has one fixture that
/// implements it; the suites run the same tests on each database.
/// </summary>
public abstract class EntitlementsDatabase
{
    /// <summary>The database name in messages (<c>DisplayName</c> of the dialect).</summary>
    public abstract string DisplayName { get; }

    /// <summary>The model method of the provider package.</summary>
    public abstract string ModelMethodName { get; }

    /// <summary>Creates a new database with the model of <typeparamref name="TContext"/>.</summary>
    public abstract Task<TestDatabase<TContext>> CreateDatabaseAsync<TContext>(Func<DbContextOptions<TContext>, TContext> create, bool createTables = true)
        where TContext : DbContext;

    /// <summary>Options of this provider with a connection string that is never opened (model and configuration tests).</summary>
    public abstract DbContextOptions<TContext> OptionsWithoutDatabase<TContext>()
        where TContext : DbContext;

    public abstract EntityFrameworkEntitlementStore CreateStore(DbContext context);

    public abstract EntityFrameworkEntitlementCatalogStore CreateCatalogStore(DbContext context, EntitlementCatalog? seed = null, EntitlementCatalogCache? cache = null, ILogger? logger = null);

    public abstract EntitlementsBuilder UseStore<TContext>(EntitlementsBuilder builder, bool seedCatalogIfEmpty = true)
        where TContext : DbContext;

    /// <summary>Adds a trigger that makes every delete of a store grant fail, so the second step of a subject deletion fails.</summary>
    public abstract Task BlockStoreGrantDeletesAsync(DbContext context);

    /// <summary>Creates a new database with the test model (schema <c>billing</c>, prefix <c>sb_</c>).</summary>
    public Task<TestDatabase<TestDbContext>> CreateDatabaseAsync() => CreateDatabaseAsync<TestDbContext>(o => new TestDbContext(o));

    /// <summary>Counts the rows of a table with raw SQL.</summary>
    public static async Task<int> CountAsync(DbContext context, string table, string? schema = "billing")
    {
        var sql = context.GetService<ISqlGenerationHelper>();
        var query = $"SELECT CAST(COUNT(*) AS INTEGER) AS {sql.DelimitIdentifier("Value")} FROM {sql.DelimitIdentifier(table, schema)}";
        return (await context.Database.SqlQueryRaw<int>(query).ToListAsync())[0];
    }
}

/// <summary>A test database and a factory of contexts on it.</summary>
public class TestDatabase<TContext>(string connectionString, DbContextOptions<TContext> options, Func<DbContextOptions<TContext>, TContext> create)
    where TContext : DbContext
{
    public string ConnectionString { get; } = connectionString;

    public DbContextOptions<TContext> Options { get; } = options;

    public TContext CreateContext() => create(Options);
}
