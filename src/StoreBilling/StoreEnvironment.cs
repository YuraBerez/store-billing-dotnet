namespace StoreBilling;

/// <summary>The store environment a purchase comes from.</summary>
public enum StoreEnvironment
{
    /// <summary>Real purchases.</summary>
    Production,

    /// <summary>Test purchases (App Store Sandbox, Google Play test purchases).</summary>
    Sandbox,
}
