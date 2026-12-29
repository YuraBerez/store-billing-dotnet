using Microsoft.Extensions.Logging;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.Tests.Service;

public class ManualGrantServiceTests
{
    [Fact]
    public async Task GrantAsync_stores_an_active_grant_from_now()
    {
        var harness = new ServiceHarness();
        var now = harness.Clock.GetUtcNow();

        var grant = await harness.Service.GrantAsync(new ManualGrantRequest(TestData.Alice, "pro", "beta tester", "admin-0001"));

        Assert.NotEqual(Guid.Empty, grant.Id);
#if NET9_0_OR_GREATER
        Assert.Equal(7, grant.Id.Version);
#endif
        Assert.Equal(TestData.Alice, grant.Subject);
        Assert.Equal("pro", grant.EntitlementKey);
        Assert.Equal(now, grant.StartsAt);
        Assert.Null(grant.EndsAt);
        Assert.Equal("beta tester", grant.Reason);
        Assert.Equal("admin-0001", grant.GrantedBy);
        Assert.Equal(now, grant.GrantedAt);
        Assert.Null(grant.RevokedAt);
        Assert.Equal(grant, Assert.Single(await harness.Store.ListManualGrantsAsync(TestData.Alice, 0, 10)));
        Assert.True(await harness.Service.HasFeatureAsync(TestData.Alice, "export"));
    }

    [Fact]
    public async Task GrantAsync_keeps_a_future_window()
    {
        var harness = new ServiceHarness();
        var now = harness.Clock.GetUtcNow();

        var grant = await harness.Service.GrantAsync(new ManualGrantRequest(TestData.Alice, "pro", "promo", "admin-0001")
        {
            StartsAt = now.AddDays(1),
            EndsAt = now.AddDays(8),
        });

        Assert.Equal(now.AddDays(1), grant.StartsAt);
        Assert.Equal(now.AddDays(8), grant.EndsAt);
        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Alice, "pro"));
        Assert.True(await harness.Service.HasEntitlementAsync(TestData.Alice, "pro", now.AddDays(1)));
        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Alice, "pro", now.AddDays(8)));
    }

    public static TheoryData<ManualGrantRequest> BadRequests()
    {
        var good = new ManualGrantRequest(TestData.Alice, "pro", "promo", "admin-0001");
        return
        [
            good with { Reason = "" },
            good with { Reason = "  " },
            good with { Reason = new string('r', ManualGrantRequest.MaxReasonLength + 1) },
            good with { GrantedBy = "" },
            good with { EntitlementKey = "Pro" },
            good with { EntitlementKey = "" },
            good with { EntitlementKey = "not_in_catalog" },
            good with { Subject = null! },
            good with { Subject = new EntitlementSubject("user", "") },
            good with { Subject = new EntitlementSubject(" ", "user-0001") },
            good with { StartsAt = TestData.T0, EndsAt = TestData.T0 },
            good with { StartsAt = TestData.T0, EndsAt = TestData.T0.AddTicks(-1) },
            good with { EndsAt = TestData.T0 },
        ];
    }

    [Theory]
    [MemberData(nameof(BadRequests))]
    public async Task GrantAsync_rejects_a_bad_request(ManualGrantRequest request)
    {
        var harness = new ServiceHarness();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.GrantAsync(request));

        Assert.Empty(await harness.Store.ListManualGrantsAsync(TestData.Alice, 0, 10));
    }

    [Fact]
    public async Task GrantAsync_accepts_a_reason_of_the_maximum_length()
    {
        var harness = new ServiceHarness();

        var grant = await harness.Service.GrantAsync(new ManualGrantRequest(TestData.Alice, "pro", new string('r', ManualGrantRequest.MaxReasonLength), "admin-0001"));

        Assert.Equal(500, ManualGrantRequest.MaxReasonLength);
        Assert.Equal(ManualGrantRequest.MaxReasonLength, grant.Reason.Length);
        await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Service.GrantAsync(null!));
    }

    // These two tests cover the deprecated Guid overload (ADR-0012). It keeps its behavior until 2.0.
