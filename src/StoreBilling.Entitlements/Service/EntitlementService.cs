using System.Collections.Frozen;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace StoreBilling.Entitlements;

/// <summary>
/// The read path and the manual grants of <see cref="IEntitlementService"/>. The snapshot rules are in
/// <c>EntitlementService.Apply.cs</c>.
/// </summary>
internal sealed partial class EntitlementService(
    IEntitlementStore store,
    IEntitlementCatalogProvider catalogProvider,
    EntitlementCatalogCache catalogCache,
    IOptions<EntitlementOptions> options,
    TimeProvider timeProvider,
    ILogger logger) : IEntitlementService
{
    public async Task<bool> HasFeatureAsync(EntitlementSubject subject, string featureKey, DateTimeOffset? now = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(featureKey);
        var access = await GetAccessAsync(subject, now, ct).ConfigureAwait(false);
        return access.HasFeature(featureKey);
    }

    public async Task<bool> HasEntitlementAsync(EntitlementSubject subject, string entitlementKey, DateTimeOffset? now = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entitlementKey);
        var access = await GetAccessAsync(subject, now, ct).ConfigureAwait(false);
        return access.HasEntitlement(entitlementKey);
    }

    public async Task<AccessSet> GetAccessAsync(EntitlementSubject subject, DateTimeOffset? now = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var at = now ?? timeProvider.GetUtcNow();
        var catalog = await catalogCache.GetCatalogAsync(catalogProvider, ct).ConfigureAwait(false);
        var grants = await store.ListActiveGrantsAsync(subject, at, ct).ConfigureAwait(false);

        var sources = new Dictionary<string, SourceSet>(StringComparer.Ordinal);
        var unknown = new HashSet<string>(StringComparer.Ordinal);

        // The store filters in its query; the same rule runs again here, so a store cannot give more access.
        foreach (var grant in grants.StoreGrants.Where(g => g.GrantsAccess(at)))
        {
            var inGrace = grant.SubscriptionStatus == SubscriptionStatus.GracePeriod;
            foreach (var item in grant.Items)
            {
                // An item that ended (for example a removed Google Play add-on) gives nothing,
                // except in the grace period, which covers every item.
                if (!inGrace && item.ExpiresAt <= at)
                {
                    continue;
                }

                var end = grant.Kind == GrantKind.Purchase ? null
                    : inGrace ? grant.GracePeriodEndsAt
                    : item.ExpiresAt ?? grant.ExpiresAt;
                foreach (var key in catalog.ResolveEntitlements(grant.Store, item))
                {
                    Sources(key).Add(grant, end);
                }
            }
        }

        foreach (var grant in grants.ManualGrants.Where(g => g.IsActive(at)))
        {
            if (catalog.ContainsEntitlement(grant.EntitlementKey))
            {
                Sources(grant.EntitlementKey).Add(grant);
            }
            else
            {
                unknown.Add(grant.EntitlementKey);
            }
        }

        var entitlements = sources
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Value.ToEntitlement(p.Key))
            .ToArray();
        return new AccessSet(subject, at)
        {
            Entitlements = entitlements,
            Features = catalog.ResolveFeatures(sources.Keys).ToFrozenSet(StringComparer.Ordinal),
            UnknownEntitlementKeys = unknown.ToFrozenSet(StringComparer.Ordinal),
        };

        SourceSet Sources(string key)
        {
            if (!sources.TryGetValue(key, out var set))
            {
                set = new SourceSet();
                sources[key] = set;
            }

            return set;
        }
    }

    public async Task<ManualGrant> GrantAsync(ManualGrantRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckSubject(request.Subject);
        if (!EntitlementKeys.IsValid(request.EntitlementKey))
        {
            throw new ArgumentException($"The entitlement key '{request.EntitlementKey}' must match ^[a-z0-9][a-z0-9._-]{{0,63}}$.", nameof(request));
        }

        CheckReason(request.Reason, required: true);
        if (string.IsNullOrWhiteSpace(request.GrantedBy))
        {
            throw new ArgumentException("GrantedBy must not be empty.", nameof(request));
        }

        var now = timeProvider.GetUtcNow();
        var startsAt = request.StartsAt ?? now;
        if (request.EndsAt <= startsAt)
        {
            throw new ArgumentException("EndsAt must be after StartsAt.", nameof(request));
        }

        var catalog = await catalogCache.GetCatalogAsync(catalogProvider, ct).ConfigureAwait(false);
        if (!catalog.ContainsEntitlement(request.EntitlementKey))
        {
            throw new ArgumentException($"The entitlement '{request.EntitlementKey}' is not in the catalog.", nameof(request));
        }

        var grant = new ManualGrant
        {
#if NET9_0_OR_GREATER
            Id = Guid.CreateVersion7(now),
#else
            Id = Guid.NewGuid(),
#endif
            Subject = request.Subject,
            EntitlementKey = request.EntitlementKey,
            StartsAt = startsAt,
            EndsAt = request.EndsAt,
            Reason = request.Reason,
            GrantedBy = request.GrantedBy,
            GrantedAt = now,
        };
        await store.AddManualGrantAsync(grant, ct).ConfigureAwait(false);
        EntitlementsLog.ManualGrantCreated(logger, grant.Id, grant.EntitlementKey);
        return grant;
    }

    public async Task<bool> RevokeGrantAsync(Guid grantId, string revokedBy, string? reason = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revokedBy);
        CheckReason(reason, required: false);
        var revoked = await store.RevokeManualGrantAsync(grantId, timeProvider.GetUtcNow(), revokedBy, reason, ct).ConfigureAwait(false);
        if (revoked)
        {
            EntitlementsLog.ManualGrantRevoked(logger, grantId);
        }

        return revoked;
    }

    public async Task<bool> RevokeGrantAsync(EntitlementSubject subject, Guid grantId, string revokedBy, string? reason = null, CancellationToken ct = default)
    {
        CheckSubject(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(revokedBy);
        CheckReason(reason, required: false);

        // The subject of a manual grant never changes, so the check and the revoke need no transaction.
        if (await store.FindManualGrantAsync(subject, grantId, ct).ConfigureAwait(false) is null)
        {
            return false;
        }

        return await RevokeGrantAsync(grantId, revokedBy, reason, ct).ConfigureAwait(false);
    }

    private static void CheckSubject(EntitlementSubject? subject)
    {
        if (subject is null || string.IsNullOrWhiteSpace(subject.Type) || string.IsNullOrWhiteSpace(subject.Id))
        {
            throw new ArgumentException("The subject, its type and its identifier must not be empty.", nameof(subject));
        }
    }

    private static void CheckReason(string? reason, bool required)
    {
        if (required && string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("The reason must not be empty.", nameof(reason));
        }

        if (reason?.Length > ManualGrantRequest.MaxReasonLength)
        {
            throw new ArgumentException($"The reason must have at most {ManualGrantRequest.MaxReasonLength} characters.", nameof(reason));
        }
    }

    /// <summary>The sources of one entitlement.</summary>
    private sealed class SourceSet
    {
        private readonly List<StoreGrant> storeSources = [];
        private readonly List<ManualGrant> manualSources = [];
        private bool noEnd;
        private DateTimeOffset? latestEnd;

        public void Add(StoreGrant grant, DateTimeOffset? end)
        {
            if (!storeSources.Contains(grant))
            {
                storeSources.Add(grant);
            }

            AddEnd(end);
        }

        public void Add(ManualGrant grant)
        {
            manualSources.Add(grant);
            AddEnd(grant.EndsAt);
        }

        public ActiveEntitlement ToEntitlement(string key) => new(key)
        {
            EndsAt = noEnd ? null : latestEnd,
            StoreSources = storeSources,
            ManualSources = manualSources,
        };

        private void AddEnd(DateTimeOffset? end)
        {
            if (end is null)
            {
                noEnd = true;
            }
            else if (latestEnd is null || end > latestEnd)
            {
                latestEnd = end;
            }
        }
    }
}
