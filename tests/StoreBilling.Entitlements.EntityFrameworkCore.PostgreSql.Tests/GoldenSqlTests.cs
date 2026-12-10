using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using StoreBilling.Entitlements.EntityFrameworkCore.Tests.Infrastructure;
using StoreBilling.Entitlements.Tests.Fakes;

namespace StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql.Tests;

/// <summary>
/// The PostgreSQL SQL must stay the SQL of version 0.3.0, character for character: a host that
/// updates the package gets the same statements. The literals are the commands of 0.3.0 for the test model.
/// </summary>
[Collection(PostgresTests.Name)]
public class GoldenSqlTests(PostgresFixture db)
{
    private const string Upsert = "INSERT INTO billing.sb_store_grants AS g (id, account_token, environment, expires_at, grace_period_ends_at, items, kind, linked_store_key, observed_at, purchase_state, store, store_key, subject_id, subject_type, subscription_status, superseded_by, updated_at) VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13, @p14, @p15, @p16) ON CONFLICT (store, store_key) DO UPDATE SET account_token = EXCLUDED.account_token, environment = EXCLUDED.environment, expires_at = EXCLUDED.expires_at, grace_period_ends_at = EXCLUDED.grace_period_ends_at, items = EXCLUDED.items, kind = EXCLUDED.kind, linked_store_key = EXCLUDED.linked_store_key, observed_at = EXCLUDED.observed_at, purchase_state = EXCLUDED.purchase_state, subscription_status = EXCLUDED.subscription_status, updated_at = EXCLUDED.updated_at WHERE g.subject_type = EXCLUDED.subject_type AND g.subject_id = EXCLUDED.subject_id AND g.observed_at < EXCLUDED.observed_at RETURNING (g.xmax = 0) AS \"Value\"";
    private const string InsertManual = "INSERT INTO billing.sb_manual_grants (id, ends_at, entitlement_key, granted_at, granted_by, reason, revoke_reason, revoked_at, revoked_by, starts_at, subject_id, subject_type) VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11) ON CONFLICT (id) DO NOTHING";
    private const string DeleteSubject = "WITH m AS (DELETE FROM billing.sb_manual_grants WHERE subject_type = @p0 AND subject_id = @p1) DELETE FROM billing.sb_store_grants WHERE subject_type = @p0 AND subject_id = @p1";
    private const string InsertCatalog = "INSERT INTO billing.sb_catalog (id, definition, version) VALUES (@p0, @p1, @p2) ON CONFLICT (id) DO NOTHING";
    private const string ObservedProducts = "SELECT g.store AS \"Store\", (i.item ->> 'productId') AS \"ProductId\", (i.item ->> 'planId') AS \"PlanId\", (i.item ->> 'offerId') AS \"OfferId\", max(g.observed_at) AS \"LastObservedAt\" FROM billing.sb_store_grants AS g CROSS JOIN LATERAL jsonb_array_elements(g.items::jsonb) AS i(item) GROUP BY g.store, (i.item ->> 'productId'), (i.item ->> 'planId'), (i.item ->> 'offerId') ORDER BY max(g.observed_at) DESC, g.store COLLATE \"C\" NULLS FIRST, (i.item ->> 'productId') COLLATE \"C\" NULLS FIRST, (i.item ->> 'planId') COLLATE \"C\" NULLS FIRST, (i.item ->> 'offerId') COLLATE \"C\" NULLS FIRST LIMIT @p0";
    private const string StoreGrantsWithProducts = "SELECT * FROM billing.sb_store_grants AS g WHERE EXISTS (SELECT 1 FROM jsonb_array_elements(g.items::jsonb) AS i(item) WHERE (g.store = @p0 AND (i.item ->> 'productId') = @p1 AND (i.item ->> 'planId') = @p2))";

    [Fact]
    public async Task The_statements_are_the_ones_of_version_0_3_0()
    {
        var database = await db.CreateDatabaseAsync();
        var commands = new CommandLog();
        var options = new DbContextOptionsBuilder<TestDbContext>(database.Options).AddInterceptors(commands).Options;
        await using var context = new TestDbContext(options);
        var store = new PostgreSqlEntitlementStore(context);

        await store.UpsertStoreGrantAsync(TestData.Subscription());
        await store.AddManualGrantAsync(TestData.Manual());
        await store.DeleteSubjectAsync(TestData.Bob);
        await new PostgreSqlEntitlementCatalogStore(context, TestData.Catalog()).GetCatalogAsync();
        await store.ListObservedProductsAsync(10);
        await store.CountStoreGrantSubjectsAsync([new ProductRef { Store = Store.AppStore, ProductId = "premium", PlanId = "monthly" }], TestData.T0);

        var texts = commands.Texts.Select(t => t.Trim()).ToList();
        Assert.Contains(Upsert, texts);
        Assert.Contains(InsertManual, texts);
        Assert.Contains(DeleteSubject, texts);
        Assert.Contains(InsertCatalog, texts);
        Assert.Contains(ObservedProducts, texts);
        Assert.Contains(commands.Texts, t => t.Contains(StoreGrantsWithProducts, StringComparison.Ordinal));
    }

    private sealed class CommandLog : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
