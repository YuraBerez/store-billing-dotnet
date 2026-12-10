using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace StoreBilling.Entitlements.EntityFrameworkCore;

/// <summary>
/// Adds the entitlements tables to the model of the host's context. The provider packages call it
/// from their public model method with their dialect, which sets the database-specific parts.
/// </summary>
internal static class EntitlementsModel
{
    /// <summary>The length limits of the indexed key columns, for a database that needs them (see <see cref="EntitlementsDialect.ConfigureText"/>).</summary>
    public const int StoreLength = 32;

    public const int StoreKeyLength = 800;

    public const int SubjectTypeLength = 64;

    public const int SubjectIdLength = 768;

    /// <exception cref="ArgumentException"><paramref name="schema"/> is empty or white space.</exception>
    public static ModelBuilder Apply(ModelBuilder modelBuilder, string? schema, string tablePrefix, EntitlementsDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(tablePrefix);
        if (schema is not null && string.IsNullOrWhiteSpace(schema))
        {
            throw new ArgumentException("The schema must not be empty; use null for the default schema.", nameof(schema));
        }

        modelBuilder.Entity<StoreGrantEntity>(b => ConfigureStoreGrants(b, schema, tablePrefix + "store_grants", dialect));
        modelBuilder.Entity<ManualGrantEntity>(b => ConfigureManualGrants(b, schema, tablePrefix + "manual_grants", dialect));
        modelBuilder.Entity<CatalogEntity>(b =>
        {
            b.ToTable(tablePrefix + "catalog", schema);
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            dialect.ConfigureText(b.Property(c => c.Version).HasColumnName("version"), null);
            dialect.ConfigureJson(b.Property(c => c.Definition).HasColumnName("definition"));
        });
        return modelBuilder;
    }

    private static void ConfigureStoreGrants(EntityTypeBuilder<StoreGrantEntity> b, string? schema, string table, EntitlementsDialect dialect)
    {
        b.ToTable(table, schema);
        b.HasKey(g => g.Id);
        b.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
        dialect.ConfigureText(b.Property(g => g.Store).HasColumnName("store").HasConversion<string>(), StoreLength);
        dialect.ConfigureText(b.Property(g => g.Environment).HasColumnName("environment").HasConversion<string>(), null);
        dialect.ConfigureText(b.Property(g => g.Kind).HasColumnName("kind").HasConversion<string>(), null);
        dialect.ConfigureText(b.Property(g => g.StoreKey).HasColumnName("store_key"), StoreKeyLength);
        dialect.ConfigureText(b.Property(g => g.SubjectType).HasColumnName("subject_type"), SubjectTypeLength);
        dialect.ConfigureText(b.Property(g => g.SubjectId).HasColumnName("subject_id"), SubjectIdLength);
        dialect.ConfigureText(b.Property(g => g.AccountToken).HasColumnName("account_token"), null);
        dialect.ConfigureJson(b.Property(g => g.Items).HasColumnName("items"));
        dialect.ConfigureText(b.Property(g => g.SubscriptionStatus).HasColumnName("subscription_status").HasConversion<string>(), null);
        dialect.ConfigureText(b.Property(g => g.PurchaseState).HasColumnName("purchase_state").HasConversion<string>(), null);
        dialect.ConfigureTime(b.Property(g => g.ExpiresAt).HasColumnName("expires_at"));
        dialect.ConfigureTime(b.Property(g => g.GracePeriodEndsAt).HasColumnName("grace_period_ends_at"));
        dialect.ConfigureText(b.Property(g => g.LinkedStoreKey).HasColumnName("linked_store_key"), null);
        dialect.ConfigureText(b.Property(g => g.SupersededBy).HasColumnName("superseded_by"), null);
        dialect.ConfigureTime(b.Property(g => g.ObservedAt).HasColumnName("observed_at"));
        dialect.ConfigureTime(b.Property(g => g.UpdatedAt).HasColumnName("updated_at"));

        // The compare-and-set key, the admin history, the read path and the reconciliation job.
        b.HasIndex(g => new { g.Store, g.StoreKey }, "ux_" + table + "_store_key").IsUnique();
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject");
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject_active").HasFilter("\"superseded_by\" IS NULL");
        b.HasIndex(g => new { g.ExpiresAt, g.ObservedAt }, "ix_" + table + "_refresh");
    }

    private static void ConfigureManualGrants(EntityTypeBuilder<ManualGrantEntity> b, string? schema, string table, EntitlementsDialect dialect)
    {
        b.ToTable(table, schema);
        b.HasKey(g => g.Id);
        b.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
        dialect.ConfigureText(b.Property(g => g.SubjectType).HasColumnName("subject_type"), SubjectTypeLength);
        dialect.ConfigureText(b.Property(g => g.SubjectId).HasColumnName("subject_id"), SubjectIdLength);
        dialect.ConfigureText(b.Property(g => g.EntitlementKey).HasColumnName("entitlement_key"), null);
        dialect.ConfigureTime(b.Property(g => g.StartsAt).HasColumnName("starts_at"));
        dialect.ConfigureTime(b.Property(g => g.EndsAt).HasColumnName("ends_at"));
        dialect.ConfigureText(b.Property(g => g.Reason).HasColumnName("reason"), null);
        dialect.ConfigureText(b.Property(g => g.GrantedBy).HasColumnName("granted_by"), null);
        dialect.ConfigureTime(b.Property(g => g.GrantedAt).HasColumnName("granted_at"));
        dialect.ConfigureTime(b.Property(g => g.RevokedAt).HasColumnName("revoked_at"));
        dialect.ConfigureText(b.Property(g => g.RevokedBy).HasColumnName("revoked_by"), null);
        dialect.ConfigureText(b.Property(g => g.RevokeReason).HasColumnName("revoke_reason"), null);
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject");
    }
}
