using System.Security.Cryptography;

namespace StoreBilling.AppStore.Verification;

/// <summary>
/// Remembers certificate chains that passed an online revocation check, for 15 minutes, keyed by
/// the SHA-256 of the leaf and the intermediate. It holds at most <see cref="Capacity"/> entries.
/// </summary>
internal sealed class VerifiedChainCache(TimeProvider timeProvider)
{
    public const int Capacity = 32;

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly Dictionary<string, DateTimeOffset> entries = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    public bool Contains(byte[] leaf, byte[] intermediate)
    {
        var key = Key(leaf, intermediate);
        lock (gate)
        {
            return entries.TryGetValue(key, out var expires) && expires > timeProvider.GetUtcNow();
        }
    }

    public void Add(byte[] leaf, byte[] intermediate)
    {
        var key = Key(leaf, intermediate);
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            if (!entries.ContainsKey(key) && entries.Count >= Capacity)
            {
                foreach (var expired in entries.Where(e => e.Value <= now).Select(e => e.Key).ToList())
                {
                    entries.Remove(expired);
                }

                if (entries.Count >= Capacity)
                {
                    entries.Remove(entries.MinBy(e => e.Value).Key);
                }
            }

            entries[key] = now + Lifetime;
        }
    }

    private static string Key(byte[] leaf, byte[] intermediate)
    {
        Span<byte> hashes = stackalloc byte[64];
        SHA256.HashData(leaf, hashes[..32]);
        SHA256.HashData(intermediate, hashes[32..]);
        return Convert.ToHexString(SHA256.HashData(hashes));
    }
}
