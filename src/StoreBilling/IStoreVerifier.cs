namespace StoreBilling;

/// <summary>A verifier for one store.</summary>
public interface IStoreVerifier : ISubscriptionVerifier
{
    /// <summary>The store this verifier handles.</summary>
    Store Store { get; }
}