#pragma warning disable CS0618
    [Fact]
    public async Task RevokeGrantAsync_ends_access_at_once_and_only_once()
    {
        var harness = new ServiceHarness();
        var grant = await harness.Service.GrantAsync(new ManualGrantRequest(TestData.Alice, "pro", "promo", "admin-0001"));
        harness.Clock.Advance(TimeSpan.FromMinutes(5));

        var first = await harness.Service.RevokeGrantAsync(grant.Id, "admin-0002", "abuse");
        var second = await harness.Service.RevokeGrantAsync(grant.Id, "admin-0002");

        Assert.True(first);
        Assert.False(second);
        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Alice, "pro"));
        var stored = Assert.Single(await harness.Store.ListManualGrantsAsync(TestData.Alice, 0, 10));
        Assert.Equal(harness.Clock.GetUtcNow(), stored.RevokedAt);
        Assert.Equal("admin-0002", stored.RevokedBy);
        Assert.Equal("abuse", stored.RevokeReason);
    }

    [Fact]
    public async Task RevokeGrantAsync_returns_false_for_an_unknown_grant_and_checks_its_arguments()
    {
        var harness = new ServiceHarness();

        Assert.False(await harness.Service.RevokeGrantAsync(Guid.NewGuid(), "admin-0001"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.RevokeGrantAsync(Guid.NewGuid(), " "));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.RevokeGrantAsync(Guid.NewGuid(), "admin-0001", new string('r', ManualGrantRequest.MaxReasonLength + 1)));
    }

#pragma warning restore CS0618

    [Fact]
    public async Task RevokeGrantAsync_for_a_subject_revokes_only_a_grant_of_that_subject()
    {
        var harness = new ServiceHarness();
        var grant = await harness.Service.GrantAsync(new ManualGrantRequest(TestData.Alice, "pro", "promo", "admin-0001"));

        var otherSubject = await harness.Service.RevokeGrantAsync(TestData.Bob, grant.Id, "admin-0002", "wrong user");

        Assert.False(otherSubject);
        Assert.Equal(grant, Assert.Single(await harness.Store.ListManualGrantsAsync(TestData.Alice, 0, 10)));
        Assert.DoesNotContain(harness.Logs.Entries, e => e.EventId.Id == 6007);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        var first = await harness.Service.RevokeGrantAsync(TestData.Alice, grant.Id, "admin-0002", "abuse");
        var second = await harness.Service.RevokeGrantAsync(TestData.Alice, grant.Id, "admin-0002");

        Assert.True(first);
        Assert.False(second);
        Assert.False(await harness.Service.HasEntitlementAsync(TestData.Alice, "pro"));
        var stored = Assert.Single(await harness.Store.ListManualGrantsAsync(TestData.Alice, 0, 10));
        Assert.Equal(grant with { RevokedAt = harness.Clock.GetUtcNow(), RevokedBy = "admin-0002", RevokeReason = "abuse" }, stored);
        Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6007);
    }

    [Fact]
    public async Task RevokeGrantAsync_for_a_subject_returns_false_for_an_unknown_grant_and_checks_its_arguments()
    {
        var harness = new ServiceHarness();
        var tooLong = new string('r', ManualGrantRequest.MaxReasonLength + 1);

        Assert.False(await harness.Service.RevokeGrantAsync(TestData.Alice, Guid.NewGuid(), "admin-0001"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.RevokeGrantAsync(null!, Guid.NewGuid(), "admin-0001"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.RevokeGrantAsync(new EntitlementSubject("user", " "), Guid.NewGuid(), "admin-0001"));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.RevokeGrantAsync(TestData.Alice, Guid.NewGuid(), " "));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => harness.Service.RevokeGrantAsync(TestData.Alice, Guid.NewGuid(), "admin-0001", tooLong));
    }

    [Fact]
    public async Task Grant_and_revoke_are_logged_without_the_subject()
    {
        var harness = new ServiceHarness();

        var grant = await harness.Service.GrantAsync(new ManualGrantRequest(TestData.Alice, "pro", "promo", "admin-0001"));
        await harness.Service.RevokeGrantAsync(TestData.Alice, grant.Id, "admin-0002");

        var created = Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6006);
        var revoked = Assert.Single(harness.Logs.Entries, e => e.EventId.Id == 6007);
        Assert.Equal(LogLevel.Information, created.Level);
        Assert.Equal(LogLevel.Information, revoked.Level);
        Assert.Contains(grant.Id.ToString(), created.Message, StringComparison.Ordinal);
        Assert.All(harness.Logs.Entries, e => Assert.DoesNotContain(TestData.Alice.Id, e.Message, StringComparison.Ordinal));
    }
}
