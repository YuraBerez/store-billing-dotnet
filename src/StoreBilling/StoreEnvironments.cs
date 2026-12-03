namespace StoreBilling;

/// <summary>A set of store environments, for example the environments a host accepts.</summary>
[Flags]
public enum StoreEnvironments
{
    /// <summary>No environment.</summary>
    None = 0,

    /// <summary>Real purchases.</summary>
    Production = 1,

    /// <summary>Test purchases.</summary>
    Sandbox = 2,
}

/// <summary>Helpers for <see cref="StoreEnvironments"/>.</summary>
public static class StoreEnvironmentsExtensions
{
    /// <summary>Returns <see langword="true"/> when <paramref name="set"/> contains <paramref name="environment"/>.</summary>
    /// <param name="set">The set of environments.</param>
    /// <param name="environment">The environment to look for.</param>
    public static bool Includes(this StoreEnvironments set, StoreEnvironment environment) => environment switch
    {
        StoreEnvironment.Production => set.HasFlag(StoreEnvironments.Production),
        StoreEnvironment.Sandbox => set.HasFlag(StoreEnvironments.Sandbox),
        _ => false,
    };
}
