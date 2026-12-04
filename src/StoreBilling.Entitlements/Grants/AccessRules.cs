namespace StoreBilling.Entitlements;

/// <summary>
/// The access rule of a subscription state. <see cref="StoreGrant.GrantsAccess"/> and the in-memory
/// store filter use it; a test pins it to <see cref="SubscriptionSnapshot.GrantsAccess"/>.
/// </summary>
internal static class AccessRules
{
    public static bool SubscriptionGrantsAccess(SubscriptionStatus status, DateTimeOffset? expiresAt, DateTimeOffset? gracePeriodEndsAt, DateTimeOffset now) => status switch
    {
        SubscriptionStatus.Active => expiresAt is null || expiresAt > now,
        SubscriptionStatus.GracePeriod => gracePeriodEndsAt is null || gracePeriodEndsAt > now,
        _ => false,
    };
}
