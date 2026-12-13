using StoreBilling.Entitlements.EntityFrameworkCore.Tests;

namespace StoreBilling.Entitlements.EntityFrameworkCore.PostgreSql.Tests;

// The shared suites (tests/StoreBilling.Entitlements.EntityFrameworkCore.Shared) on PostgreSQL.
[Collection(PostgresTests.Name)]
public class PostgreSqlStoreTests(PostgresFixture db) : StoreSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlParallelTransactionTests(PostgresFixture db) : ParallelTransactionSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlCatalogStoreTests(PostgresFixture db) : CatalogStoreSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlDependencyInjectionTests(PostgresFixture db) : DependencyInjectionSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlStoreContractTests(PostgresFixture db) : StoreContractSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlCatalogStoreContractTests(PostgresFixture db) : CatalogStoreContractSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlLinkedGrantSubjectTests(PostgresFixture db) : LinkedGrantSubjectSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlSubscriptionEventContractTests(PostgresFixture db) : SubscriptionEventContractSuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlSubscriptionHistoryTests(PostgresFixture db) : SubscriptionHistorySuite(db);

[Collection(PostgresTests.Name)]
public class PostgreSqlSubscriptionStatisticsContractTests(PostgresFixture db) : SubscriptionStatisticsContractSuite(db);
