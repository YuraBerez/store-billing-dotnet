namespace StoreBilling;

/// <summary>Sends each proof to the verifier of the store named in the proof.</summary>
public sealed class CompositeSubscriptionVerifier : ISubscriptionVerifier
{
    private readonly Dictionary<Store, IStoreVerifier> verifiers = [];

    /// <summary>Creates the composite.</summary>
    /// <param name="verifiers">The store verifiers. Two verifiers for one store are a configuration error.</param>
    /// <exception cref="ArgumentException">The sequence contains a null verifier.</exception>
    /// <exception cref="StoreConfigurationException">Two verifiers handle the same store.</exception>
    public CompositeSubscriptionVerifier(IEnumerable<IStoreVerifier> verifiers)
    {
        ArgumentNullException.ThrowIfNull(verifiers);
        foreach (var verifier in verifiers)
        {
            if (verifier is null)
            {
                throw new ArgumentException("The sequence contains a null verifier.", nameof(verifiers));
            }

            if (!this.verifiers.TryAdd(verifier.Store, verifier))
            {
                throw new StoreConfigurationException($"More than one verifier is registered for store {verifier.Store}.");
            }
        }
    }

    // Argument errors throw synchronously (usage bugs); a missing store verifier is reported
    // through the returned task, like every other verification failure.

    /// <inheritdoc />
    public Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return verifiers.TryGetValue(proof.Store, out var verifier)
            ? verifier.VerifySubscriptionAsync(proof, ct)
            : Task.FromException<SubscriptionSnapshot>(Missing(proof.Store));
    }

    /// <inheritdoc />
    public Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return verifiers.TryGetValue(proof.Store, out var verifier)
            ? verifier.VerifyPurchaseAsync(proof, ct)
            : Task.FromException<PurchaseSnapshot>(Missing(proof.Store));
    }

    /// <inheritdoc />
    public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return verifiers.TryGetValue(proof.Store, out var verifier)
            ? verifier.AcknowledgeAsync(proof, ct)
            : Task.FromException(Missing(proof.Store));
    }

    private static StoreConfigurationException Missing(Store store) =>
        new($"No verifier is registered for store {store}.");
}
