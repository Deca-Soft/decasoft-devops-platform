# C# and SQL conventions (from Microsoft Learn)

Date: 2026-12-05 · Built by an Opus agent from Microsoft Learn only (Learn MCP), every rule with its link. "Not in Learn" = team choice. **Three reviews** (§7 adversarial; check of fixes in the last section); their corrections are folded into the body. Sebs's fixed decisions in [17](17-code-architecture.md) and [18](18-architecture-gaps.md) are taken as given; section 6 lists where Learn warns or differs.

Links are relative to `https://learn.microsoft.com/`.

## 1. SQL Server / Azure SQL schema design

| Rule | Why | Learn |
| --- | --- | --- |
| Table names from the `DbSet` name (EF default); singular/plural and casing are a team choice | No naming standard in Learn | ef/core/efcore-and-ef6/porting/port-behavior#code-first-table-naming-convention |
| Keep EF default constraint names `PK_`, `FK_<dep>_<principal>_<fk>`, `IX_`; override only with `HasName`/`HasConstraintName`/`HasDatabaseName` | Deterministic, by convention | ef/core/modeling/keys · ef/core/modeling/relationships/conventions#foreign-key-constraint-names · ef/core/modeling/indexes#index-naming-and-multiple-indexes |
| `UQ_`/`CK_` prefixes: team choice | Not in Learn | — |
| `UseNamedDefaultConstraints()` (EF 10) **before the first migration**, or `HasDefaultValue(…, "DF_…")` | Turning it on later renames every default | ef/core/modeling/generated-properties#default-value-constraint-name |
| Named schema (e.g. `audit`) where a permission boundary is needed; otherwise `dbo` | Schema permissions cover all objects in it | sql/relational-databases/security/authentication-access/ownership-and-user-schema-separation |
| Never use schemas named after built-in roles | Backward compatibility only | same page #built-in-schemas-for-backward-compatibility |
| `int` for whole numbers; `bigint` only beyond ~2.1 billion | Smallest type that always fits | sql/t-sql/data-types/int-bigint-smallint-and-tinyint-transact-sql |
| Clustered PK = single NOT NULL `int IDENTITY`, never updated | Narrow, unique, ever-increasing, immutable | sql/relational-databases/sql-server-index-design-guide#clustered-index-design-guidelines |
| `int` keys become IDENTITY by EF convention; don't configure by hand | Automatic value generation | ef/core/modeling/keys#value-generation |
| Every string has `HasMaxLength`; `(max)` only for genuinely large text | EF default is `nvarchar(max)`; `(max)` can't be an index key | ef/core/modeling/entity-properties#column-data-types · sql/t-sql/data-types/nchar-and-nvarchar-transact-sql#remarks |
| Keep `nvarchar`; `varchar` only for ASCII-only values (next row) or with a `_UTF8` collation on purpose | `varchar` is one code page otherwise | sql/relational-databases/collations/collation-and-unicode-support#utf-8-support |
| `IsUnicode(false)` + length for ASCII-only values (hashes, ASCII resource IDs) | Half the storage | ef/core/what-is-new/ef-core-6.0/whatsnew#unicodeattribute |
| `n` in `(n)varchar(n)` counts bytes or byte pairs, not characters | Size multi-byte data | collation page #utf-8-support |
| Never `datetime`; use `datetime2` or `datetimeoffset` | `datetime` is legacy and less precise | sql/t-sql/data-types/datetime-transact-sql |
| `datetimeoffset` columns and `DateTimeOffset` in C#, written as UTC from `TimeProvider.GetUtcNow()` (decided in 17); temporal period columns stay `datetime2` UTC (SQL-generated) | Learn: DateTimeOffset as the default type; work in UTC, convert only for display | dotnet/standard/datetime/choosing-between-datetime#the-datetimeoffset-structure · dotnet/core/extensions/timeprovider-testing#best-practices |
| `HasPrecision(p,s)` on every `decimal` | Model precision drives parameter rounding | ef/core/modeling/entity-properties#precision-and-scale |
| `bit` for booleans | Boolean type | sql/t-sql/data-types/data-types-transact-sql#data-type-categories |
| NOT NULL by default: nullable reference types on, `string?` only where null is valid | EF maps non-nullable to NOT NULL | ef/core/modeling/entity-properties#required-and-optional-properties |
| Keep EF's FK index convention | SQL Server doesn't index FKs by itself | sql/relational-databases/tables/primary-and-foreign-key-constraints#indexes-on-foreign-key-constraints · ef/core/modeling/relationships/conventions#indexes |
| Unique constraint or index for every business uniqueness rule (e.g. `(RequestId, Number)`) | Enforces the rule, helps the optimizer | index design guide #unique-index-design-guidelines |
| "One open change per stack" as a filtered unique index | Filters work on unique indexes, not on PK/UNIQUE constraints | sql/relational-databases/indexes/create-filtered-indexes#limitations · ef/core/modeling/indexes#index-filter |
| Filter predicates: simple comparisons, `IS [NOT] NULL`, no `LIKE` | Engine limit | sql/t-sql/statements/create-index-transact-sql#arguments |
| EF adds `IS NOT NULL` to unique indexes on nullable columns; `HasFilter(null)` removes it | Otherwise uniqueness behaves unexpectedly | ef/core/modeling/indexes#index-filter |
| Check constraints with `ToTable(t => t.HasCheckConstraint("CK_…", sql))` (e.g. `ApproverId <> RequesterId`) | Entity-level API is obsolete | ef/core/modeling/indexes#check-constraints |
| A NULL passes a CHECK; make checked columns NOT NULL | Otherwise bypassable | sql/relational-databases/tables/unique-constraints-and-check-constraints#check-constraints |
| No type conversions inside CHECK and filter expressions | Can make operations fail | same |
| Nonclustered key: equality columns, then inequality, then selectivity | Supports seeks | index design guide #general-index-design-guidelines |
| Returned-only columns in `INCLUDE` (`IncludeProperties`) | Small key, covering index | index design guide #use-included-columns-in-nonclustered-indexes · ef/core/modeling/indexes#included-columns |
| No speculative indexes; a few narrow ones on hot queries | Indexes slow writes | index design guide #index-basics |
| Never repeat the clustered key in a nonclustered index | Added automatically | index design guide #nonclustered-index-design-guidelines |
| App-managed `Version` is supported; `rowversion` is the whole-row alternative | Both documented | ef/core/saving/concurrency#application-managed-concurrency-tokens |
| Audit entries in **append-only** ledger tables | Updates and deletes blocked, even for DBAs | sql/relational-databases/security/ledger/ledger-append-only-ledger-tables |
| Ledger can't be reverted and existing tables can't be converted | Permanent design | sql/relational-databases/security/ledger/ledger-limits#ledger-table-considerations-and-limitations |
| Ledger: old data can't be deleted, no `TRUNCATE`, dropped tables are only renamed | Storage keeps growing | same |
| Ledger: only add **nullable** columns, never change types; no xml, sql_variant, UDT, FILESTREAM, vector | Not supported | ledger-limits#schema-changes-consideration |
| Ledger: automatic digest storage to immutable storage or Azure Confidential Ledger | Tampering only detectable with safe digests | ledger-overview#how-it-works |
| Ledger through EF: raw SQL in migrations, inserts covered by integration tests | No EF ledger API in Learn | not in Learn |
| Temporal tables (`IsTemporal()`) for queryable history on mutable tables. Only **updatable** ledger tables can also be temporal; create those with raw SQL (no EF ledger API) | EF creates, queries, restores plain temporal tables | ef/core/providers/sql-server/temporal-tables · ledger-updatable-ledger-tables |
| Choose database and catalog collation at `CREATE DATABASE`; Azure SQL can't change them later | Fixed for good | sql/relational-databases/collations/set-or-change-the-database-collation#limitations |
| No triggers; if one appears, `UseSqlOutputClause(false)` or `HasTrigger` | EF saves with `OUTPUT` | ef/core/providers/sql-server/misc#savechanges-triggers-and-the-output-clause |

