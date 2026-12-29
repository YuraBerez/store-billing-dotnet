using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Storage;

/// <summary>
/// The behavior every <see cref="IEntitlementStore"/> must have. A store test class derives from it
/// and creates an empty store. Other test projects can link this file and <c>Fakes/TestData.cs</c>.
/// Times that must differ are at least one microsecond apart: a database such as PostgreSQL keeps
/// microseconds, not ticks.
/// </summary>
public abstract class EntitlementStoreContract
{
    private static readonly DateTimeOffset Now = TestData.T0.AddDays(1);

    /// <summary>Creates an empty store.</summary>
    protected abstract Task<IEntitlementStore> CreateStoreAsync();

    [Fact]
    public async Task Find_returns_null_for_an_unknown_key()
    {
        var store = await CreateStoreAsync();

        Assert.Null(await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"));
    }

    // These tests cover the deprecated UpsertStoreGrantAsync (ADR-0012). It keeps its behavior until 2.0.
#pragma warning disable CS0618
    [Fact]
    public async Task Upsert_inserts_a_new_grant()
    {
        var store = await CreateStoreAsync();
        var grant = TestData.Subscription() with
        {
            Items = [new LineItem { ProductId = "premium", PlanId = "monthly", OfferId = "intro", Quantity = 2, ExpiresAt = TestData.T0.AddDays(30) }],
            LinkedStoreKey = "1000000000000000",
            GracePeriodEndsAt = TestData.T0.AddDays(33),
        };

        var result = await store.UpsertStoreGrantAsync(grant);

        Assert.Equal(StoreGrantWriteResult.Inserted, result);
        var found = await store.FindStoreGrantAsync(Store.AppStore, grant.StoreKey);
        AssertSameGrant(grant, found);
    }

    [Fact]
    public async Task Find_compares_the_store_and_the_key()
    {
        var store = await CreateStoreAsync();
        await store.UpsertStoreGrantAsync(TestData.Subscription());

        Assert.Null(await store.FindStoreGrantAsync(Store.GooglePlay, "1000000000000001"));
        Assert.Null(await store.FindStoreGrantAsync(Store.AppStore, "1000000000000002"));
    }

    [Fact]
    public async Task Upsert_updates_with_a_newer_snapshot_and_keeps_the_subject_and_supersede()
    {
        var store = await CreateStoreAsync();
        await store.UpsertStoreGrantAsync(TestData.Subscription());
        await store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000000002");
        var newer = TestData.Subscription() with
        {
            SubscriptionStatus = SubscriptionStatus.Refunded,
            AccountToken = null,
            ExpiresAt = TestData.T0.AddDays(60),
            ObservedAt = TestData.T0.AddMinutes(1),
            UpdatedAt = TestData.T0.AddMinutes(2),
            Items = [new LineItem { ProductId = "premium_yearly" }],
        };

        var result = await store.UpsertStoreGrantAsync(newer);

        Assert.Equal(StoreGrantWriteResult.Updated, result);
        var found = await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        AssertSameGrant(newer with { SupersededBy = "1000000000000002" }, found);
    }

    [Fact]
    public async Task Upsert_of_an_older_or_equal_snapshot_is_stale()
    {
        var store = await CreateStoreAsync();
        var stored = TestData.Subscription();
        await store.UpsertStoreGrantAsync(stored);

        var equal = await store.UpsertStoreGrantAsync(stored with { SubscriptionStatus = SubscriptionStatus.Expired });
        var older = await store.UpsertStoreGrantAsync(stored with { SubscriptionStatus = SubscriptionStatus.Expired, ObservedAt = TestData.T0.AddMicroseconds(-1) });

        Assert.Equal(StoreGrantWriteResult.Stale, equal);
        Assert.Equal(StoreGrantWriteResult.Stale, older);
        AssertSameGrant(stored, await store.FindStoreGrantAsync(Store.AppStore, stored.StoreKey));
    }

    [Fact]
    public async Task Upsert_for_another_subject_is_not_written()
    {
        var store = await CreateStoreAsync();
        var stored = TestData.Subscription();
        await store.UpsertStoreGrantAsync(stored);

        var result = await store.UpsertStoreGrantAsync(stored with { Subject = TestData.Bob, ObservedAt = TestData.T0.AddDays(1) });

        Assert.Equal(StoreGrantWriteResult.BoundToOtherSubject, result);
        AssertSameGrant(stored, await store.FindStoreGrantAsync(Store.AppStore, stored.StoreKey));
    }

    [Fact]
    public async Task Upsert_compares_the_subject_type()
    {
        var store = await CreateStoreAsync();
        await store.UpsertStoreGrantAsync(TestData.Subscription());

        var result = await store.UpsertStoreGrantAsync(TestData.Subscription() with
        {
            Subject = new EntitlementSubject("device", TestData.Alice.Id),
            ObservedAt = TestData.T0.AddDays(1),
        });

        Assert.Equal(StoreGrantWriteResult.BoundToOtherSubject, result);
    }

    [Fact]
    public async Task Parallel_upserts_in_random_order_keep_the_newest_snapshot()
    {
        var store = await CreateStoreAsync();
        var grants = Enumerable.Range(1, 50)
            .Select(i => TestData.Subscription() with { ObservedAt = TestData.T0.AddSeconds(i), ExpiresAt = TestData.T0.AddDays(i) })
            .OrderBy(_ => Random.Shared.Next())
            .ToList();

        var results = await Task.WhenAll(grants.Select(g => Task.Run(() => store.UpsertStoreGrantAsync(g))));

        Assert.Equal(1, results.Count(r => r == StoreGrantWriteResult.Inserted));
        var found = await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        Assert.Equal(TestData.T0.AddSeconds(50), found!.ObservedAt);
        Assert.Equal(TestData.T0.AddDays(50), found.ExpiresAt);
    }
#pragma warning restore CS0618

    [Fact]
    public async Task MarkSuperseded_sets_it_once_and_ignores_an_unknown_key()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(TestData.Subscription());

        await store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000000002");
        await store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000000003");
        await store.MarkSupersededAsync(Store.AppStore, "1000000000000009", "1000000000000002");

        var found = await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001");
        Assert.Equal("1000000000000002", found!.SupersededBy);
        Assert.Null(await store.FindStoreGrantAsync(Store.AppStore, "1000000000000009"));
    }

