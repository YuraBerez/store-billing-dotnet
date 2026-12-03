namespace StoreBilling;

/// <summary>Sends each proof to the verifier of the store named in the proof.</summary>
public sealed class CompositeSubscriptionVerifier : ISubscriptionVerifier
{
    private readonly Dictionary<Store, IStoreVerifier> verifiers = [];

    /// <summary>Creates the composite.</summary>
    /// <param name="verifiers">The store verifiers. Two verifiers for one store are a configuration error.</param>
    /// <exception cref="StoreConfigurationException">Two verifiers handle the same store.</exception>
    public CompositeSubscriptionVerifier(IEnumerable<IStoreVerifier> verifiers)
    {
        ArgumentNullException.ThrowIfNull(verifiers);
        foreach (var verifier in verifiers)
        {
            if (!this.verifiers.TryAdd(verifier.Store, verifier))
            {
                throw new StoreConfigurationException($"More than one verifier is registered for store {verifier.Store}.");
            }
        }
    }

    /// <inheritdoc />
    public Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default) =>
        For(proof).VerifySubscriptionAsync(proof, ct);

    /// <inheritdoc />
    public Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default) =>
        For(proof).VerifyPurchaseAsync(proof, ct);

    /// <inheritdoc />
    public Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default) =>
        For(proof).AcknowledgeAsync(proof, ct);

    private IStoreVerifier For(PurchaseProof proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        return verifiers.TryGetValue(proof.Store, out var verifier)
            ? verifier
            : throw new StoreConfigurationException($"No verifier is registered for store {proof.Store}.");
    }
}