## 2. Query and data access

| Rule | Why | Learn |
| --- | --- | --- |
| LINQ, or `FromSql`/`SqlQuery` with interpolation; never a built string into `*Raw` | SQL injection | ef/core/querying/sql-queries#passing-parameters |
| Raw SQL in migrations holds constants only | Same | dotnet/api/microsoft.entityframeworkcore.relationalqueryableextensions.fromsqlraw |
| Never change session SET options | Filtered indexes need the defaults | create-index-transact-sql#required-set-options-for-filtered-indexes |
| Read only needed columns through `Select` | Less data | ef/core/performance/efficient-querying#project-only-properties-you-need |
| Avoid N+1: no lazy loading, related data in the same projection | Round trips | efficient-querying#load-related-entities-eagerly-when-possible |
| Always limit result size (`Take` or paging) | Test data hides unbounded queries | efficient-querying#limit-the-resultset-size |
| Keyset for forward feeds and every background batch; OFFSET (`Skip/Take`) only for grids that need a start index (page jumps, virtualization), as in 17 | OFFSET scans skipped rows; keyset can't jump | ef/core/querying/pagination#keyset-pagination |
| Fully unique ordering (e.g. `CreatedAt`, then `Id`) | Pages can skip or repeat rows | ef/core/querying/pagination |
| Indexes that match the paging order | Efficient paging | pagination#indexes |
| Rely on Azure SQL's default RCSI; SNAPSHOT only for whole-transaction consistency | Readers don't block writers | azure/azure-sql/database/analyze-prevent-deadlocks#default-isolation-level-in-azure-sql-database |
| No REPEATABLE READ or SERIALIZABLE unless required | Blocking | sql/relational-databases/sql-server-transaction-locking-and-row-versioning-guide |
| One `SaveChanges` is one transaction; keep transactions short | Connection failures roll back long ones | azure/azure-sql/database/develop-overview#client-connections |
| `EnableRetryOnFailure` for Azure SQL | Transient faults | ef/core/miscellaneous/connection-resiliency |
| User transactions inside `Database.CreateExecutionStrategy().ExecuteAsync(...)` | Retry strategy throws otherwise | connection-resiliency#execution-strategies-and-transactions |
| Inserts: Learn's way is `verifySucceeded`, looking up a **client-created** value (`CreationKey uniqueidentifier`, unique index, or a transaction-tracking row), never the IDENTITY `Id`. DevopsApp gets the same guarantee without it (DOP-136): the whole operation runs again inside the execution strategy and first looks up its client-created key, or returns from a state it already reached (17 "Idempotency everywhere") | Retry can duplicate inserts with database-generated keys; critical for ledger rows (section 6) | connection-resiliency#transaction-commit-failure-and-the-idempotency-issue |
| Retries buffer whole result sets: keep them small | Memory | efficient-querying#buffering-and-streaming |
| Finite command timeout (30 s default) **and** `CancellationToken` | Both cap waiting | sql/connect/ado-net/execute-command#set-a-command-timeout |
| Default timeout in `UseAzureSql(cs, o => o.CommandTimeout(n).EnableRetryOnFailure())`; long operations `Database.SetCommandTimeout` | One default, explicit overrides | relationaldbcontextoptionsbuilder-2.commandtimeout |
| Connect timeout 30 s for Azure SQL | 15 s is short over the internet | azure-sql/database/develop-overview#client-connections |
| Identical connection strings, dispose fast, never `ClearAllPools` routinely | Pool per string; clearing forces logins | sql/connect/ado-net/sql-server-connection-pooling |
| Budget pool size across instances and hosts (100 per process default) | Azure SQL caps connections per tier | connection-pooling#use-cloud-hosted-pooling-patterns |
| Keep `Pool Blocking Period=Auto` | Prevents login storms | connection-pooling#handle-authentication-blocking-periods |
| Stable `AccessTokenCallback`/credential; never log tokens or full connection strings | Tokens are part of the pool key; leaks | sql/connect/ado-net/sql/application-security-scenarios-sql-server#access-tokens-and-connection-pooling |

