namespace StoreBilling;

/// <summary>Verifies purchases against the store that sold them.</summary>
public interface ISubscriptionVerifier
{
    /// <summary>Verifies a subscription proof and returns the current state of the subscription.</summary>
    /// <param name="proof">The proof from the client.</param>
    /// <param name="ct">The cancellation token.</param>
    Task<SubscriptionSnapshot> VerifySubscriptionAsync(PurchaseProof proof, CancellationToken ct = default);

    /// <summary>Verifies a one-time purchase proof and returns the purchase.</summary>
    /// <param name="proof">The proof from the client.</param>
    /// <param name="ct">The cancellation token.</param>
    Task<PurchaseSnapshot> VerifyPurchaseAsync(PurchaseProof proof, CancellationToken ct = default);

    /// <summary>Acknowledges a purchase. A no-op for stores that need no acknowledgement.</summary>
    /// <param name="proof">The proof from the client.</param>
    /// <param name="ct">The cancellation token.</param>
    Task AcknowledgeAsync(PurchaseProof proof, CancellationToken ct = default);
}
