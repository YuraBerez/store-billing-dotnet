using StoreBilling.Entitlements.EntityFrameworkCore.Tests;

namespace StoreBilling.Entitlements.EntityFrameworkCore.SqlServer.Tests;

// The shared suites (tests/StoreBilling.Entitlements.EntityFrameworkCore.Shared) on SQL Server.
[Collection(SqlServerTests.Name)]
public class SqlServerStoreTests(SqlServerFixture db) : StoreSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerParallelTransactionTests(SqlServerFixture db) : ParallelTransactionSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerCatalogStoreTests(SqlServerFixture db) : CatalogStoreSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerDependencyInjectionTests(SqlServerFixture db) : DependencyInjectionSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerStoreContractTests(SqlServerFixture db) : StoreContractSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerCatalogStoreContractTests(SqlServerFixture db) : CatalogStoreContractSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerLinkedGrantSubjectTests(SqlServerFixture db) : LinkedGrantSubjectSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerSubscriptionEventContractTests(SqlServerFixture db) : SubscriptionEventContractSuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerSubscriptionHistoryTests(SqlServerFixture db) : SubscriptionHistorySuite(db);

[Collection(SqlServerTests.Name)]
public class SqlServerSubscriptionStatisticsContractTests(SqlServerFixture db) : SubscriptionStatisticsContractSuite(db);
