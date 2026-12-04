using Microsoft.EntityFrameworkCore;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;

/// <summary>A row of the host's own data, to check that the store does not save it.</summary>
public sealed class Note
{
    public int Id { get; set; }

    public required string Text { get; set; }
}

/// <summary>A host context: its own table plus the entitlements model in schema <c>billing</c> with prefix <c>sb_</c>.</summary>
public sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Note>().ToTable("notes", "app");
        modelBuilder.ApplyStoreBillingEntitlements(schema: "billing", tablePrefix: "sb_");
    }
}

/// <summary>A host context with the default schema and no prefix.</summary>
public sealed class DefaultSchemaDbContext(DbContextOptions<DefaultSchemaDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyStoreBillingEntitlements();
}

/// <summary>A host context that did not apply the entitlements model.</summary>
public sealed class NoModelDbContext(DbContextOptions<NoModelDbContext> options) : DbContext(options)
{
    public DbSet<Note> Notes => Set<Note>();
}
