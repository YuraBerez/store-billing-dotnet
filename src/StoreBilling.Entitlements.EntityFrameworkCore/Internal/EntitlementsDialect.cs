using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// The parts of the EF Core store that differ for each database: the model settings, the SQL that
/// LINQ cannot express, and how that SQL runs. The provider packages (friend assemblies) each have
/// one subclass. The core never references a database provider.
/// </summary>
internal abstract class EntitlementsDialect
{
    private readonly ConditionalWeakTable<IModel, EntitlementsSql> cache = new();

    /// <summary>The EF Core provider name that this dialect accepts (<c>Database.ProviderName</c>).</summary>
    public abstract string ProviderName { get; }

    /// <summary>The name of the database in messages, for example <c>PostgreSQL</c>.</summary>
    public abstract string DisplayName { get; }

    /// <summary>The model builder method of the provider package, for the error messages.</summary>
    public abstract string ModelMethodName { get; }

    /// <summary>A collation that compares and orders text ordinal (byte or code point order).</summary>
    public abstract string OrdinalCollation { get; }

    /// <summary>Configures a time column (UTC, the precision and the storage type).</summary>
    public abstract void ConfigureTime(PropertyBuilder property);

    /// <summary>Configures a text column. <paramref name="keyLength"/> is the length limit of an indexed key column, or <see langword="null"/>.</summary>
    public abstract void ConfigureText(PropertyBuilder property, int? keyLength);

    /// <summary>Configures a text column that holds a JSON document.</summary>
    public abstract void ConfigureJson(PropertyBuilder property);

    /// <summary>
    /// Tells if the store grants entity was configured by this dialect. The read-optimized model has no
    /// collations and annotations, so the check reads the type mappings (size and provider type).
    /// </summary>
    public abstract bool IsModelFor(IEntityType storeGrants);

    /// <summary>The size of the type mapping of a store grants property (<see langword="null"/>: no limit).</summary>
    protected static int? Size(IEntityType storeGrants, string propertyName) => ((RelationalTypeMapping)storeGrants.FindProperty(propertyName)!.GetTypeMapping()).Size;

    /// <summary>The type that the provider writes for a store grants property.</summary>
    protected static Type ProviderType(IEntityType storeGrants, string propertyName)
    {
        var mapping = storeGrants.FindProperty(propertyName)!.GetTypeMapping();
        return mapping.Converter?.ProviderClrType ?? mapping.ClrType;
    }

    /// <summary>Checks the length of the key values before a write; the default accepts any length.</summary>
    /// <exception cref="ArgumentException">A value is longer than its column.</exception>
    public virtual void CheckKeyLengths(string? storeKey, EntitlementSubject subject, string paramName)
    {
    }

    /// <summary>
    /// Runs <see cref="EntitlementsSql.UpsertStoreGrant"/>: <see langword="true"/> = inserted,
    /// <see langword="false"/> = updated, <see langword="null"/> = nothing written. The default reads
    /// one optional row with the column <c>Value</c>.
    /// </summary>
    public virtual async Task<bool?> UpsertStoreGrantAsync(DbContext context, EntitlementsSql sql, StoreGrantEntity row, CancellationToken ct)
    {
        var written = await context.Database
            .SqlQueryRaw<bool>(sql.UpsertStoreGrant, EntitlementsSql.Parameters(context, sql.UpsertColumns, row))
            .ToListAsync(ct).ConfigureAwait(false);
        return written.Count > 0 ? written[0] : null;
    }

    /// <summary>Runs <see cref="EntitlementsSql.DeleteSubject"/>; the default runs it as one command.</summary>
    public virtual async Task DeleteSubjectAsync(DbContext context, EntitlementsSql sql, EntitlementSubject subject, CancellationToken ct) =>
        await context.Database
            .ExecuteSqlRawAsync(sql.DeleteSubject, EntitlementsSql.Parameters(context, sql.DeleteSubjectProperties, subject.Type, subject.Id), ct)
            .ConfigureAwait(false);

    /// <summary>Runs <see cref="EntitlementsSql.ObservedProducts"/>; the default reads <see cref="ObservedProductRow"/> rows.</summary>
    public virtual async Task<IReadOnlyList<ObservedProductRow>> ReadObservedProductsAsync(DbContext context, EntitlementsSql sql, int limit, CancellationToken ct) =>
        await context.Database.SqlQueryRaw<ObservedProductRow>(sql.ObservedProducts, limit).ToListAsync(ct).ConfigureAwait(false);

    /// <summary>Checks the provider and the model, then returns the SQL of the model.</summary>
    /// <exception cref="StoreConfigurationException">
    /// The provider is not the one of this dialect, the model has no entitlements tables, or the
    /// model was built for another database.
    /// </exception>
    public EntitlementsSql For(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var provider = context.Database.ProviderName;
        if (!string.Equals(provider, ProviderName, StringComparison.Ordinal))
        {
            throw new StoreConfigurationException(
                $"This entitlements store is for {DisplayName} ({ProviderName}); the context uses '{provider}'. Use the StoreBilling.Entitlements.EntityFrameworkCore package of your database, or write an own IEntitlementStore.");
        }

        var model = context.Model;
        var grants = model.FindEntityType(typeof(StoreGrantEntity));
        if (grants is null
            || model.FindEntityType(typeof(ManualGrantEntity)) is null
            || model.FindEntityType(typeof(CatalogEntity)) is null
            || model.FindEntityType(typeof(SubscriptionChainEntity)) is null
            || model.FindEntityType(typeof(SubscriptionEventEntity)) is null)
        {
            throw new StoreConfigurationException(
                $"The model of {context.GetType().Name} has no entitlements tables. Call modelBuilder.{ModelMethodName}() in OnModelCreating.");
        }

        if (!IsModelFor(grants))
        {
            throw new StoreConfigurationException(
                $"The entitlements model of {context.GetType().Name} is not for {DisplayName}. Call modelBuilder.{ModelMethodName}() in OnModelCreating.");
        }

        return cache.GetValue(model, _ => BuildSql(new EntitlementsTables(context)));
    }

    /// <summary>Builds the SQL of a model, once for each model.</summary>
    protected abstract EntitlementsSql BuildSql(EntitlementsTables tables);
}
