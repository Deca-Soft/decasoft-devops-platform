# Code architecture

Date: 2026-12-05 · Agreed with Sebs in chat. Based on an earlier internal platform ([15](15-ideas-from-agentic-platform.md)) with one deliberate difference: repositories never know DTOs.

## Style

Clean Architecture (ports and adapters) in a modular monolith with **several hosts**, because each host holds different Azure permissions. SOLID throughout. Call path: Controller/Page → Application Service → Repository/Port. **No MediatR, no CQRS dispatch, no AutoMapper, no microservices, no full event sourcing.**

## Projects and what each may know

| Project | Knows | References |
| --- | --- | --- |
| `Domain` | Entities, value objects, enums, domain errors, **repository interfaces and `IUnitOfWork`** | nothing |
| `Application` | Services (one per use case), **DTOs**, mappers entity ↔ DTO, ports (Azure, Claude, audit, clock), validation | Domain |
| `Infrastructure.Persistence` | EF Core, configurations, migrations, repositories. **Entities only** | **Domain only** |
| `Infrastructure.Azure`, `Infrastructure.Claude` | Adapters for the Application ports | Application |
| `Web` (Blazor) | **ViewModels**, mappers DTO ↔ ViewModel | Application |
| Hosts | Web, Agents (no Azure credentials), SettingsReader (redacting component), Executor (later) | composition only |

Because Persistence references only Domain, a repository **cannot** use a DTO or a ViewModel: the compiler enforces it. Each conversion happens at one border:

```
Web (ViewModel) ⇄ Application (DTO) ⇄ Domain (Entity) ⇄ Persistence (tables)
```

## Repositories and services