    [Fact]
    public async Task ListActiveGrants_loads_only_store_grants_that_can_give_access()
    {
        var store = await CreateStoreAsync();
        var active = TestData.Subscription("s-active");
        var noEnd = TestData.Subscription("s-no-end") with { ExpiresAt = null };
        var grace = TestData.Subscription("s-grace") with
        {
            SubscriptionStatus = SubscriptionStatus.GracePeriod,
            ExpiresAt = TestData.T0,
            GracePeriodEndsAt = Now.AddDays(1),
        };
        var purchased = TestData.Purchase("p-purchased");
        foreach (var grant in new[]
        {
            active, noEnd, grace, purchased,
            TestData.Subscription("s-expired-at-now") with { ExpiresAt = Now },
            TestData.Subscription("s-grace-ended") with { SubscriptionStatus = SubscriptionStatus.GracePeriod, GracePeriodEndsAt = Now },
            TestData.Subscription("s-superseded"),
            TestData.Subscription("s-other-subject") with { Subject = TestData.Bob },
            TestData.Purchase("p-refunded") with { PurchaseState = PurchaseState.Refunded },
            TestData.Purchase("p-pending") with { PurchaseState = PurchaseState.Pending },
        })
        {
            await store.ApplyStoreGrantAsync(grant);
        }

        foreach (var status in new[]
        {
            SubscriptionStatus.Refunded, SubscriptionStatus.Revoked, SubscriptionStatus.Expired, SubscriptionStatus.OnHold,
            SubscriptionStatus.Paused, SubscriptionStatus.Pending, SubscriptionStatus.Unknown,
        })
        {
            await store.ApplyStoreGrantAsync(TestData.Subscription($"s-{status}") with { SubscriptionStatus = status });
        }

        await store.MarkSupersededAsync(Store.AppStore, "s-superseded", "s-active");

        var grants = await store.ListActiveGrantsAsync(TestData.Alice, Now);

        Assert.Equal(
            ["p-purchased", "s-active", "s-grace", "s-no-end"],
            grants.StoreGrants.Select(g => g.StoreKey).Order(StringComparer.Ordinal));
        Assert.Empty(grants.ManualGrants);
    }

