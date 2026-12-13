namespace StoreBilling.Entitlements.EntityFrameworkCore;

// The entities are internal: the host cannot load them, change them and save them over a result of
// the store's compare-and-set writes. The store reads them without tracking and writes with SQL.

/// <summary>A row of the store grants table: one <see cref="StoreGrant"/>, line items as JSON.</summary>
internal sealed class StoreGrantEntity
{
    public Guid Id { get; set; }

    public Store Store { get; set; }

    public StoreEnvironment Environment { get; set; }

    public GrantKind Kind { get; set; }

    public string StoreKey { get; set; } = "";

    public string SubjectType { get; set; } = "";

    public string SubjectId { get; set; } = "";

    public string? AccountToken { get; set; }

    public string Items { get; set; } = "[]";

    public SubscriptionStatus? SubscriptionStatus { get; set; }

    public PurchaseState? PurchaseState { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? GracePeriodEndsAt { get; set; }

    public string? LinkedStoreKey { get; set; }

    public string? SupersededBy { get; set; }

    public string? ChainId { get; set; }

    public bool? AutoRenews { get; set; }

    public OfferType? OfferType { get; set; }

    public bool? IsFreeTrial { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset ObservedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public StoreGrant ToGrant() => new()
    {
        Store = Store,
        Environment = Environment,
        Kind = Kind,
        StoreKey = StoreKey,
        Subject = new EntitlementSubject(SubjectType, SubjectId),
        AccountToken = AccountToken,
        Items = EntitlementsJson.ReadItems(Items),
        SubscriptionStatus = SubscriptionStatus,
        PurchaseState = PurchaseState,
        ExpiresAt = ExpiresAt,
        GracePeriodEndsAt = GracePeriodEndsAt,
        LinkedStoreKey = LinkedStoreKey,
        SupersededBy = SupersededBy,
        ChainId = ChainId,
        AutoRenews = AutoRenews,
        OfferType = OfferType,
        IsFreeTrial = IsFreeTrial,
        StartedAt = StartedAt,
        ObservedAt = ObservedAt,
        UpdatedAt = UpdatedAt,
    };
}

/// <summary>A row of the subscription chains table: one <see cref="SubscriptionChain"/>.</summary>
internal sealed class SubscriptionChainEntity
{
    public Guid Id { get; set; }

    public Store Store { get; set; }

    public StoreEnvironment Environment { get; set; }

    public string ChainId { get; set; } = "";

    public string HeadStoreKey { get; set; } = "";

    public DateTimeOffset? StartedAt { get; set; }

    public OfferType? FirstOfferType { get; set; }

    public bool? FirstIsFreeTrial { get; set; }

    public DateTimeOffset? AutoRenewOffAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public SubscriptionEndReason? EndReason { get; set; }

    public DateTimeOffset? LastEventAt { get; set; }

    public bool IsLegacy { get; set; }

    public SubscriptionChain ToChain() => new()
    {
        Store = Store,
        Environment = Environment,
        ChainId = ChainId,
        HeadStoreKey = HeadStoreKey,
        StartedAt = StartedAt,
        FirstOfferType = FirstOfferType,
        FirstIsFreeTrial = FirstIsFreeTrial,
        AutoRenewOffAt = AutoRenewOffAt,
        EndedAt = EndedAt,
        EndReason = EndReason,
        LastEventAt = LastEventAt,
        IsLegacy = IsLegacy,
    };
}

/// <summary>
/// A row of the subscription events table: one <see cref="SubscriptionEvent"/>. <see cref="ChainRowId"/>
/// is the <see cref="SubscriptionChainEntity.Id"/> of its chain: the unique key (chain row, type, time)
/// stays short enough for every database, also with a long chain ID.
/// </summary>
internal sealed class SubscriptionEventEntity
{
    public Guid Id { get; set; }

    public Guid ChainRowId { get; set; }

    public Store Store { get; set; }

    public StoreEnvironment Environment { get; set; }

    public string ChainId { get; set; } = "";

    public SubscriptionEventType Type { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public DateTimeOffset ObservedAt { get; set; }

    public OfferType OfferType { get; set; }

    public bool IsFreeTrial { get; set; }

    public bool AutoRenews { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public string? ProductId { get; set; }

    public SubscriptionEndReason? EndReason { get; set; }

    public SubscriptionEvent ToEvent() => new()
    {
        Store = Store,
        Environment = Environment,
        ChainId = ChainId,
        Type = Type,
        OccurredAt = OccurredAt,
        ObservedAt = ObservedAt,
        OfferType = OfferType,
        IsFreeTrial = IsFreeTrial,
        AutoRenews = AutoRenews,
        ExpiresAt = ExpiresAt,
        ProductId = ProductId,
        EndReason = EndReason,
    };
}

/// <summary>A row of the manual grants table: one <see cref="ManualGrant"/>.</summary>
internal sealed class ManualGrantEntity
{
    public Guid Id { get; set; }

    public string SubjectType { get; set; } = "";

    public string SubjectId { get; set; } = "";

    public string EntitlementKey { get; set; } = "";

    public DateTimeOffset StartsAt { get; set; }

    public DateTimeOffset? EndsAt { get; set; }

    public string Reason { get; set; } = "";

    public string GrantedBy { get; set; } = "";

    public DateTimeOffset GrantedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public string? RevokedBy { get; set; }

    public string? RevokeReason { get; set; }

    public ManualGrant ToGrant() => new()
    {
        Id = Id,
        Subject = new EntitlementSubject(SubjectType, SubjectId),
        EntitlementKey = EntitlementKey,
        StartsAt = StartsAt,
        EndsAt = EndsAt,
        Reason = Reason,
        GrantedBy = GrantedBy,
        GrantedAt = GrantedAt,
        RevokedAt = RevokedAt,
        RevokedBy = RevokedBy,
        RevokeReason = RevokeReason,
    };
}

/// <summary>The one row of the catalog table (<see cref="Id"/> = <see cref="SingleId"/>).</summary>
internal sealed class CatalogEntity
{
    public const int SingleId = 1;

    public int Id { get; set; }

    public string Version { get; set; } = "";

    public string Definition { get; set; } = "";
}
