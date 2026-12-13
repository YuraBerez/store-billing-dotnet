using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>The entitlements tables of a model, with the names quoted by the provider.</summary>
internal sealed class EntitlementsTables
{
    public EntitlementsTables(DbContext context)
    {
        Sql = context.GetService<ISqlGenerationHelper>();
        StoreGrants = Table<StoreGrantEntity>(context, Sql);
        ManualGrants = Table<ManualGrantEntity>(context, Sql);
        Catalog = Table<CatalogEntity>(context, Sql);
        Chains = Table<SubscriptionChainEntity>(context, Sql);
        Events = Table<SubscriptionEventEntity>(context, Sql);
    }

    public ISqlGenerationHelper Sql { get; }

    public TableSql StoreGrants { get; }

    public TableSql ManualGrants { get; }

    public TableSql Catalog { get; }

    public TableSql Chains { get; }

    public TableSql Events { get; }

    private static TableSql Table<TEntity>(DbContext context, ISqlGenerationHelper sql)
    {
        var entity = context.Model.FindEntityType(typeof(TEntity))!;
        var table = entity.GetTableMappings().Single().Table;
        var properties = entity.GetProperties().ToArray();
        return new TableSql(sql.DelimitIdentifier(table.Name, table.Schema), properties, sql);
    }
}

/// <summary>A table: its quoted name, its properties in a fixed order and its columns.</summary>
internal sealed class TableSql(string name, IReadOnlyList<IProperty> properties, ISqlGenerationHelper sql)
{
    public string Name { get; } = name;

    public IReadOnlyList<IProperty> Properties { get; } = properties;

    public string ColumnList => string.Join(", ", Properties.Select(p => Column(p).Quoted));

    public (string Name, string Quoted) Column(IProperty property)
    {
        var column = property.GetTableColumnMappings().First().Column.Name;
        return (column, sql.DelimitIdentifier(column));
    }

    public IProperty Property(string column) => Properties.Single(p => Column(p).Name == column);

    public string Quoted(string column) => Column(Property(column)).Quoted;

    /// <summary>The placeholder of the parameter of a column in a statement that has the <see cref="Properties"/> in their order.</summary>
    public string Placeholder(string column)
    {
        var property = Property(column);
        for (var i = 0; i < Properties.Count; i++)
        {
            if (ReferenceEquals(Properties[i], property))
            {
                return EntitlementsSql.Placeholder(i);
            }
        }

        throw new InvalidOperationException($"The column {column} is not in the table {Name}.");
    }
}
