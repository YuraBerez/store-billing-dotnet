using StoreBilling.Entitlements.EntityFrameworkCore.Tests;

namespace StoreBilling.Entitlements.EntityFrameworkCore.Sqlite.Tests;

// The shared suites (tests/StoreBilling.Entitlements.EntityFrameworkCore.Shared) on SQLite.
[Collection(SqliteTests.Name)]
public class SqliteStoreTests(SqliteFixture db) : StoreSuite(db);

[Collection(SqliteTests.Name)]
public class SqliteCatalogStoreTests(SqliteFixture db) : CatalogStoreSuite(db);

[Collection(SqliteTests.Name)]
public class SqliteDependencyInjectionTests(SqliteFixture db) : DependencyInjectionSuite(db);

[Collection(SqliteTests.Name)]
public class SqliteStoreContractTests(SqliteFixture db) : StoreContractSuite(db);

[Collection(SqliteTests.Name)]
public class SqliteCatalogStoreContractTests(SqliteFixture db) : CatalogStoreContractSuite(db);

[Collection(SqliteTests.Name)]
public class SqliteLinkedGrantSubjectTests(SqliteFixture db) : LinkedGrantSubjectSuite(db);
