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

    /// <summary>The length limit of an indexed enum name column (the event type).</summary>
    public const int EnumLength = 32;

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
        modelBuilder.Entity<SubscriptionChainEntity>(b => ConfigureChains(b, schema, tablePrefix + "subscription_chains", dialect));
        modelBuilder.Entity<SubscriptionEventEntity>(b => ConfigureEvents(b, schema, tablePrefix + "subscription_events", dialect));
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
        dialect.ConfigureText(b.Property(g => g.ChainId).HasColumnName("chain_id"), null);
        b.Property(g => g.AutoRenews).HasColumnName("auto_renews");
        dialect.ConfigureText(b.Property(g => g.OfferType).HasColumnName("offer_type").HasConversion<string>(), null);
        b.Property(g => g.IsFreeTrial).HasColumnName("is_free_trial");
        dialect.ConfigureTime(b.Property(g => g.StartedAt).HasColumnName("started_at"));
        dialect.ConfigureTime(b.Property(g => g.ObservedAt).HasColumnName("observed_at"));
        dialect.ConfigureTime(b.Property(g => g.UpdatedAt).HasColumnName("updated_at"));

        // The compare-and-set key, the admin history, the read path and the reconciliation job.
        b.HasIndex(g => new { g.Store, g.StoreKey }, "ux_" + table + "_store_key").IsUnique();
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject");
        b.HasIndex(g => new { g.SubjectType, g.SubjectId }, "ix_" + table + "_subject_active").HasFilter("\"superseded_by\" IS NULL");
        b.HasIndex(g => new { g.ExpiresAt, g.ObservedAt }, "ix_" + table + "_refresh");
    }

    private static void ConfigureChains(EntityTypeBuilder<SubscriptionChainEntity> b, string? schema, string table, EntitlementsDialect dialect)
    {
        b.ToTable(table, schema);
        b.HasKey(c => c.Id);
        b.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        dialect.ConfigureText(b.Property(c => c.Store).HasColumnName("store").HasConversion<string>(), StoreLength);
        dialect.ConfigureText(b.Property(c => c.Environment).HasColumnName("environment").HasConversion<string>(), null);
        dialect.ConfigureText(b.Property(c => c.ChainId).HasColumnName("chain_id"), StoreKeyLength);
        dialect.ConfigureText(b.Property(c => c.HeadStoreKey).HasColumnName("head_store_key"), null);
        dialect.ConfigureTime(b.Property(c => c.StartedAt).HasColumnName("started_at"));
        dialect.ConfigureText(b.Property(c => c.FirstOfferType).HasColumnName("first_offer_type").HasConversion<string>(), null);
        b.Property(c => c.FirstIsFreeTrial).HasColumnName("first_is_free_trial");
        dialect.ConfigureTime(b.Property(c => c.AutoRenewOffAt).HasColumnName("auto_renew_off_at"));
        dialect.ConfigureTime(b.Property(c => c.EndedAt).HasColumnName("ended_at"));
        dialect.ConfigureText(b.Property(c => c.EndReason).HasColumnName("end_reason").HasConversion<string>(), null);
        dialect.ConfigureTime(b.Property(c => c.LastEventAt).HasColumnName("last_event_at"));
        b.Property(c => c.IsLegacy).HasColumnName("is_legacy");

        // The lock key of the history writes; the statistics queries read by start and end.
        b.HasIndex(c => new { c.Store, c.ChainId }, "ux_" + table + "_chain").IsUnique();
        b.HasIndex(c => c.StartedAt, "ix_" + table + "_started");
        b.HasIndex(c => c.EndedAt, "ix_" + table + "_ended");
    }

    private static void ConfigureEvents(EntityTypeBuilder<SubscriptionEventEntity> b, string? schema, string table, EntitlementsDialect dialect)
    {
        b.ToTable(table, schema);
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(e => e.ChainRowId).HasColumnName("chain_row_id");
        dialect.ConfigureText(b.Property(e => e.Store).HasColumnName("store").HasConversion<string>(), StoreLength);
        dialect.ConfigureText(b.Property(e => e.Environment).HasColumnName("environment").HasConversion<string>(), null);
        dialect.ConfigureText(b.Property(e => e.ChainId).HasColumnName("chain_id"), null);
        dialect.ConfigureText(b.Property(e => e.Type).HasColumnName("type").HasConversion<string>(), EnumLength);
        dialect.ConfigureTime(b.Property(e => e.OccurredAt).HasColumnName("occurred_at"));
        dialect.ConfigureTime(b.Property(e => e.ObservedAt).HasColumnName("observed_at"));
        dialect.ConfigureText(b.Property(e => e.OfferType).HasColumnName("offer_type").HasConversion<string>(), null);
        b.Property(e => e.IsFreeTrial).HasColumnName("is_free_trial");
        b.Property(e => e.AutoRenews).HasColumnName("auto_renews");
        dialect.ConfigureTime(b.Property(e => e.ExpiresAt).HasColumnName("expires_at"));
        dialect.ConfigureText(b.Property(e => e.ProductId).HasColumnName("product_id"), null);
        dialect.ConfigureText(b.Property(e => e.EndReason).HasColumnName("end_reason").HasConversion<string>(), null);

        // The idempotency backstop (a redelivery inserts nothing) and the read of a chain; the
        // statistics queries read by type and time.
        b.HasIndex(e => new { e.ChainRowId, e.Type, e.OccurredAt }, "ux_" + table + "_event").IsUnique();
        b.HasIndex(e => new { e.Type, e.OccurredAt }, "ix_" + table + "_type_time");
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