## 3. Azure SQL security

| Rule | Why | Learn |
| --- | --- | --- |
| Microsoft Entra-only authentication | No SQL passwords | azure/azure-sql/database/secure-database#identity-and-access-management |
| Entra admin, preferably a group, per server | Central, auditable | azure/azure-sql/database/security-best-practice#authentication |
| App connects with a managed identity | No secrets | azure/azure-sql/database/azure-sql-passwordless-migration |
| Contained users `FROM EXTERNAL PROVIDER` | Database-scoped | azure/azure-sql/database/authentication-aad-configure#create-microsoft-entra-principals-in-sql |
| Runtime identity: read and write only; never `db_owner` or `db_ddladmin` | Least privilege | passwordless-migration#create-a-database-user-for-the-identity-and-assign-roles · secure-database#privileged-access |
| Separate deployment identity with schema rights | Runtime stays read/write | ef/core/managing-schemas/migrations/applying#choose-a-deployment-strategy |
| Ledger tables: INSERT and SELECT only for the writer | Append-only intent; derived from least privilege | not in Learn |
| Permissions through roles and Entra groups | Easier review | security-best-practice#authentication |
| Private Link **and** "Deny public network access" | A private endpoint alone doesn't block public access | azure/azure-sql/database/private-endpoint-overview#disable-public-access-to-your-logical-server |
| Never "Allow Azure services and resources" (team choice) | Lets in other customers' resources; Learn: "more permissive than what most customers want" | azure/azure-sql/database/network-access-controls-overview#allow-azure-services · azure/azure-sql/database/firewall-configure |
| TDE on (default); customer-managed key only if compliance needs it | Encryption at rest | azure/azure-sql/database/transparent-data-encryption-tde-overview |
| Server auditing to Log Analytics or immutable Storage | Records privileged activity | azure/well-architected/service-guides/azure-sql-database#security · azure/azure-sql/database/auditing-setup |
| Defender for SQL | Misconfiguration and anomalies | well-architected azure-sql-database#security |
| Always Encrypted only when DBAs must not see data (not on IDENTITY/rowversion; equality only) | Strong query limits | sql/relational-databases/security/encryption/always-encrypted-database-engine#limitations |
| Conditional Access and MFA for SQL administrators | Beyond passwords | secure-database#identity-and-access-management |

