# C# and SQL conventions (from Microsoft Learn)

Date: 2026-12-05 · Built by an Opus agent from Microsoft Learn only (Learn MCP), every rule with its link. "Not in Learn" = team choice. **One review only.** Sebs's fixed decisions in [17](17-code-architecture.md) are taken as given; section 6 lists where Learn warns or differs.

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
| Keep `nvarchar`; `varchar` only with a `_UTF8` collation on purpose | `varchar` is one code page otherwise | sql/relational-databases/collations/collation-and-unicode-support#utf-8-support |
| `IsUnicode(false)` + length for ASCII-only values (hashes, ASCII resource IDs) | Half the storage | ef/core/what-is-new/ef-core-6.0/whatsnew#unicodeattribute |
| `n` in `(n)varchar(n)` counts bytes or byte pairs, not characters | Size multi-byte data | collation page #utf-8-support |
| Never `datetime`; use `datetime2` or `datetimeoffset` | `datetime` is legacy and less precise | sql/t-sql/data-types/datetime-transact-sql |
| Store UTC; `datetime2` vs `datetimeoffset` is a team choice (`TimeProvider` returns `DateTimeOffset`) | `datetimeoffset` keeps the offset | dotnet/core/extensions/timeprovider-testing#best-practices · sql/connect/ado-net/sql/date-time-data |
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
| Temporal tables (`IsTemporal()`) optional for queryable history; can combine with ledger | EF creates, queries, restores | ef/core/providers/sql-server/temporal-tables · ledger-updatable-ledger-tables |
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
| Keyset pagination; OFFSET only for random page jumps | OFFSET scans skipped rows | ef/core/querying/pagination#keyset-pagination |
| Fully unique ordering (e.g. `CreatedAt`, then `Id`) | Pages can skip or repeat rows | ef/core/querying/pagination |
| Indexes that match the paging order | Efficient paging | pagination#indexes |
| Rely on Azure SQL's default RCSI; SNAPSHOT only for whole-transaction consistency | Readers don't block writers | azure/azure-sql/database/analyze-prevent-deadlocks#default-isolation-level-in-azure-sql-database |
| No REPEATABLE READ or SERIALIZABLE unless required | Blocking | sql/relational-databases/sql-server-transaction-locking-and-row-versioning-guide |
| One `SaveChanges` is one transaction; keep transactions short | Connection failures roll back long ones | azure/azure-sql/database/develop-overview#client-connections |
| `EnableRetryOnFailure` for Azure SQL | Transient faults | ef/core/miscellaneous/connection-resiliency |
| User transactions inside `Database.CreateExecutionStrategy().ExecuteAsync(...)` | Retry strategy throws otherwise | connection-resiliency#execution-strategies-and-transactions |
| Handle commit failures: `ExecuteInTransaction` with `verifySucceeded`, or a transaction-tracking row | Retry can duplicate inserts with database-generated keys (section 6) | connection-resiliency#transaction-commit-failure-and-the-idempotency-issue |
| Retries buffer whole result sets: keep them small | Memory | efficient-querying#buffering-and-streaming |
| Finite command timeout (30 s default) **and** `CancellationToken` | Both cap waiting | sql/connect/ado-net/execute-command#set-a-command-timeout |
| Default timeout in `UseSqlServer(o => o.CommandTimeout(n))`; long operations `Database.SetCommandTimeout` | One default, explicit overrides | relationaldbcontextoptionsbuilder-2.commandtimeout |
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
| Ledger tables: INSERT and SELECT only for the writer | Append-only intent | secure-database#privileged-access |
| Permissions through roles and Entra groups | Easier review | security-best-practice#authentication |
| Private Link **and** "Deny public network access" | A private endpoint alone doesn't block public access | azure/azure-sql/database/private-endpoint-overview#disable-public-access-to-your-logical-server |
| Never "Allow Azure services and resources" | Lets in other tenants' resources | azure/security/fundamentals/paas-applications-using-sql#restrict-access-based-on-ip-address |
| TDE on (default); customer-managed key only if compliance needs it | Encryption at rest | azure/azure-sql/database/transparent-data-encryption-tde-overview |
| Server auditing to Log Analytics or immutable Storage | Records privileged activity | azure/well-architected/service-guides/azure-sql-database#security · azure/azure-sql/database/auditing-setup |
| Defender for SQL | Misconfiguration and anomalies | well-architected azure-sql-database#security |
| Always Encrypted only when DBAs must not see data (not on IDENTITY/rowversion; equality only) | Strong query limits | sql/relational-databases/security/encryption/always-encrypted-database-engine#limitations |
| Conditional Access and MFA for SQL administrators | Beyond passwords | secure-database#identity-and-access-management |