    [Fact]
    public async Task ListActiveGrants_store_filter_agrees_with_the_access_rule_for_every_row()
    {
        // One data set, three checks (plan section 8): the store filter, StoreGrant.GrantsAccess and
        // the core rule (SubscriptionSnapshot/PurchaseSnapshot.GrantsAccess) must give the same rows.
        var store = await CreateStoreAsync();
        DateTimeOffset?[] ends = [null, Now.AddSeconds(-1), Now, Now.AddSeconds(1), Now.AddDays(3)];
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var superseded = new List<string>();
        var n = 0;
        foreach (var status in Enum.GetValues<SubscriptionStatus>())
        {
            foreach (var expiresAt in ends)
            {
                foreach (var graceEndsAt in ends)
                {
                    foreach (var isSuperseded in new[] { false, true })
                    {
                        var key = $"s-{n++:D4}";
                        var grant = TestData.Subscription(key) with { SubscriptionStatus = status, ExpiresAt = expiresAt, GracePeriodEndsAt = graceEndsAt };
                        var snapshot = new SubscriptionSnapshot
                        {
                            Store = Store.AppStore,
                            Environment = StoreEnvironment.Production,
                            SubscriptionId = key,
                            ProductIds = ["premium_monthly"],
                            Status = status,
                            ExpiresAt = expiresAt,
                            GracePeriodEndsAt = graceEndsAt,
                        };
                        await AddAsync(store, grant, isSuperseded, snapshot.GrantsAccess(Now), expected, superseded);
                    }
                }
            }
        }

        foreach (var state in Enum.GetValues<PurchaseState>())
        {
            foreach (var isSuperseded in new[] { false, true })
            {
                var key = $"p-{n++:D4}";
                var snapshot = new PurchaseSnapshot { Store = Store.GooglePlay, Environment = StoreEnvironment.Production, LineItems = [], State = state };
                await AddAsync(store, TestData.Purchase(key) with { PurchaseState = state }, isSuperseded, snapshot.GrantsAccess(), expected, superseded);
            }
        }

        foreach (var key in superseded)
        {
            await store.MarkSupersededAsync(Store.AppStore, key, "s-new");
            await store.MarkSupersededAsync(Store.GooglePlay, key, "p-new");
        }

        // The same rows for another subject must never be returned.
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-bob") with { Subject = TestData.Bob });

        var grants = await store.ListActiveGrantsAsync(TestData.Alice, Now);

        Assert.Equal(expected.Order(StringComparer.Ordinal), grants.StoreGrants.Select(g => g.StoreKey).Order(StringComparer.Ordinal));
        Assert.All(grants.StoreGrants, g => Assert.True(g.GrantsAccess(Now)));
        Assert.InRange(expected.Count, 1, n - superseded.Count - 1);
    }

    [Fact]
    public async Task ListActiveGrants_manual_filter_agrees_with_IsActive_for_every_row()
    {
        var store = await CreateStoreAsync();
        DateTimeOffset[] starts = [Now.AddDays(-1), Now.AddSeconds(-1), Now, Now.AddSeconds(1)];
        DateTimeOffset?[] ends = [null, Now.AddSeconds(-1), Now, Now.AddSeconds(1), Now.AddDays(1)];
        var expected = new List<Guid>();
        foreach (var startsAt in starts)
        {
            foreach (var endsAt in ends)
            {
                foreach (var revoked in new[] { false, true })
                {
                    var grant = TestData.Manual() with { StartsAt = startsAt, EndsAt = endsAt };
                    await store.AddManualGrantAsync(grant);
                    await store.AddManualGrantAsync(grant with { Id = Guid.NewGuid(), Subject = TestData.Bob });
                    if (revoked)
                    {
                        Assert.True(await store.RevokeManualGrantAsync(grant.Id, TestData.T0, "admin-0001", null));
                        grant = grant with { RevokedAt = TestData.T0 };
                    }

                    if (grant.IsActive(Now))
                    {
                        expected.Add(grant.Id);
                    }
                }
            }
        }

        var grants = await store.ListActiveGrantsAsync(TestData.Alice, Now);

        Assert.Equal(expected.Order(), grants.ManualGrants.Select(g => g.Id).Order());
        Assert.Contains(grants.ManualGrants, g => g.EndsAt is null);
        Assert.Contains(grants.ManualGrants, g => g.EndsAt is not null);
    }

