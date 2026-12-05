using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

/// <summary>
/// A Google Play replacement whose linked grant belongs to another subject: the linked grant is never
/// superseded. Runs through the public registration, so every store test project derives from it (a
/// store test project links this file, <c>Fakes/TestData.cs</c> and <c>Fakes/ListLoggerFactory.cs</c>).
/// </summary>
public abstract class LinkedGrantSubjectContract
{
    private const string TokenA = "test-token-000A";
    private const string TokenB = "test-token-000B";
    private const string TokenC = "test-token-000C";

    /// <summary>Creates services with the entitlements, the test catalog and an empty store.</summary>
    protected abstract Task<IServiceCollection> CreateServicesAsync();

    [Fact]
    public async Task ApplyAsync_does_not_supersede_a_linked_grant_of_another_subject()
    {
        await using var harness = await CreateHarnessAsync();
        await harness.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0, accountToken: TestData.BobToken), TestData.Bob, TestData.BobToken);

        var result = await harness.ApplyAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), TestData.Alice, TestData.AliceToken);

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.False(result.SupersededLinked);
        Assert.Equal(TestData.Alice, result.Grant!.Subject);
        await harness.AssertBothHaveAccessAsync();
        var log = Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6008);
        Assert.Equal(LogLevel.Warning, log.Level);
        foreach (var secret in new[] { TokenA, TokenB, TestData.AliceToken, TestData.BobToken, TestData.Alice.Id, TestData.Bob.Id })
        {
            Assert.DoesNotContain(secret, log.Message, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6002);
    }

    [Fact]
    public async Task RefreshAsync_does_not_supersede_a_linked_grant_of_another_subject()
    {
        await using var harness = await CreateHarnessAsync();
        await harness.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0, accountToken: TestData.BobToken), TestData.Bob, TestData.BobToken);
        await harness.ApplyAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA), TestData.Alice, TestData.AliceToken);

        var result = await harness.RefreshAsync(TestData.GoogleSnapshot(TokenB, linkedPurchaseToken: TokenA, observedAt: TestData.T0.AddHours(2)));

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.False(result.SupersededLinked);
        Assert.Equal(TestData.Alice, result.Grant!.Subject);
        await harness.AssertBothHaveAccessAsync();
        Assert.Equal(2, harness.Logs.Entries.Count(e => e.EventId.Id == 6008));
    }

    [Fact]
    public async Task RefreshAsync_of_a_new_token_binds_to_the_linked_subject_and_supersedes()
    {
        await using var harness = await CreateHarnessAsync();
        await harness.ApplyAsync(TestData.GoogleSnapshot(TokenA, observedAt: TestData.T0, accountToken: TestData.BobToken), TestData.Bob, TestData.BobToken);

        var result = await harness.RefreshAsync(TestData.GoogleSnapshot(TokenC, linkedPurchaseToken: TokenA, accountToken: TestData.BobToken));

        Assert.Equal(ApplyOutcome.Applied, result.Outcome);
        Assert.True(result.SupersededLinked);
        Assert.Equal(TestData.Bob, result.Grant!.Subject);
        Assert.Equal(TokenC, (await harness.FindAsync(TokenA))!.SupersededBy);
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6008);
    }

    private async Task<Harness> CreateHarnessAsync()
    {
        var services = await CreateServicesAsync();
        var logs = new ListLoggerFactory();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(TestData.T0.AddDays(1)));
        services.AddSingleton<ILoggerFactory>(new ListLoggerFactoryAdapter(logs));
        return new Harness(services.BuildServiceProvider(), logs);
    }

    private sealed class Harness(ServiceProvider provider, ListLoggerFactory logs) : IAsyncDisposable
    {
        public ListLoggerFactory Logs { get; } = logs;

        public Task<ApplyResult> ApplyAsync(SubscriptionSnapshot snapshot, EntitlementSubject subject, string token) =>
            InScopeAsync(s => s.GetRequiredService<IEntitlementService>().ApplyAsync(snapshot, subject, token, CancellationToken.None));

        public Task<ApplyResult> RefreshAsync(SubscriptionSnapshot snapshot) =>
            InScopeAsync(s => s.GetRequiredService<IEntitlementService>().RefreshAsync(snapshot, CancellationToken.None));

        public Task<StoreGrant?> FindAsync(string token) =>
            InScopeAsync(s => s.GetRequiredService<IEntitlementStore>().FindStoreGrantAsync(Store.GooglePlay, token));

        /// <summary>The old grant keeps its owner and is not superseded; both subjects have access.</summary>
        public async Task AssertBothHaveAccessAsync()
        {
            var old = await FindAsync(TokenA);
            Assert.Equal(TestData.Bob, old!.Subject);
            Assert.Null(old.SupersededBy);
            Assert.True(await InScopeAsync(s => s.GetRequiredService<IEntitlementService>().HasFeatureAsync(TestData.Bob, "offline_maps")));
            Assert.True(await InScopeAsync(s => s.GetRequiredService<IEntitlementService>().HasFeatureAsync(TestData.Alice, "offline_maps")));
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();

        private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> call)
        {
            await using var scope = provider.CreateAsyncScope();
            return await call(scope.ServiceProvider);
        }
    }

    private sealed class ListLoggerFactoryAdapter(ListLoggerFactory logs) : ILoggerFactory
    {
        public ILogger CreateLogger(string categoryName) => logs.CreateLogger(categoryName);

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public void Dispose()
        {
        }
    }
}
