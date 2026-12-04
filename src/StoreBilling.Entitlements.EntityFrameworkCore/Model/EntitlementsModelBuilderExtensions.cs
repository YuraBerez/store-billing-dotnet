using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>Adds the entitlements tables to the model of the host's <see cref="DbContext"/>.</summary>
public static class EntitlementsModelBuilderExtensions
{
    // Npgsql writes only UTC to timestamptz; reads give offset 0.
    private static readonly ValueConverter<DateTimeOffset, DateTimeOffset> Utc = new(v => v.ToUniversalTime(), v => v.ToUniversalTime());

    /// <summary>
    /// Adds the tables <c>store_grants</c>, <c>manual_grants</c> and <c>catalog</c> to the model.
    /// Call it in <see cref="DbContext.OnModelCreating"/>; the host creates the tables with its own
    /// migrations (the package ships none). The entity types are internal: read and write the data
    /// only through <see cref="EntityFrameworkEntitlementStore"/> and
    /// <see cref="EntityFrameworkEntitlementCatalogStore"/>. PostgreSQL only.
    /// </summary>
    /// <param name="modelBuilder">The model builder of the host's context.</param>
    /// <param name="schema">The schema of the tables; <see langword="null"/> is the default schema of the model.</param>
    /// <param name="tablePrefix">A prefix for the table and index names, for example <c>billing_</c>.</param>
    /// <returns>The same model builder.</returns>
    /// <exception cref="ArgumentException"><paramref name="schema"/> is empty or white space.</exception>
    public static ModelBuilder ApplyStoreBillingEntitlements(this ModelBuilder modelBuilder, string? schema = null, string tablePrefix = "")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(tablePrefix);
        if (schema is not null && string.IsNullOrWhiteSpace(schema))
        {
            throw new ArgumentException("The schema must not be empty; use null for the default schema.", nameof(schema));
        }

        modelBuilder.Entity<StoreGrantEntity>(b => ConfigureStoreGrants(b, schema, tablePrefix + "store_grants"));
        modelBuilder.Entity<ManualGrantEntity>(b => ConfigureManualGrants(b, schema, tablePrefix + "manual_grants"));
        modelBuilder.Entity<CatalogEntity>(b =>
        {
            b.ToTable(tablePrefix + "catalog", schema);
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            b.Property(c => c.Version).HasColumnName("version");
            b.Property(c => c.Definition).HasColumnName("definition").HasColumnType("text");
        });
        return modelBuilder;
    }

    private static void ConfigureStoreGrants(EntityTypeBuilder<StoreGrantEntity> b, string? schema, string table)
    {
        b.ToTable(table, schema);
        b.HasKey(g => g.Id);
        b.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(g => g.Store).HasColumnName("store").HasConversion<string>();
        b.Property(g => g.Environment).HasColumnName("environment").HasConversion<string>();
        b.Property(g => g.Kind).HasColumnName("kind").HasConversion<string>();
        b.Property(g => g.StoreKey).HasColumnName("store_key");
        b.Property(g => g.SubjectType).HasColumnName("subject_type");
        b.Property(g => g.SubjectId).HasColumnName("subject_id");
        b.Property(g => g.AccountToken).HasColumnName("account_token");
        b.Property(g => g.Items).HasColumnName("items").HasColumnType("text");
        b.Property(g => g.SubscriptionStatus).HasColumnName("subscription_status").HasConversion<string>();
        b.Property(g => g.PurchaseState).HasColumnName("purchase_state").HasConversion<string>();
        b.Property(g => g.ExpiresAt).HasColumnName("expires_at").HasConversion(Utc);
        b.Property(g => g.GracePeriodEndsAt).HasColumnName("grace_period_ends_at").HasConversion(Utc);
        b.Property(g => g.LinkedStoreKey).HasColumnName("linked_store_key");
        b.Property(g => g.SupersededBy).HasColumnName("superseded_by");
        b.Property(g => g.ObservedAt).HasColumnName("observed_at").HasConversion(Utc);
        b.Property(g => g.UpdatedAt).HasColumnName("updated_at").HasConversion(Utc);

        // The compare-and-set key, the admin history, the read path and the reconciliation job.
        b.HasIndex(g => new { g.Store, g.StoreKey }, "ux_" + table + "_store_key").IsUnique();
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject");
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject_active").HasFilter("\"superseded_by\" IS NULL");
        b.HasIndex(g => new { g.ExpiresAt, g.ObservedAt }, "ix_" + table + "_refresh");
    }

    private static void ConfigureManualGrants(EntityTypeBuilder<ManualGrantEntity> b, string? schema, string table)
    {
        b.ToTable(table, schema);
        b.HasKey(g => g.Id);
        b.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(g => g.SubjectType).HasColumnName("subject_type");
        b.Property(g => g.SubjectId).HasColumnName("subject_id");
        b.Property(g => g.EntitlementKey).HasColumnName("entitlement_key");
        b.Property(g => g.StartsAt).HasColumnName("starts_at").HasConversion(Utc);
        b.Property(g => g.EndsAt).HasColumnName("ends_at").HasConversion(Utc);
        b.Property(g => g.Reason).HasColumnName("reason");
        b.Property(g => g.GrantedBy).HasColumnName("granted_by");
        b.Property(g => g.GrantedAt).HasColumnName("granted_at").HasConversion(Utc);
        b.Property(g => g.RevokedAt).HasColumnName("revoked_at").HasConversion(Utc);
        b.Property(g => g.RevokedBy).HasColumnName("revoked_by");
        b.Property(g => g.RevokeReason).HasColumnName("revoke_reason");
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject");
    }
}