## 4. EF Core 10 with SQL Server

| Rule | Why | Learn |
| --- | --- | --- |
| `UseAzureSql(...)` for Azure SQL | Targets Azure SQL features (native `json`) | ef/core/what-is-new/ef-core-10.0/whatsnew#azure-sql-and-sql-server |
| One `IEntityTypeConfiguration<T>` per entity, applied explicitly | Assembly scanning order is undefined, not trimming-safe | ef/core/modeling/#grouping-configuration |
| Value objects as **complex types**, not owned types | Value semantics, works with `ExecuteUpdate` | ef/core/modeling/complex-types#complex-types-vs-owned-entity-types |
| Complex types immutable (`record`, `readonly record struct`) | No shared mutation | complex-types#reference-and-value-types |
| Optional complex type needs a required property | Null vs all-null | complex-types#limitations |
| Value converters: set facets on the converted column | Otherwise `nvarchar(max)` | ef/core/modeling/value-conversions#column-facets-and-mapping-hints |
| Typed-ID `.Value`: fine in final `Select`, throws in `Where` | Project test, not documented | not in Learn |
| Migrations only in Persistence with a design-time factory | Tools need a host-free context | ef/core/cli/dbcontext-creation#from-a-design-time-factory |
| Deploy with a **bundle**, or an **idempotent script** when SQL needs review | No SDK needed; reviewable | migrations/applying#choose-a-deployment-strategy |
| No `MigrateAsync()` at startup in Azure | Elevated rights, no review | migrations/applying#apply-migrations-at-runtime |
| `dotnet ef migrations has-pending-model-changes` in CI | Catches model changes without a migration | migrations/applying#migration-locking |
| Review every migration; keep a tested rollback script | A rename can become a drop | ef/core/managing-schemas/migrations/teams#review-and-gate-migration-scripts |
| Non-transactional operations in their own migration | No half-applied migrations | ef/core/what-is-new/ef-core-9.0/whatsnew |
| `DbContext` Scoped; never shared across threads; await each call | Not thread-safe | ef/core/dbcontext-configuration/#avoiding-dbcontext-threading-issues |
| Blazor Server: one context per operation (factory or new scope) | Scoped lives as long as the circuit | aspnet/core/blazor/blazor-ef-core#database-access |
| DbContext pooling only if a benchmark shows a gain | Scoped services injected into the context resolve once | adddbcontextpool API page |
| `UseQueryTrackingBehavior(NoTracking)` default, `AsTracking()` on update loads | Faster reads | ef/core/querying/tracking#configuring-the-default-tracking-behavior |
| Entities inside a tracked projection are tracked | Confirms `GetForUpdate` design | tracking#tracking-and-custom-projections |
| No-tracking results have no identity resolution | Same row, several instances | tracking#identity-resolution |
| No lazy loading (no Proxies) | N+1 | ef/core/querying/related-data/lazy |
| `AsSplitQuery()` for two or more sibling collections; set it globally | Cartesian explosion; parts not consistent outside a snapshot transaction | ef/core/querying/single-split-queries |
| Compiled models only if startup is measurably slow | Must be regenerated on every change | ef/core/performance/advanced-performance-topics#compiled-models |
| `EnableSensitiveDataLogging`/`EnableDetailedErrors` only in Development | Logs PII and parameters | blazor-ef-core#enable-sensitive-data-logging |
| No command logging in production | Slow, fills disks | ef/core/performance/performance-diagnosis |
| `ExecuteUpdate`/`ExecuteDelete` only for set-based changes outside aggregates | Skip the change tracker | ef/core/saving/execute-insert-update-delete#change-tracking |
| With `ExecuteUpdate`, put `Version == expected` in the `Where` and check rows affected | No concurrency token applied | execute-insert-update-delete#concurrency-control-and-rows-affected |
| Don't mix `ExecuteUpdate` and tracked changes on the same rows | `SaveChanges` overwrites | same #change-tracking |
| `Property(x => x.Version).IsConcurrencyToken()`, incremented in code | EF puts the original in the `WHERE` | ef/core/saving/concurrency#application-managed-concurrency-tokens |
| `DbUpdateConcurrencyException` → Conflict, no automatic retry | Documented conflict signal | aspnet/core/data/ef-rp/concurrency#conflict-detection-in-ef-core |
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
| `ConfigureAwait(false)` pointless in app code; not in Razor components before UI work | Renderer context | consuming-the-task-based-asynchronous-pattern · aspnet/core/blazor/components/rendering#statehaschanged |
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
| `HttpClient` via `IHttpClientFactory` typed clients, never in singletons | Sockets and DNS | dotnet/fundamentals/networking/http/httpclient-guidelines · httpclient-factory |
| Inject `TimeProvider`; `FakeTimeProvider` in tests | Testable time | dotnet/standard/datetime/timeprovider-overview |
| `AnalysisLevel` latest-recommended, or pinned (e.g. `10-recommended`) | Controlled warnings | dotnet/core/project-sdk/msbuild-props#analysislevel |
| `EnforceCodeStyleInBuild` with severities | Style on build | dotnet/fundamentals/code-analysis/overview#code-style-analysis |
| `TreatWarningsAsErrors` in CI | Quality gate | code-analysis/overview#treat-warnings-as-errors |
| Central package management, no `Version` in projects | One place | nuget/consume-packages/central-package-management |
| One package source or source mapping (NU1507) | Supply chain | same #nu1507 |
| Lock files plus `global.json` `rollForward: disable` | Reproducible restore | nuget/consume-packages/package-references-in-project-files#locking-dependencies |
| Blazor Server: per-operation scope (`OwningComponentBase` or new scope) | Circuit-long scoped services | aspnet/core/blazor/fundamentals/dependency-injection |
| Blazor Server: no disposable transients | Held for the circuit | same |
| Blazor Server: no user state in singletons | Leaks across circuits | aspnet/core/blazor/security/interactive-server-side-rendering#shared-state |
| Blazor Server: loading flag against concurrent operations | Overlapping DbContext use | blazor-ef-core#database-access |
| Blazor Server: page or virtualize lists, cap CPU-heavy work | Shared circuit resources | interactive-server-side-rendering#resource-exhaustion |
| Blazor Server: tune `CircuitOptions` and SignalR message limits | DoS protection | interactive-server-side-rendering#denial-of-service-dos-attacks |
| Blazor Server: `RevalidatingServerAuthenticationStateProvider` with a short interval (default 30 min) | Circuit user fixed until revalidation | aspnet/core/blazor/security/#server-side-blazor-authentication |
| Blazor Server: `CircuitHandler` copies the circuit user into a scoped service | Documented pattern | blazor/security/additional-scenarios#circuit-handler-to-capture-users-for-custom-services |
| Blazor Server: don't render sensitive data in the same batch as untrusted data | WebSocket compression leak risk | interactive-server-side-rendering#interactive-server-components-with-websocket-compression-enabled |