- One repository per aggregate, not per table. Signatures use Domain types only. No `IQueryable` leaves Persistence.
- **Reads use projections passed in by the service** (Sebs, 2026-12-05): the repository method is generic over the result and takes an `Expression<Func<Entity, TResult>>`; it runs `AsNoTracking().Where(...).Select(selector)`. The repository never names a DTO; EF turns the projection into a `SELECT` of only those columns.
- **The filter belongs to the repository, the shape to the service.** Who may see what is never left to whoever writes the `Select`.
- **Writes also use projections** (Sebs, 2026-12-05): `GetForUpdateAsync<TResult>` runs `AsTracking().Where(...).Select(selector)`. A projection that returns **the entity itself** is tracked by EF (tested with EF Core 10), so the service gets the entity to change plus any value the rule needs (for example the latest version's hash) in **one query, without `Include`**.
- `Include` (or projecting the full child list, which is equivalent) only when the rule needs the **whole** collection.
- **Never return single children of a tracked collection** (for example only the latest version): EF fills the navigation with what it loaded, and the aggregate then believes it has 1 version when it has 3 (tested).
- **Concurrency (corrected after review, proven locally):** a `RowVersion` only checks the root row, and adding a child row does not change it, so a plain RowVersion let an approval of a stale version save. Every aggregate has an app-managed `int Version` concurrency token, and **every aggregate method, including `AddVersion`, increments it**, so the root UPDATE always carries the token. Commands carry `ExpectedVersion`; the entity compares it. The executor re-checks that the approved bundle hash equals the bundle it runs. Integration test: a concurrent `AddVersion` makes Approve fail.
- Entity methods never read collections that may not be loaded (a tracked projection without `Include` leaves them empty); the facts they need come as parameters or as counters on the root.
- Read methods reject any selector whose **result type** is, or contains (anonymous wrappers and collections included), the aggregate or a child entity type (type check plus unit test): an untracked entity from a read loses every change silently. Touching navigations inside the expression (like `r.Versions.Count`) is fine.
- Aggregates reference each other by ID; reading another aggregate is a separate repository call.
- `NoTracking` is the `DbContext` default; `AsTracking()` only in `GetForUpdate*` loads. **No lazy loading** (no `EntityFrameworkCore.Proxies`). No `Include` on reads.
- Projections contain only property access and constructors (never `ToDto()` or other methods). In EF Core 10 (tested): enum `ToString()` translates to a SQL `CASE`; `.Value` on a typed ID is fine in the final `Select` but throws in `Where`/`OrderBy`, so compare typed IDs directly there. Each projection has a test against a real SQL database to prove it translates.
- The `DbContext` maps the Domain entities directly (no separate persistence models).
- Repositories never save; the Application service owns the unit of work.
- Domain rules live in the entities (`request.Approve(...)`), not in services.
- Mappers are explicit (`ToDto()`, `ToViewModel()`) where a projection doesn't apply, tested, one per border.

```csharp
// Domain: generic over the result, never names a DTO
public interface IChangeRequestRepository
{
    Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken ct);
    Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, int pageSize, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken ct);
    Task<TResult?> GetForUpdateAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken ct);
    void Add(ChangeRequest request);
}

// Infrastructure.Persistence
internal sealed class ChangeRequestRepository(PlatformDbContext db) : IChangeRequestRepository
{
    public async Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, int pageSize,
        Expression<Func<ChangeRequest, TResult>> selector, CancellationToken ct) =>
        await db.ChangeRequests.AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)   // fully unique order (Learn: pagination)
            .Take(pageSize)                                                     // always limit the result
            .Select(selector)
            .ToListAsync(ct);
    // GetAsync: same with FirstOrDefaultAsync

    public Task<TResult?> GetForUpdateAsync<TResult>(int changeRequestId,
        Expression<Func<ChangeRequest, TResult>> selector, CancellationToken ct) =>
        db.ChangeRequests.AsTracking().Where(r => r.Id == changeRequestId).Select(selector).FirstOrDefaultAsync(ct);
}

// Application: projections live next to the DTOs
internal static class ChangeRequestProjections
{
    public static readonly Expression<Func<ChangeRequest, ChangeRequestSummaryDto>> Summary = r =>
        new ChangeRequestSummaryDto(r.Id, r.Title, r.Status, r.EnvironmentId, r.Versions.Count, r.CreatedAt);
    // The environment name comes from the Environment repository (another aggregate), not from a navigation.
}

public sealed class ChangeRequestService(IChangeRequestRepository requests, IUnitOfWork unitOfWork, TimeProvider time)
{
    public Task<IReadOnlyList<ChangeRequestSummaryDto>> ListAsync(int projectId, CancellationToken ct) =>
        requests.ListByProjectAsync(projectId, pageSize: 50, ChangeRequestProjections.Summary, ct);

    public async Task ApproveAsync(ApproveCommand command, CancellationToken ct)
    {
        // The entity (tracked) plus the fact the rule needs, in one query, no Include
        var loaded = await requests.GetForUpdateAsync(command.ChangeRequestId, r => new
        {
            Request = r,
            LatestHash = r.Versions.OrderByDescending(v => v.Number).Select(v => v.BundleHash).FirstOrDefault()
        }, ct) ?? throw new NotFoundException();

        loaded.Request.Approve(command.ExpectedVersion, command.ApproverId, command.BundleHash, loaded.LatestHash, time.GetUtcNow());
        // throws Conflict if ExpectedVersion != Version; Approve increments Version
        await unitOfWork.SaveAsync(ct);
    }
}
```

## Dependency injection

| Rule | Detail |
| --- | --- |
| Composition root | Only each host's `Program.cs` wires things |
| One extension per layer | `AddApplication()`, `AddPersistence(config)`, `AddAzureAdapters(config)`, `AddClaude(config)`; same order in every host |
| Constructor injection only | No `IServiceProvider` in services (no service locator), no property injection |
| **Lifetimes: Scoped by default** (Sebs) | Singleton and Transient only for special cases, each with a one-line comment saying why |
| Singleton when | Costly or shared state, thread-safe, no Scoped dependencies: request catalog, policy table, `TimeProvider.System`, Azure SDK clients. Learn advises against Singleton for services without state of their own |
| Transient when | Lightweight, stateless, never holds shared state; rare |
| Scope validation | `ValidateScopes` and `ValidateOnBuild` on in every environment, so a Singleton holding a Scoped service fails at start. They do not catch optional parameters with defaults (they resolve to null) nor `@inject` in Razor components: security ports are never optional, and the DI test renders every page once |
| Blazor Server | A Scoped service lives for the whole circuit (the user's connection), not one request. Components never hold a `DbContext`: a **per-operation runner** opens its own scope for each operation (no `IDbContextFactory`, because repositories and the unit of work must share one context). The runner copies the circuit's user into a Scoped `ICurrentUser` in the new scope, the runner and the background job worker are the only allowed users of `IServiceScopeFactory` (architecture test) |
| Stale user in a circuit | The circuit's claims stay fixed until reconnect: use `RevalidatingServerAuthenticationStateProvider` with a short interval, and approval and Admin services re-read roles and membership from the source of truth, never from circuit claims |
| Explicit registration | No assembly scanning |
| Capability-scoped registration | Each host registers only the ports it may use; the agent host registers no Azure write adapter |
| Security ports are required | Authorizer, audit and access ports never optional or defaulted to "allow"; a host missing one does not start |
| Options | Options pattern with validation and `ValidateOnStart` |
| Several implementations | Keyed services (for example one identity per environment) |
| Decorator | Only for cross-cutting concerns in adapters (retries) |

## SOLID

| Principle | Here |
| --- | --- |
| Single responsibility | One service per use case, one repository per aggregate, one mapper per border |
| Open/closed | A new catalog request is a new class plus a table row; the authorizer does not change |
| Liskov | Test fakes honour the same contract as the real implementation |
| Interface segregation | Small ports: `IInventoryReader` separate from `ISettingsReader` |
| Dependency inversion | Domain and Application depend on interfaces; infrastructure plugs in from outside |

## Security patterns in code

| Pattern | Purpose |
| --- | --- |
| Request authorizer: action-class table, deny by default, hard prohibitions in code, simulator sharing the same evaluator | Closed catalog and hooks ([15](15-ideas-from-agentic-platform.md)) |
| Request state machine (draft → in review → approved → run → verified), transitions only through entity methods | No skipped steps |
| Approval bound to the bundle hash; a new version marks the old approval "Superseded" | What is approved is exactly what runs |
| Append-only audit (ledger tables), written before the caller acts on the decision | History can't be changed |
| `TimeProvider` for every timestamp (Learn), `FakeTimeProvider` in tests | Testable time |

## Testing (Sebs, 2026-12-05)

| Level | Covers | Tool |
| --- | --- | --- |
| Unit | Domain rules, services with fakes, mappers, authorizer | **MSTest** on Microsoft.Testing.Platform, its own assertions, hand-written fakes (no mocking library) |
| Integration | Repositories and projections against real SQL, EF translation, migrations | real SQL in a container |
| Architecture | The rules in "Enforced by architecture tests" | MSTest reading the .csproj files and sources (no third-party library) |
| End-to-end | Full flows in the browser | **Playwright** |
| Agent-driven browser tests | Part of the testing set from the start, **local only** (skipped in CI): browser checks driven by Claude through the **Claude in Chrome** extension (not the Chrome DevTools MCP) | Claude in Chrome |
| Azure | Probes and adapters against the test environment, only when an environment variable is set | [16](16-verification-sprint.md) |

Details (frameworks, sign-in in E2E, test data, CI) come from the analysis in progress.

## Database (Sebs, 2026-12-05)

- **Every primary key is `int IDENTITY(1,1)`**, clustered. Microsoft Learn's index design guide: a clustered key with a single not-null `int` populated by `IDENTITY` is narrow, unique, ever-increasing and immutable ([index design guide](https://learn.microsoft.com/sql/relational-databases/sql-server-index-design-guide#clustered-index-design-guidelines)). EF Core sets an `int` key up as an IDENTITY column by convention ([generated values](https://learn.microsoft.com/ef/core/modeling/generated-properties)).
- Consequences: the Id is 0 until `SaveChanges` (domain logic never needs it before); EF inserts with `OUTPUT`, which tables with triggers can't use ([EF Core SQL Server notes](https://learn.microsoft.com/ef/core/providers/sql-server/misc#savechanges-triggers-and-the-output-clause)), so no triggers; identity values can have gaps, so never a gap-free business number; IDs are guessable, so every access is authorized per resource.
- **Specific cases with an extra identifier** (Sebs: "in general int"): the `int` stays the primary key; when a case needs an identifier that can't be guessed or travels outside (a link shared outside the app, an idempotency or creation key, a reference given to another system), the table gets an extra column with a **unique index** (Learn: "If you just want to enforce uniqueness on a column, define a unique index rather than an alternate key", [keys](https://learn.microsoft.com/ef/core/modeling/keys#alternate-keys)), never the clustered key.
  - Opaque public reference: `uniqueidentifier` from `Guid.NewGuid()` (v4, 122 bits of strong entropy). Not `Guid.CreateVersion7()`, whose first part is a timestamp ([Guid.NewGuid](https://learn.microsoft.com/dotnet/api/system.guid.newguid), [CreateVersion7](https://learn.microsoft.com/dotnet/api/system.guid.createversion7)).
  - Anything that works like a secret (a one-time link or token): `RandomNumberGenerator`, not a GUID; Learn says not to use `NewGuid` for cryptographic purposes. Store only its hash.
  - Human-readable codes (for example `CR-1042`): display only, derived from the `int`, never a security boundary.
  - An identifier that is hard to guess never replaces the per-resource authorization check.
- **Plain `int` IDs in C#, no typed ID wrappers** (2026-12-05). Sebs accepted wrappers only if Microsoft's guidance backs them; it doesn't. EF Core supports them (generated IDENTITY values since EF 7), but Learn says "Showing this pattern does not mean we recommend it" and "Keeping things simple may be overall more beneficial" ([value objects as keys](https://learn.microsoft.com/ef/core/modeling/value-conversions#value-objects-as-keys), [EF 7 guarded keys](https://learn.microsoft.com/ef/core/what-is-new/ef-core-7.0/whatsnew#value-generation-for-ddd-guarded-types)). Mitigation for swapped IDs: descriptive parameter names (`changeRequestId`, never `id`), named arguments where two IDs travel together, and tests.
- **Dates** (Sebs, 2026-12-05): `datetimeoffset` in SQL and `DateTimeOffset` in C#, always written as UTC from `TimeProvider.GetUtcNow()`. Learn: "consider DateTimeOffset as the default date and time type for application development"; it stores an **offset**, not a time zone, and SQL compares, sorts and indexes it as UTC ([choosing between date types](https://learn.microsoft.com/dotnet/standard/datetime/choosing-between-datetime#the-datetimeoffset-structure), [datetimeoffset](https://learn.microsoft.com/sql/t-sql/data-types/datetimeoffset-transact-sql)). The UI converts to the viewer's time zone (`TimeZoneInfo`). Temporal-table period columns stay `datetime2` UTC, generated by SQL Server.
- **Inserts and retries** (Learn caution): with IDENTITY keys and `EnableRetryOnFailure`, a connection lost during commit can make a retry insert a duplicate row. Inserts run through `strategy.ExecuteInTransactionAsync(context, (c, ct) => c.SaveChangesAsync(false, ct), verifySucceeded: …)` and then `ChangeTracker.AcceptAllChanges()`; `verifySucceeded` looks up a value the client created (a `CreationKey uniqueidentifier` with a unique index, or a transaction-tracking row), never the IDENTITY `Id`; a unique violation on `CreationKey` during a retry counts as success. Critical for ledger audit rows, where a duplicate can never be removed (review of 20, [connection resiliency](https://learn.microsoft.com/ef/core/miscellaneous/connection-resiliency#transaction-commit-failure-and-the-idempotency-issue)).

### Idempotency everywhere (Sebs, 2026-12-05)

**Rule: nothing the platform does may happen twice because something was retried or repeated.** Learn treats duplicates as normal in distributed systems and asks for idempotent processing: a stable key for each unit of work, a record of what was processed, and duplicates skipped or absorbed ([Idempotent Consumer pattern](https://learn.microsoft.com/azure/architecture/patterns/idempotent-consumer), including "Idempotent processing beyond messaging").

| Where a repeat can happen | Protection |
| --- | --- |
| Database retry after a lost commit (IDENTITY keys) | `CreationKey` with a unique index; `ExecuteInTransactionAsync` with `verifySucceeded` (see Database) |
| HTTP retries from the resilience handler | Retries only for idempotent calls; non-idempotent calls disable retries or send an idempotency key the receiver records |
| A person double-clicks or resubmits a form | Button disabled while running (loading flag) **and** the command carries a key the service checks |
| Approve, reject or edit the same request twice | Domain state machine refuses invalid transitions; `ExpectedVersion` makes a second save fail |
| An agent repeats a catalog request | Each tool call has a stable id recorded in the audit; a repeated id returns the first result |
| Event Grid / queue messages (at-least-once delivery) | Store the event `source` + `id` before acting; skip if already processed ([Event Grid reliability](https://learn.microsoft.com/azure/reliability/reliability-event-grid#resilience-to-transient-faults)) |
| Background jobs restarting or overlapping | Job row with a unique key and a lease; the job checks its own record before acting |
| Running an approved script or deployment twice | The bundle hash is marked as run once; templates are declarative (ARM `PUT` is idempotent) and scripts check state before changing it |
| Notifications | One notification per (event, recipient), recorded before sending |

### HTTP clients (2026-12-05)

- **Blazor → backend: no HTTP.** Web.UI and Hosts.Web call Application services in-process (same host), so no `HttpClient` there.
- **Azure SDK clients** (Resource Graph, ARM, Key Vault): **never** through `IHttpClientFactory`. They are thread-safe, share one internal `HttpClient`, have their own retry, and are registered as **Singletons** in DI ([Azure SDK client lifetime](https://learn.microsoft.com/dotnet/azure/sdk/thread-safety#client-lifetime)). No extra retry layers.
- **Any other HTTP** (Claude API if the SDK accepts an `HttpClient`, host-to-host calls such as Agents → Catalog API or backend → SettingsReader): **typed clients from `IHttpClientFactory`**, one per external service, injected into Scoped services. Never captured in a Singleton; if a Singleton needs one, use a named client (`CreateClient` each time) or `SocketsHttpHandler` with `PooledConnectionLifetime` ([IHttpClientFactory](https://learn.microsoft.com/dotnet/core/extensions/httpclient-factory#avoid-typed-clients-in-singleton-services)).
- **Defaults already in place:** Aspire ServiceDefaults calls `ConfigureHttpClientDefaults` with `AddStandardResilienceHandler()` (retries, circuit breaker, timeouts) and service discovery for every factory client. Calls that must not be retried (non-idempotent) disable retries on their own client.

### Caching (2026-12-05)

No Redis at the start. `HybridCache` with its in-memory level only (stampede protection included); an out-of-process level can be added later without changing calling code ([HybridCache](https://learn.microsoft.com/aspnet/core/performance/caching/hybrid#cache-storage)). Learn: "For single-server applications with simple caching needs, in-memory caching might be sufficient" ([caching in .NET](https://learn.microsoft.com/dotnet/core/extensions/caching#hybrid-caching)). When the Web host runs on more than one instance: session affinity for Blazor circuits ([Blazor SignalR](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/signalr#use-session-affinity-sticky-sessions-for-server-side-web-farm-hosting)), a shared Data Protection key ring in Blob Storage protected by Key Vault, and, if user tokens are cached for on-behalf-of reads, a distributed token cache (SQL Server or Redis) ([Blazor with Entra](https://learn.microsoft.com/aspnet/core/blazor/security/blazor-web-app-with-entra#use-a-production-distributed-token-cache-provider)). Never cache secret values or redacted settings.

### Grids and large reads (proposed 2026-12-05, Sebs: "be careful with database calls, but we can be flexible")

**Grid component: `QuickGrid`** (Microsoft, free, sorting, paging and virtualization built in) ([QuickGrid](https://learn.microsoft.com/aspnet/core/blazor/components/quickgrid)). A third-party grid only if a real need appears that QuickGrid can't cover.

| Case | How |
| --- | --- |
| Small list with a known limit (a few hundred rows at most, for example environments of a project) | Load once through the service, `QuickGrid Items=` plus `Paginator`. No virtualization |
| Large or unbounded list (audit log, change history, inventory) | `QuickGrid ItemsProvider=` calling an Application service: the server sorts and filters and returns only the requested rows **plus the total count** (required for paging and virtualization). Either `Paginator` or `Virtualize="true"` |
| "Buffer" while scrolling | `Virtualize="true"` with `OverscanCount`: extra rows rendered before and after the visible ones (QuickGrid default 3). Raise it only if scrolling shows gaps; higher values cost initial load ([OverscanCount](https://learn.microsoft.com/dotnet/api/microsoft.aspnetcore.components.quickgrid.quickgrid-1.overscancount)). `ItemSize` set to the real row height |
| Long feed read forward (activity, "load more") | Keyset pagination (see below), no total count needed |

Rules:

- **No `QuickGrid.EntityFrameworkAdapter`**: it needs an `IQueryable` in the UI, and no `IQueryable` leaves Persistence. The `ItemsProvider` calls an Application service, which calls the repository with its projection.
- **Each `ItemsProvider` call runs in its own DI scope** (the per-operation scope runner), so it gets its own `DbContext`. Scrolling fires overlapping requests, and Learn warns that concurrent queries on one context throw `InvalidOperationException` ([QuickGrid and EF Core](https://learn.microsoft.com/aspnet/core/blazor/components/quickgrid#multiple-concurrent-ef-core-queries-trigger-systeminvalidoperationexception), [Blazor with EF Core](https://learn.microsoft.com/aspnet/core/blazor/blazor-ef-core)). The request's `CancellationToken` goes all the way to `ToListAsync(ct)`, so a scroll cancels the previous query.
- **Every list is limited.** The repository caps the page size (for example 200) whatever the UI asks; a query without `Take` is a review finding ([limit the result set](https://learn.microsoft.com/ef/core/performance/efficient-querying#limit-the-resultset-size)).
- **Order is always fully unique** (the sort column plus `Id` last); otherwise pages skip or repeat rows ([pagination](https://learn.microsoft.com/ef/core/querying/pagination)).
- **Sorting from the UI is a closed list** (an enum of sortable columns per grid) that the repository maps to `OrderBy`; the UI never sends an expression or a column name string.
- **Offset or keyset:** virtualization and "jump to page N" need a start index, so they use `Skip/Take` (offset). Learn recommends keyset (`WHERE (Sort, Id) > (last)`) because offset scans every skipped row and shifts when rows change, but keyset can't jump to a page. So: offset for grids, keyset for forward feeds and for every background batch. Indexes match the ordering (composite when ordering by more than one column).
- **Total count:** one `COUNT` per filter change, not per scroll. For heavy lists, cache it briefly in `HybridCache` keyed by the filter.
- Repository shape: `Task<Page<TResult>> ListPageAsync<TResult>(TFilter filter, PageRequest page, Expression<Func<Entity, TResult>> selector, CancellationToken ct)` with `PageRequest(StartIndex, Count, SortKey, Descending)` and `Page<TResult>(IReadOnlyList<TResult> Items, int TotalCount)`. The filter includes what the user may see (the repository's job, as above).

**Large background reads** (exports, sync, recalculations):

- **Never one giant query.** With `EnableRetryOnFailure`, EF buffers the whole result in memory even when streaming with `AsAsyncEnumerable` ([buffering and streaming](https://learn.microsoft.com/ef/core/performance/efficient-querying#buffering-and-streaming), [connection resiliency](https://learn.microsoft.com/ef/core/miscellaneous/connection-resiliency)).
- Process in **keyset batches** (500 to 1000 rows). Each batch gets a fresh scope and `DbContext`, and is idempotent, and the job saves the last key processed as a checkpoint so a restart continues instead of repeating (see Idempotency).
- **Azure Resource Graph**: at most 1000 rows per page, so loop with `$skipToken`, always with an `order by` (without one, results are random), never with `limit`/`take` (they disable the token). Each page uses throttling quota ([paging results](https://learn.microsoft.com/azure/governance/resource-graph/concepts/paging-results), [throttling](https://learn.microsoft.com/azure/governance/resource-graph/concepts/guidance-for-throttled-requests)). The inventory is copied into SQL by a background job, and **grids read SQL, never Resource Graph directly**.

### Base of every entity and auditing

Three layers, each with its own job (Sebs, 2026-12-05; proposed, built from Learn):

| Layer | What | How |
| --- | --- | --- |
| 1. Base columns on every entity | `Id` (`int IDENTITY`), `CreatedAtUtc`, `CreatedByUserId`, `ModifiedAtUtc?`, `ModifiedByUserId?`, `Version` | An `AuditableEntity` base class in Domain with private setters. A stateless `SaveChangesInterceptor` fills them from the current user and `TimeProvider` ([interceptors](https://learn.microsoft.com/ef/core/logging-events-diagnostics/interceptors#savechanges-interception)); the "current user" interface lives in Domain because Persistence references Domain only. `Users` table: `int` key plus the Entra object ID (`uniqueidentifier`, unique index); the `...ByUserId` columns are FKs to it |
| 2. Row history | Previous versions of each row | **Temporal tables** (`IsTemporal()`) on mutable tables (projects, environments, settings): query any point in time and restore deleted rows ([temporal tables](https://learn.microsoft.com/ef/core/providers/sql-server/temporal-tables)). **Updatable ledger** on sensitive tables (approvals, Admin settings, allow list, roles): history plus tamper evidence; both can be combined ([updatable ledger](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-updatable-ledger-tables)) |
| 3. Business audit log | Who did what, on which resource, when, result, trace id, approved bundle hash | `AuditEntries` as an **append-only ledger** table, written explicitly by the services in the same transaction as the change. The interceptor is not the audit: Learn says its sample "is not intended to be a robust auditing solution" |

Not on every entity: `IsDeleted` (only where needed; temporal history already keeps deleted rows) and a tenant column (one installation). Ledger cautions from Learn: data can't be deleted and dropping a table only renames it; only nullable columns can be added later ([ledger limits](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-limits)).

- **SQL and C# follow Microsoft's best practices, checked in Microsoft Learn** (through the Microsoft Learn MCP) and cited by link in the docs and ADRs. A conventions document built from Learn is in progress.

## Decided by Sebs (2026-12-05)

Clean Architecture with SOLID; repositories never know DTOs or ViewModels; `AsNoTracking` by default; no lazy loading; projections passed in by the service for reads and writes; Scoped by default, Singleton and Transient only for special cases.

## Enforced by architecture tests

Project references as in the table; no `*Dto` or ViewModel type in Persistence; no reference to `Microsoft.EntityFrameworkCore.Proxies`; no `Include` outside `GetForUpdate*` methods; the agent host has no write ports; no Singleton depends on a Scoped service; every non-Scoped registration carries its reason.