## 4. EF Core 10 with SQL Server

| Rule | Why | Learn |
| --- | --- | --- |
| `UseAzureSql(...)` for Azure SQL; expect native `json` columns (opt out with `UseCompatibilityLevel(160)`) | Targets Azure SQL features | ef/core/what-is-new/ef-core-10.0/whatsnew#azure-sql-and-sql-server |
| One `IEntityTypeConfiguration<T>` per entity, applied explicitly | Assembly scanning order is undefined, not trimming-safe | ef/core/modeling/#grouping-configuration |
| Value objects as **complex types**, not owned types; on EF 10 a value that needs a key or index is a scalar property instead (keys and indexes inside complex types arrive in EF 11) | Value semantics, works with `ExecuteUpdate` | ef/core/modeling/complex-types#complex-types-vs-owned-entity-types · ef/core/modeling/indexes#indexes-on-complex-type-properties |
| Complex types immutable (`record`, `readonly record struct`) | No shared mutation | complex-types#reference-and-value-types |
| Optional complex type needs a required property | Null vs all-null | complex-types#limitations |
| Value converters: set facets on the converted column | Otherwise `nvarchar(max)` | ef/core/modeling/value-conversions#column-facets-and-mapping-hints |
| Plain `int` IDs, no typed-ID wrappers (decided in 17); descriptive parameter names (`changeRequestId`) and named arguments | Learn: "Showing this pattern does not mean we recommend it" | ef/core/modeling/value-conversions#value-objects-as-keys |
| Migrations only in Persistence with a design-time factory | Tools need a host-free context | ef/core/cli/dbcontext-creation#from-a-design-time-factory |
| Deploy with a **bundle**, or an **idempotent script** when SQL needs review | No SDK needed; reviewable | migrations/applying#choose-a-deployment-strategy |
| No `MigrateAsync()` at startup in Azure | Elevated rights, no review | migrations/applying#apply-migrations-at-runtime |
| `dotnet ef migrations has-pending-model-changes` in CI | Catches model changes without a migration | ef/core/managing-schemas/migrations/managing#checking-for-pending-model-changes |
| Review every migration; keep a tested rollback script | A rename can become a drop | ef/core/managing-schemas/migrations/teams#review-and-gate-migration-scripts |
| Non-transactional operations (`suppressTransaction: true`) in their own migration | EF 10 wraps each migration in its own transaction (reverted EF 9's single transaction) | ef/core/managing-schemas/migrations/managing#customize-migration-code |
| `DbContext` Scoped; never shared across threads; await each call | Not thread-safe | ef/core/dbcontext-configuration/#avoiding-dbcontext-threading-issues |
| Blazor Server: one context per operation through the per-operation scope runner (17; no `IDbContextFactory`, so repositories and unit of work share one context) | Scoped lives as long as the circuit | aspnet/core/blazor/blazor-ef-core#database-access |
| DbContext pooling only if a benchmark shows a gain | Scoped services injected into the context resolve once | adddbcontextpool API page |
| `UseQueryTrackingBehavior(NoTracking)` default, `AsTracking()` on update loads | Faster reads | ef/core/querying/tracking#configuring-the-default-tracking-behavior |
| Entities inside a tracked projection are tracked | Confirms `GetForUpdate` design | tracking#tracking-and-custom-projections |
| No-tracking results have no identity resolution | Same row, several instances | tracking#identity-resolution |
| No lazy loading (no Proxies) | N+1 | ef/core/querying/related-data/lazy |
| Set the query-splitting mode explicitly (`UseQuerySplittingBehavior`); `SplitQuery` as global default only if measured, otherwise `AsSplitQuery()` per query with two or more sibling collections | EF warns when a multi-collection query has no mode; cartesian explosion; split parts not consistent outside a snapshot transaction | ef/core/querying/single-split-queries#enabling-split-queries-globally |
| Compiled models only if startup is measurably slow | Must be regenerated on every change | ef/core/performance/advanced-performance-topics#compiled-models |
| `EnableSensitiveDataLogging`/`EnableDetailedErrors` only in Development | Logs PII and parameters | blazor-ef-core#enable-sensitive-data-logging |
| No command logging in production | Slow, fills disks | ef/core/performance/performance-diagnosis |
| `ExecuteUpdate`/`ExecuteDelete` only for set-based changes outside aggregates | Skip the change tracker | ef/core/saving/execute-insert-update-delete#change-tracking |
| With `ExecuteUpdate`, put `Version == expected` in the `Where` and check rows affected | No concurrency token applied | execute-insert-update-delete#concurrency-control-and-rows-affected |
| Don't mix `ExecuteUpdate` and tracked changes on the same rows | `SaveChanges` overwrites | same #change-tracking |
| `Property(x => x.Version).IsConcurrencyToken()`, incremented in code | EF puts the original in the `WHERE` | ef/core/saving/concurrency#application-managed-concurrency-tokens |
| `DbUpdateConcurrencyException` → Conflict (`persistence.concurrency_conflict`, change tracker cleared), no automatic retry (team choice: approvals must see fresh data). One exception (DOP-44): `UserSessions.RevokeAllAsync` re-reads the user and retries, up to five attempts, because a sign-out only moves a stamp forward and needs no person's decision | Learn allows retry after re-querying for automated updates | ef/core/saving/concurrency#resolving-concurrency-conflicts |
| Interceptors: one stateless reused instance; singleton interceptors thread-safe | New instances rebuild EF's provider | ef/core/logging-events-diagnostics/interceptors#registering-interceptors |
| A SaveChanges interceptor is not the audit mechanism | Learn: "not intended to be a robust auditing solution" | interceptors#savechanges-interception |
| Compiled queries only for proven hot paths | Small gain | advanced-performance-topics#compiled-queries |

## 5. C# / .NET

| Rule | Why | Learn |
| --- | --- | --- |
| PascalCase types, members, constants; `I` prefix; camelCase parameters and locals | Standard | dotnet/csharp/fundamentals/coding-style/identifier-names#naming-conventions |
| `_camelCase` private fields, `s_` private static | Runtime team style | same |
| Naming in `.editorconfig` with `dotnet_diagnostic` severities | Enforced | dotnet/fundamentals/code-analysis/style-rules/naming-rules |
| `var` only when obvious; interpolation, raw strings, collection expressions, `required` | Language guidelines | dotnet/csharp/fundamentals/coding-style/coding-conventions#language-guidelines |
| `int` over unsigned; language keywords | Interop and readability | same |
| `<Nullable>enable</Nullable>` everywhere | Null safety; EF reads it | dotnet/csharp/advanced-topics/update-applications/nullable-migration-strategies |
| `required` members instead of `= null!` | Compile-time initialization | ef/core/miscellaneous/nullable-reference-types#non-nullable-properties-and-initialization |
| Never `async void` | Untracked, can crash | aspnet/core/fundamentals/best-practices |
| Never `.Result`/`.Wait()`, no `await Task.Run` in ASP.NET Core | Thread-pool starvation | best-practices#avoid-blocking-calls |
| Razor components: never `ConfigureAwait(false)`. Application and Persistence: optional (team choice); Learn recommends it for library code | Renderer context; ASP.NET Core has no request context | dotnet/standard/asynchronous-programming-patterns/executioncontext-synchronizationcontext · aspnet/core/blazor/components/rendering#statehaschanged |
| `CancellationToken` last and passed down (CA1068, CA2016) | Cancellation reaches SQL and HTTP | quality-rules/ca2016 · ca1068 |
| Report failures with exceptions | Design guideline | dotnet/standard/design-guidelines/exception-throwing |
| Not for normal control flow; Tester-Doer/Try for common outcomes | Performance and clarity | exception-throwing · exceptions-and-performance |
| Never throw `Exception`/`ApplicationException`/reserved types (CA2201) | Precise catching | using-standard-exception-types · ca2201 |
| Catch `Exception` only in top-level handlers | No swallowed bugs | using-standard-exception-types#exception-and-systemexception |
| Validate arguments before the first `await` | Immediate usage errors | dotnet/csharp/fundamentals/exceptions/creating-and-throwing-exceptions#exceptions-in-task-returning-methods |
| `[LoggerMessage]` source-generated logging (CA1848), PascalCase placeholders | No boxing | dotnet/core/extensions/logging/high-performance-logging · ca1848 |
| Logger category = class (`ILogger<T>`) | Filtering | dotnet/core/extensions/logging/overview |
| `AddOptionsWithValidateOnStart<T>().Bind(...)` with annotations or `[OptionsValidator]` | Fails at start | dotnet/core/extensions/options#options-validation · options-validation-generator |
| Cross-field option rules in `IValidateOptions<T>` | Thin `Program.cs` | aspnet/core/fundamentals/configuration/options |
| Scope validation in every environment | Captive dependencies | dotnet/core/extensions/dependency-injection/guidelines#recommendations |
| No service locator, no `BuildServiceProvider` during registration | Anti-patterns | same |
| DI factories fast and synchronous | Deadlocks | guidelines#example-anti-patterns |
| Singletons only for costly or global state; no transient `IDisposable` | Learn: avoid singletons for stateless services; transient disposables leak | guidelines#recommendations |
| Never dispose container-owned services | Container owns disposal | guidelines#disposal-of-services |
| Non-SDK HTTP: `IHttpClientFactory` typed clients, one per external service, injected into Scoped services; a Singleton uses a named client or `SocketsHttpHandler` with `PooledConnectionLifetime`. Azure SDK clients never through the factory: Singletons with their own retry | Sockets and DNS; SDK clients are thread-safe and share one `HttpClient` | dotnet/core/extensions/httpclient-factory#avoid-typed-clients-in-singleton-services · dotnet/azure/sdk/thread-safety#client-lifetime |
| Inject `TimeProvider`; `FakeTimeProvider` in tests | Testable time | dotnet/standard/datetime/timeprovider-overview |
| `AnalysisLevel` latest-recommended, or pinned (e.g. `10-recommended`) | Controlled warnings | dotnet/core/project-sdk/msbuild-props#analysislevel |
| `EnforceCodeStyleInBuild` with severities | Style on build | dotnet/fundamentals/code-analysis/overview#code-style-analysis |
| `TreatWarningsAsErrors` in every build from day one (18) | Quality gate | code-analysis/overview#treat-warnings-as-errors |
| Central package management, no `Version` in projects | One place | nuget/consume-packages/central-package-management |
| One package source or source mapping (NU1507) | Supply chain | same #nu1507 |
| Lock files plus `global.json` pinned (10.0.405) with `rollForward: disable`; `RestoreLockedMode`/`--locked-mode` in CI, which installs the exact SDK from `global.json` | A lock file alone doesn't isolate the graph from SDK changes | dotnet/core/install/upgrade#version-pinning · dotnet/core/tools/global-json |
| Blazor Server: per-operation scope through the runner (17), not `OwningComponentBase` (its scope lives as long as the component) | Circuit-long scoped services | aspnet/core/blazor/fundamentals/dependency-injection |
| Blazor Server: no disposable transients | Held for the circuit | same |
| Blazor Server: no user state in singletons | Leaks across circuits | aspnet/core/blazor/security/interactive-server-side-rendering#shared-state |
| Blazor Server: loading flag against concurrent operations | Overlapping DbContext use | blazor-ef-core#database-access |
| Blazor Server: page or virtualize lists, cap CPU-heavy work | Shared circuit resources | interactive-server-side-rendering#resource-exhaustion |
| Blazor Server: tune `CircuitOptions` and SignalR message limits | DoS protection | interactive-server-side-rendering#denial-of-service-dos-attacks |
| Blazor Server: `RevalidatingServerAuthenticationStateProvider` with a short interval (default 30 min) | Circuit user fixed until revalidation | aspnet/core/blazor/security/#server-side-blazor-authentication |
| Blazor Server: `CircuitHandler` copies the circuit user into a scoped service | Documented pattern | blazor/security/additional-scenarios#circuit-handler-to-capture-users-for-custom-services |
| Blazor Server: don't render sensitive data in the same batch as untrusted data | WebSocket compression leak risk | interactive-server-side-rendering#interactive-server-components-with-websocket-compression-enabled |
| Tests: MSTest on Microsoft.Testing.Platform (18); local-only tests carry `[TestCategory("LocalOnly")]`, CI runs `--filter "TestCategory!=LocalOnly"` | One mechanism for every test that needs a person or real credentials | dotnet/core/testing/unit-testing-mstest-writing-tests-organizing |
| Tests: second guard on each local-only class itself (MSTest 3.10+): `[CICondition(ConditionMode.Exclude)]`, or for the SQL and end-to-end classes the nightly pipeline runs, our `[CIOptInCondition(<variable>)]` (a `ConditionBaseAttribute`, DOP-50) | Skipped on any CI provider unless, for the opt-in, the run sets the variable to 1; condition attributes aren't inherited | dotnet/core/testing/unit-testing-mstest-writing-tests-controlling-execution#conditional-execution-attributes |

## 6. Conflicts and cautions (Learn vs docs 17 and 18)

| Item | What Learn says | Action |
| --- | --- | --- |
| **IDENTITY + `EnableRetryOnFailure`** | A dropped connection during commit can make a retry **insert a duplicate row** when keys are database-generated (connection-resiliency#transaction-commit-failure-and-the-idempotency-issue) | Keep IDENTITY (Sebs's decision); inserts as in §2 (`ExecuteInTransactionAsync` re-runs the operation, which first looks up its client-created key; no `verifySucceeded`, DOP-136); applied in 17 |
| Pagination in the 17 example | Fully unique ordering and limited result size (ef/core/querying/pagination) | Resolved in 17 (`CreatedAt`, then `Id`; `Take`; repository caps page size) |
| Ledger retention "one table per period" (18) | Old ledger data can't be deleted; dropping only renames (ledger-limits) | Rotation frees nothing; caution recorded in 18; retention still to decide |
| Ledger schema changes | Only nullable column adds (ledger-limits#schema-changes-consideration) | Design audit tables carefully up front |
| Singleton for stateless services (17) | Avoid singletons for services without their own state (DI guidelines) | Resolved in 17 (Singleton only for costly or shared state) |
| `IClock` (17) | Inject `TimeProvider` | Resolved in 17 (`TimeProvider`) |
| Blazor + EF | Learn's Blazor page uses `IDbContextFactory`; EF docs allow a scope per operation | Aligned; 17 uses the per-operation scope runner |
| DbContext pooling with scoped `ICurrentUser` | Scoped services injected into a pooled context resolve once | Pooling off |
| Concurrency token | The Razor Pages tutorial discourages `IsConcurrencyToken`; EF Core docs fully support it | Follow EF Core docs; `Version` stands |
| Exceptions for errors | Not for normal control flow | Validate before calling the entity, so throwing stays rare |
| Passwordless tutorials grant `db_ddladmin` | Least-privilege warning elsewhere | Runtime identity without `db_ddladmin` |
| Migrations at startup | "Can be acceptable" since EF 9, separate step preferred | Aligned with "never at start in Azure" |
| No other conflicts | int IDENTITY, DTO-free repositories, tracked projections, NoTracking, no lazy loading, no triggers, Entra-only, ledger audit | Match Learn or Learn is silent |

## 7. Corrections after the second (adversarial) review, 2026-12-05

Kept as history: since the third review every row below is folded into the body. Links relative to `https://learn.microsoft.com/`.

| # | Row | Correction | Learn |
| --- | --- | --- | --- |
| 1 | §6 IDENTITY + retries, §2 commit failures | Inserts run through `strategy.ExecuteInTransactionAsync(context, (c, ct) => c.SaveChangesAsync(false, ct), verifySucceeded: …)` then `ChangeTracker.AcceptAllChanges()`. `verifySucceeded` looks up a **client-created** value (a `CreationKey uniqueidentifier` with a unique index, or a transaction-tracking row), never the IDENTITY `Id`; a unique violation on `CreationKey` during a retry counts as success. The verifying context also has an execution strategy. Critical for ledger rows, which can never be deleted. **Superseded by DOP-136**: no `verifySucceeded`; the re-run operation finds its own key (§2, 17 "Idempotency everywhere") | ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue |
| 2 | §6 `IClock` and Singleton rows | Resolved in 17 (uses `TimeProvider`; Singleton only for costly or shared state) | — |
| 3 | §4 complex types | On EF 10, a value that needs a key or index is a scalar property (with a converter if needed), not a complex type; keys and indexes inside complex types arrive in EF 11 | ef/core/modeling/complex-types |
| 4 | §2 timeout with `UseSqlServer` vs §4 `UseAzureSql` | Use `UseAzureSql(cs, o => o.CommandTimeout(n).EnableRetryOnFailure())`; expect native `json` columns (opt out with `UseCompatibilityLevel(160)`) | ef/core/what-is-new/ef-core-10.0/whatsnew#azure-sql-and-sql-server |
| 5 | §5 ConfigureAwait | Razor components: never `ConfigureAwait(false)`. Application and Persistence: optional (team choice); Learn recommends it for library code | dotnet/standard/asynchronous-programming-patterns/executioncontext-synchronizationcontext |
| 6 | §4 split queries | Set an explicit global query-splitting mode (EF warns when unset); default to `SplitQuery` only if measured, otherwise `AsSplitQuery()` per query | ef/core/querying/single-split-queries |
| 7 | §5 lock files + rollForward | Cite dotnet/core/install/upgrade#version-pinning and dotnet/core/tools/global-json; use `RestoreLockedMode`/`--locked-mode` in CI, where the pipeline installs the exact SDK from global.json | — |
| 8 | §3 "Never Allow Azure services" | Team choice; Learn: "more permissive than what most customers want" | azure/azure-sql/database/network-access-controls-overview#allow-azure-services |
| 9 | §3 ledger INSERT and SELECT only | Not in Learn (derived from least privilege) | — |
| 10 | §4 non-transactional migrations | Cite ef/core/managing-schemas/migrations/managing#customize-migration-code (EF 10 reverted the EF 9 single-transaction behaviour) | — |
| 11 | §4 no automatic concurrency retry | Team choice (approvals must see fresh data); Learn allows retry after re-querying for automated updates | ef/core/saving/concurrency#resolving-concurrency-conflicts |
| 12 | §1 nvarchar vs `IsUnicode(false)` | `varchar` only for ASCII-only values or with a `_UTF8` collation | collation page #utf-8-support |
| 13 | §1 temporal + ledger | Only **updatable** ledger tables can also be temporal; create them with raw SQL (EF `IsTemporal()` can't set `LEDGER = ON`) | ledger-updatable-ledger-tables |

Missed guidance added:

- HybridCache in memory: invalidation doesn't reach other servers; short expirations or a single instance; no raw user input in cache keys, only internal IDs and closed-list values such as enums (aspnet/core/performance/caching/hybrid#cache-key-guidance). For 17's cached grid counts the key is the normalized filter (IDs, enum sort key); free-text filters are not cached.
- Blazor Server on App Service: WebSockets on and ARR affinity on; keep a `frame-ancestors` CSP of `'self'` or `'none'` (aspnet/core/blazor/host-and-deploy/server#azure-app-service).
- Azure SQL: minimum TLS 1.2, PIM for admins, vulnerability assessment, Azure Policy to enforce Entra-only; ledger digests in immutable storage can't use LRS accounts.
- Migration bundles: build and run with `ASPNETCORE_ENVIRONMENT=Production`; SQL scripts skip EF migration locking; never embed connection strings in bundles.
- EF 11 (future): SqlClient 7 needs `Microsoft.Data.SqlClient.Extensions.Azure` for managed identity.

## Third review (check of fixes), 2026-12-05

Spot-checked against Learn (MCP) and docs 17/18. Every §7 fix checks out against Learn, but none had been applied to the body (they were only listed in §7); now folded in.

| # | Item | Finding | Fix applied |
| --- | --- | --- | --- |
| 1 | §7 #1, #3–#13 | Correct per Learn, but the body rows still said the opposite or lacked the fix (e.g. §4 "split queries: set it globally", §5 "ConfigureAwait pointless", §1 "can combine with ledger") | Body rows rewritten; §7 marked as history |
| 2 | §7 #2, §6 `IClock`/Singleton/pagination rows | Still listed as open actions though 17 resolved them | Marked "Resolved in 17" |
| 3 | §1 dates | "datetime2 vs datetimeoffset is a team choice" contradicted 17 | `datetimeoffset` + UTC from `TimeProvider`; temporal periods stay `datetime2` |
| 4 | §4 typed-ID `.Value` row | Obsolete: 17 decided plain `int` IDs | Replaced with plain-int rule and Learn link |
| 5 | §5 `HttpClient` row | Didn't match 17: Azure SDK clients are Singletons outside the factory | Rewritten per 17 with SDK client-lifetime link |
| 6 | §4/§5 Blazor scope rows | Offered `IDbContextFactory`/`OwningComponentBase`; 17 uses the per-operation runner | Aligned to the runner |
| 7 | §2 keyset vs offset | "OFFSET only for page jumps" missed virtualization; 17 uses offset for grids | Aligned to 17 |
| 8 | Missed guidance, HybridCache keys | Learn: avoid raw user input in keys; 17 caches counts "keyed by the filter" | Key = normalized filter (IDs, enums); free text not cached |
| 9 | §4 `has-pending-model-changes` | Wrong anchor (migration-locking) | Cited managing#checking-for-pending-model-changes |
| 10 | §5 `TreatWarningsAsErrors` | "in CI" vs 18 "from day one" | Every build |
| 11 | Testing (18) | No test conventions in 20 | Two rows: `[TestCategory("LocalOnly")]` + CI filter, `[CICondition(ConditionMode.Exclude)]` per class (not inherited, verified) |
