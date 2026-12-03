using Microsoft.Extensions.Time.Testing;
using StoreBilling.AppStore.Verification;

namespace StoreBilling.AppStore.Tests.Verification;

public class VerifiedChainCacheTests
{
    private static readonly byte[] Leaf = [1, 2, 3];
    private static readonly byte[] Intermediate = [4, 5, 6];

    [Fact]
    public void Added_chain_is_found_until_it_expires()
    {
        var time = new FakeTimeProvider();
        var cache = new VerifiedChainCache(time);

        Assert.False(cache.Contains(Leaf, Intermediate));
        cache.Add(Leaf, Intermediate);
        Assert.True(cache.Contains(Leaf, Intermediate));

        time.Advance(TimeSpan.FromMinutes(14));
        Assert.True(cache.Contains(Leaf, Intermediate));

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(cache.Contains(Leaf, Intermediate));
    }

    [Fact]
    public void Key_covers_leaf_and_intermediate()
    {
        var cache = new VerifiedChainCache(new FakeTimeProvider());
        cache.Add(Leaf, Intermediate);

        Assert.False(cache.Contains(Leaf, [9]));
        Assert.False(cache.Contains([9], Intermediate));
        // The key does not depend on where the leaf ends and the intermediate starts.
        Assert.False(cache.Contains([1, 2], [3, 4, 5, 6]));
    }

    [Fact]
    public void Cache_holds_at_most_32_entries()
    {
        var time = new FakeTimeProvider();
        var cache = new VerifiedChainCache(time);

        for (byte i = 0; i < 40; i++)
        {
            cache.Add([i], Intermediate);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(VerifiedChainCache.Capacity, cache.Count);
        Assert.False(cache.Contains([0], Intermediate));
        Assert.True(cache.Contains([39], Intermediate));
    }

    [Fact]
    public void Expired_entries_are_removed_first_when_full()
    {
        var time = new FakeTimeProvider();
        var cache = new VerifiedChainCache(time);
        for (byte i = 0; i < VerifiedChainCache.Capacity; i++)
        {
            cache.Add([i], Intermediate);
        }

        time.Advance(TimeSpan.FromMinutes(16));
        cache.Add([200], Intermediate);

        Assert.Equal(1, cache.Count);
    }
}