## 6. Conflicts and cautions (Learn vs docs 17 and 18)

| Item | What Learn says | Action |
| --- | --- | --- |
| **IDENTITY + `EnableRetryOnFailure`** | A dropped connection during commit can make a retry **insert a duplicate row** when keys are database-generated (connection-resiliency#transaction-commit-failure-and-the-idempotency-issue) | Keep IDENTITY (Sebs's decision); inserts use `ExecuteInTransaction` with `verifySucceeded` or a transaction-tracking row |
| Pagination in the 17 example | Fully unique ordering and limited result size (ef/core/querying/pagination) | Order by `CreatedAt`, then `Id`; always `Take` |
| Ledger retention "one table per period" (18) | Old ledger data can't be deleted; dropping only renames (ledger-limits) | Rotation frees nothing; retention must be decided knowing data stays |
| Ledger schema changes | Only nullable column adds (ledger-limits#schema-changes-consideration) | Design audit tables carefully up front |
| Singleton for stateless services (17) | Avoid singletons for services without their own state (DI guidelines) | Singleton only for costly or shared state |
| `IClock` (17) | Inject `TimeProvider` | Replace `IClock` with `TimeProvider` |
| Blazor + EF | Learn's Blazor page uses `IDbContextFactory`; EF docs allow a scope per operation | Aligned; no change |
| DbContext pooling with scoped `ICurrentUser` | Scoped services injected into a pooled context resolve once | Pooling off |
| Concurrency token | The Razor Pages tutorial discourages `IsConcurrencyToken`; EF Core docs fully support it | Follow EF Core docs; `Version` stands |
| Exceptions for errors | Not for normal control flow | Validate before calling the entity, so throwing stays rare |
| Passwordless tutorials grant `db_ddladmin` | Least-privilege warning elsewhere | Runtime identity without `db_ddladmin` |
| Migrations at startup | "Can be acceptable" since EF 9, separate step preferred | Aligned with "never at start in Azure" |
| No other conflicts | int IDENTITY, DTO-free repositories, tracked projections, NoTracking, no lazy loading, no triggers, Entra-only, ledger audit | Match Learn or Learn is silent |

## 7. Corrections after the second (adversarial) review, 2026-12-05

These override the rows above where they differ. Links relative to `https://learn.microsoft.com/`.

| # | Row | Correction | Learn |
| --- | --- | --- | --- |
| 1 | §6 IDENTITY + retries, §2 commit failures | Inserts run through `strategy.ExecuteInTransactionAsync(context, (c, ct) => c.SaveChangesAsync(false, ct), verifySucceeded: …)` then `ChangeTracker.AcceptAllChanges()`. `verifySucceeded` looks up a **client-created** value (a `CreationKey uniqueidentifier` with a unique index, or a transaction-tracking row), never the IDENTITY `Id`; a unique violation on `CreationKey` during a retry counts as success. The verifying context also has an execution strategy. Critical for ledger rows, which can never be deleted | ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue |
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

- HybridCache in memory: invalidation doesn't reach other servers; short expirations or a single instance; never user input in cache keys (aspnet/core/performance/caching/hybrid).
- Blazor Server on App Service: WebSockets on and ARR affinity on; keep a `frame-ancestors` CSP of `'self'` or `'none'` (aspnet/core/blazor/host-and-deploy/server#azure-app-service).
- Azure SQL: minimum TLS 1.2, PIM for admins, vulnerability assessment, Azure Policy to enforce Entra-only; ledger digests in immutable storage can't use LRS accounts.
- Migration bundles: build and run with `ASPNETCORE_ENVIRONMENT=Production`; SQL scripts skip EF migration locking; never embed connection strings in bundles.
- EF 11 (future): SqlClient 7 needs `Microsoft.Data.SqlClient.Extensions.Azure` for managed identity.