    [Fact]
    public async Task Parallel_revokes_succeed_once_and_keep_the_winner()
    {
        var store = await CreateStoreAsync();
        var grant = TestData.Manual();
        await store.AddManualGrantAsync(grant);

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            Task.Run(async () => (Actor: $"admin-{i:D4}", Revoked: await store.RevokeManualGrantAsync(grant.Id, TestData.T0.AddSeconds(i), $"admin-{i:D4}", $"reason {i}")))));

        var winner = Assert.Single(results, r => r.Revoked);
        var stored = Assert.Single(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
        Assert.Equal(winner.Actor, stored.RevokedBy);
        Assert.Equal($"reason {int.Parse(winner.Actor[6..], System.Globalization.CultureInfo.InvariantCulture)}", stored.RevokeReason);
    }

    [Fact]
    public async Task Parallel_supersedes_keep_one_value()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(TestData.Subscription());
        var newKeys = Enumerable.Range(0, 20).Select(i => $"1000000000001{i:D3}").ToList();

        await Task.WhenAll(newKeys.Select(k => Task.Run(() => store.MarkSupersededAsync(Store.AppStore, "1000000000000001", k))));
        var first = (await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.SupersededBy;
        await store.MarkSupersededAsync(Store.AppStore, "1000000000000001", "1000000000009999");

        Assert.Contains(first, newKeys);
        Assert.Equal(first, (await store.FindStoreGrantAsync(Store.AppStore, "1000000000000001"))!.SupersededBy);
    }

    [Fact]
    public async Task ListActiveGrants_loads_only_manual_grants_in_their_window()
    {
        var store = await CreateStoreAsync();
        var startsNow = TestData.Manual() with { StartsAt = Now };
        var endsLater = TestData.Manual() with { EndsAt = Now.AddMicroseconds(1) };
        await store.AddManualGrantAsync(startsNow);
        await store.AddManualGrantAsync(endsLater);
        await store.AddManualGrantAsync(TestData.Manual() with { StartsAt = Now.AddMicroseconds(1) });
        await store.AddManualGrantAsync(TestData.Manual() with { EndsAt = Now });
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = TestData.Bob });
        var revoked = TestData.Manual();
        await store.AddManualGrantAsync(revoked);
        Assert.True(await store.RevokeManualGrantAsync(revoked.Id, TestData.T0, "admin-0001", null));

        var grants = await store.ListActiveGrantsAsync(TestData.Alice, Now);

        Assert.Equal(
            new[] { startsNow.Id, endsLater.Id }.Order(),
            grants.ManualGrants.Select(g => g.Id).Order());
        Assert.Empty(grants.StoreGrants);
    }

    [Fact]
    public async Task ListStoreGrants_pages_the_whole_history_newest_first()
    {
        var store = await CreateStoreAsync();
        for (var i = 1; i <= 5; i++)
        {
            await store.ApplyStoreGrantAsync(TestData.Subscription($"s-{i}") with
            {
                SubscriptionStatus = i % 2 == 0 ? SubscriptionStatus.Expired : SubscriptionStatus.Active,
                ObservedAt = TestData.T0.AddMinutes(i),
            });
        }

        await store.ApplyStoreGrantAsync(TestData.Subscription("s-bob") with { Subject = TestData.Bob });

        var first = await store.ListStoreGrantsAsync(TestData.Alice, 0, 2);
        var rest = await store.ListStoreGrantsAsync(TestData.Alice, 2, 10);

        Assert.Equal(["s-5", "s-4"], first.Select(g => g.StoreKey));
        Assert.Equal(["s-3", "s-2", "s-1"], rest.Select(g => g.StoreKey));
        Assert.Empty(await store.ListStoreGrantsAsync(TestData.Alice, 5, 10));
    }

    [Fact]
    public async Task ListManualGrants_pages_the_whole_history_newest_first()
    {
        var store = await CreateStoreAsync();
        var grants = Enumerable.Range(1, 3).Select(i => TestData.Manual() with { GrantedAt = TestData.T0.AddMinutes(i) }).ToList();
        foreach (var grant in grants)
        {
            await store.AddManualGrantAsync(grant);
        }

        await store.RevokeManualGrantAsync(grants[0].Id, TestData.T0.AddHours(1), "admin-0001", "mistake");
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = TestData.Bob });

        var first = await store.ListManualGrantsAsync(TestData.Alice, 0, 2);
        var rest = await store.ListManualGrantsAsync(TestData.Alice, 2, 2);

        Assert.Equal([grants[2].Id, grants[1].Id], first.Select(g => g.Id));
        var oldest = Assert.Single(rest);
        Assert.Equal(grants[0].Id, oldest.Id);
        Assert.Equal(TestData.T0.AddHours(1), oldest.RevokedAt);
    }

    [Fact]
    public async Task Paging_rejects_bad_arguments()
    {
        var store = await CreateStoreAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListStoreGrantsAsync(TestData.Alice, -1, 10));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListStoreGrantsAsync(TestData.Alice, 0, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListManualGrantsAsync(TestData.Alice, -1, 10));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListManualGrantsAsync(TestData.Alice, 0, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ListStoreGrantsToRefreshAsync(Now, Now, 0));
    }

    [Fact]
    public async Task ListStoreGrantsToRefresh_returns_old_observations_of_ending_grants_oldest_first()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-late") with { ObservedAt = TestData.T0.AddMinutes(2), ExpiresAt = Now });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-early") with { ObservedAt = TestData.T0.AddMinutes(1), ExpiresAt = Now });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-bob") with { Subject = TestData.Bob, ObservedAt = TestData.T0.AddMinutes(3), ExpiresAt = Now });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-ends-later") with { ExpiresAt = Now.AddDays(10) });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-fresh") with { ObservedAt = Now, ExpiresAt = Now });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-superseded") with { ExpiresAt = Now });
        await store.MarkSupersededAsync(Store.AppStore, "s-superseded", "s-late");
        await store.ApplyStoreGrantAsync(TestData.Purchase("p-no-end"));

        var due = await store.ListStoreGrantsToRefreshAsync(Now.AddDays(1), Now, 10);
        var limited = await store.ListStoreGrantsToRefreshAsync(Now.AddDays(1), Now, 2);

        Assert.Equal(["s-early", "s-late", "s-bob"], due.Select(g => g.StoreKey));
        Assert.Equal(["s-early", "s-late"], limited.Select(g => g.StoreKey));
    }

    [Fact]
    public async Task Manual_grant_is_added_once_and_revoked_once()
    {
        var store = await CreateStoreAsync();
        var grant = TestData.Manual() with { EndsAt = TestData.T0.AddDays(7), Subject = new EntitlementSubject("customer", "c-0001") };
        await store.AddManualGrantAsync(grant);

        var first = await store.RevokeManualGrantAsync(grant.Id, TestData.T0.AddHours(1), "admin-0002", "ended early");
        var second = await store.RevokeManualGrantAsync(grant.Id, TestData.T0.AddHours(2), "admin-0003", null);
        var unknown = await store.RevokeManualGrantAsync(Guid.NewGuid(), TestData.T0, "admin-0002", null);

        Assert.True(first);
        Assert.False(second);
        Assert.False(unknown);
        var stored = Assert.Single(await store.ListManualGrantsAsync(grant.Subject, 0, 10));
        Assert.Equal(grant with { RevokedAt = TestData.T0.AddHours(1), RevokedBy = "admin-0002", RevokeReason = "ended early" }, stored);
    }

    [Fact]
    public async Task DeleteSubject_removes_only_that_subject()
    {
        var store = await CreateStoreAsync();
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-alice"));
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-bob") with { Subject = TestData.Bob });
        await store.AddManualGrantAsync(TestData.Manual());
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = TestData.Bob });

        await store.DeleteSubjectAsync(TestData.Alice);

        Assert.Null(await store.FindStoreGrantAsync(Store.AppStore, "s-alice"));
        Assert.Empty(await store.ListManualGrantsAsync(TestData.Alice, 0, 10));
        Assert.NotNull(await store.FindStoreGrantAsync(Store.AppStore, "s-bob"));
        Assert.Single(await store.ListManualGrantsAsync(TestData.Bob, 0, 10));
    }

    [Fact]
    public async Task Null_arguments_are_rejected()
    {
        var store = await CreateStoreAsync();

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.ApplyStoreGrantAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.AddManualGrantAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.ListActiveGrantsAsync(null!, Now));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.DeleteSubjectAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.FindStoreGrantAsync(Store.AppStore, null!));
    }

    [Fact]
    public async Task FindManualGrant_returns_the_grant_only_for_its_subject()
    {
        var store = await CreateStoreAsync();
        var grant = TestData.Manual();
        await store.AddManualGrantAsync(grant);
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = TestData.Bob });

        Assert.Equal(grant, await store.FindManualGrantAsync(TestData.Alice, grant.Id));
        Assert.Null(await store.FindManualGrantAsync(TestData.Bob, grant.Id));
        Assert.Null(await store.FindManualGrantAsync(new EntitlementSubject("team", TestData.Alice.Id), grant.Id));
        Assert.Null(await store.FindManualGrantAsync(TestData.Alice, Guid.NewGuid()));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.FindManualGrantAsync(null!, grant.Id));
    }

    [Fact]
    public async Task ListObservedProducts_returns_distinct_products_newest_first()
    {
        var store = await CreateStoreAsync();
        var queries = AdminQueries(store);
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-1"));
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-2") with { Subject = TestData.Bob, ObservedAt = TestData.T0.AddHours(2) });
        await store.MarkSupersededAsync(Store.AppStore, "s-2", "s-3");
        await store.ApplyStoreGrantAsync(TestData.Subscription("g-1") with
        {
            Store = Store.GooglePlay,
            Items =
            [
                new LineItem { ProductId = "premium", PlanId = "yearly" },
                new LineItem { ProductId = "premium", PlanId = "monthly", OfferId = "intro" },
            ],
            ObservedAt = TestData.T0.AddHours(1),
        });
        await store.ApplyStoreGrantAsync(TestData.Subscription("a-1") with { Items = [new LineItem { ProductId = "premium" }], ObservedAt = TestData.T0.AddHours(3) });
        await store.ApplyStoreGrantAsync(TestData.Purchase());

        var products = await queries.ListObservedProductsAsync(10);

        Assert.Equal(
            [
                new ObservedProduct(new ProductRef { Store = Store.AppStore, ProductId = "premium" }, TestData.T0.AddHours(3)),
                new ObservedProduct(new ProductRef { Store = Store.AppStore, ProductId = "premium_monthly" }, TestData.T0.AddHours(2)),
                new ObservedProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "monthly", OfferId = "intro" }, TestData.T0.AddHours(1)),
                new ObservedProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "yearly" }, TestData.T0.AddHours(1)),
                new ObservedProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "lifetime_unlock", PlanId = "buy" }, TestData.T0),
            ],
            products);
        Assert.Equal(products.Take(2), await queries.ListObservedProductsAsync(2));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queries.ListObservedProductsAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queries.ListObservedProductsAsync(1001));
        Assert.Single(await queries.ListObservedProductsAsync(1));
    }

    [Fact]
    public async Task CountManualGrantSubjects_counts_subjects_with_a_grant_that_has_not_ended()
    {
        var store = await CreateStoreAsync();
        var queries = AdminQueries(store);
        await store.AddManualGrantAsync(TestData.Manual());
        await store.AddManualGrantAsync(TestData.Manual() with { EndsAt = Now.AddDays(1) });
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = TestData.Bob, StartsAt = Now.AddDays(1) });
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = new EntitlementSubject("team", TestData.Alice.Id), EndsAt = Now.AddTicks(10) });
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = EntitlementSubject.User("user-0003"), RevokedAt = TestData.T0, RevokedBy = "admin-0002" });
        await store.AddManualGrantAsync(TestData.Manual() with { Subject = EntitlementSubject.User("user-0004"), EndsAt = Now });
        await store.AddManualGrantAsync(TestData.Manual("pro") with { Subject = EntitlementSubject.User("user-0005") });

        Assert.Equal(3, await queries.CountManualGrantSubjectsAsync("premium", Now));
        Assert.Equal(1, await queries.CountManualGrantSubjectsAsync("pro", Now));
        Assert.Equal(0, await queries.CountManualGrantSubjectsAsync("export", Now));
        await Assert.ThrowsAsync<ArgumentNullException>(() => queries.CountManualGrantSubjectsAsync(null!, Now));
    }

    [Fact]
    public async Task CountStoreGrantSubjects_counts_subjects_with_access_through_the_products()
    {
        var store = await CreateStoreAsync();
        var queries = AdminQueries(store);
        var googleMonthly = new LineItem { ProductId = "premium", PlanId = "monthly", OfferId = "intro" };
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-alice"));
        await store.ApplyStoreGrantAsync(TestData.Subscription("g-alice") with { Store = Store.GooglePlay, Items = [googleMonthly] });
        await store.ApplyStoreGrantAsync(TestData.Subscription("g-bob") with { Store = Store.GooglePlay, Subject = TestData.Bob, Items = [new LineItem { ProductId = "premium", PlanId = "yearly" }] });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-carol") with { Subject = EntitlementSubject.User("user-0003") });
        await store.MarkSupersededAsync(Store.AppStore, "s-carol", "s-carol-2");
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-dave") with { Subject = EntitlementSubject.User("user-0004"), ExpiresAt = Now });
        await store.ApplyStoreGrantAsync(TestData.Subscription("s-erin") with { Subject = EntitlementSubject.User("user-0005"), SubscriptionStatus = SubscriptionStatus.Refunded });
        await store.ApplyStoreGrantAsync(TestData.Subscription("g-frank") with { Store = Store.GooglePlay, Subject = EntitlementSubject.User("user-0006") });
        await store.ApplyStoreGrantAsync(TestData.Subscription("a-grace") with { Subject = EntitlementSubject.User("user-0007"), Items = [new LineItem { ProductId = "premium" }] });
        await store.ApplyStoreGrantAsync(TestData.Purchase());
        ProductRef appStoreMonthly = new() { Store = Store.AppStore, ProductId = "premium_monthly" };
        ProductRef googlePremium = new() { Store = Store.GooglePlay, ProductId = "premium" };

        Assert.Equal(2, await queries.CountStoreGrantSubjectsAsync([appStoreMonthly, googlePremium], Now));
        Assert.Equal(1, await queries.CountStoreGrantSubjectsAsync([appStoreMonthly], Now));
        Assert.Equal(1, await queries.CountStoreGrantSubjectsAsync([googlePremium with { PlanId = "monthly" }], Now));
        Assert.Equal(1, await queries.CountStoreGrantSubjectsAsync([googlePremium with { PlanId = "monthly", OfferId = "intro" }], Now));
        Assert.Equal(0, await queries.CountStoreGrantSubjectsAsync([googlePremium with { OfferId = "winback" }], Now));
        Assert.Equal(1, await queries.CountStoreGrantSubjectsAsync([new ProductRef { Store = Store.GooglePlay, ProductId = "lifetime_unlock" }], Now));
        Assert.Equal(0, await queries.CountStoreGrantSubjectsAsync([new ProductRef { Store = Store.Stripe, ProductId = "premium" }], Now));
        await Assert.ThrowsAsync<ArgumentException>(() => queries.CountStoreGrantSubjectsAsync([], Now));
        await Assert.ThrowsAsync<ArgumentNullException>(() => queries.CountStoreGrantSubjectsAsync(null!, Now));
        await Assert.ThrowsAsync<ArgumentNullException>(() => queries.CountStoreGrantSubjectsAsync([null!], Now));
    }

    private static IEntitlementAdminQueries AdminQueries(IEntitlementStore store) => Assert.IsAssignableFrom<IEntitlementAdminQueries>(store);

    private static async Task AddAsync(IEntitlementStore store, StoreGrant grant, bool isSuperseded, bool coreRule, HashSet<string> expected, List<string> superseded)
    {
        Assert.Equal(StoreGrantWriteResult.Inserted, await store.ApplyStoreGrantAsync(grant));
        if (isSuperseded)
        {
            superseded.Add(grant.StoreKey);
        }
        else if (coreRule)
        {
            expected.Add(grant.StoreKey);
        }

        Assert.Equal(coreRule && !isSuperseded, (grant with { SupersededBy = isSuperseded ? "new" : null }).GrantsAccess(Now));
    }

    private static void AssertSameGrant(StoreGrant expected, StoreGrant? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Items, actual.Items);
        Assert.Equal(expected with { Items = actual.Items }, actual);
    }
}
