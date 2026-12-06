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
- Projections contain only property access and constructors (never `ToDto()` or other methods). In EF Core 10 (tested): enum `ToString()` translates to a SQL `CASE`. IDs are plain `int` (see Database), so there is no `.Value` to unwrap in `Where`/`OrderBy`. Each projection has a test against a real SQL database to prove it translates.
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
| Scope validation | `ValidateScopes` and `ValidateOnBuild` on in every environment, so a Singleton holding a Scoped service fails at start. They do not catch optional parameters with defaults (they resolve to null) nor `@inject` in Razor components: security ports are never optional, and an architecture test (`ComponentInjectionTests`) checks, by reflection over the Web.UI and Hosts.Web assemblies, that no component has a constructor with parameters and that every `[Inject]` property, inherited ones included (which covers `@inject`), is `IOperationRunner`, `NavigationManager` or an `ILogger<T>`. The Fluent services and the one Fluent base class allowed besides these are decided in "UI component library" below |
| Blazor Server | A Scoped service lives for the whole circuit (the user's connection), not one request. Components never hold a `DbContext`: a **per-operation runner** opens its own scope for each operation (no `IDbContextFactory`, because repositories and the unit of work must share one context). The circuit runner (`IOperationRunner`, `ScopedOperationRunner`, Scoped so there is one per circuit) refuses an ended session and copies the circuit's user into the Scoped `ICurrentUser` of the new scope. Work that acts for nobody (background job steps, session revalidation) runs through `IBackgroundOperationRunner` (`BackgroundOperationRunner`, Singleton), whose scopes have no user: reading `ICurrentUser` throws. These two runners are the only users of `IServiceScopeFactory`, and pages and components never use the background runner (architecture tests) (DOP-30) |
| Stale user in a circuit | The circuit's claims stay fixed until reconnect. `SessionAuthenticationStateProvider` (a `RevalidatingServerAuthenticationStateProvider`, every `Session:RevalidationInterval`, default 1 minute) signs a circuit out once its session has expired or the user has signed out since it began. The session lifetime (`Session:Lifetime`, default 8 hours) is fixed at sign-in and never slides, so cookie and circuit end together; signing out sets `Users.SessionsRevokedAtUtc`, which ends every session of that user begun at or before it, and never moves back. The cookie carries its issued time to the 100 ns tick, as precise as that column, so a sign-in in the same millisecond after a sign-out still counts as later (DOP-44). A rollback to a build from before DOP-44 can't read that value and signs everyone out once (fails closed). The runner checks the same on every operation. The cookie check runs on every request, one primary-key read of `Users` each, so an old or ended cookie is cleared and challenged again. Decided (DOP-44): only anonymous static assets (`MapStaticAssets`, framework scripts included) skip that read and check just the cookie's expiry and shape. Every page keeps it, anonymous ones included, because the layout shows the signed-in user and a sign-out form. Signing out with an ended or unreadable cookie still clears it and goes to the Entra sign-out, never to the sign-in, with no antiforgery check (its token was bound to the user the cookie no longer authenticates) and nothing to revoke. A sign-out whose revoke fails still does both, and the failure is logged. Claim types (DOP-44): the token's identity matches claim types exactly and the cookie's ignores case, so sign-in refuses a token with two claim types that differ only in case, or with `oid` or `roles` in another case. Clocks (DOP-44, accepted): the stamp and the issued time come from the clocks of whichever instances signed out and in. With the one App Service instance there is a single clock. Azure hosts are time-synchronised but not identical, so after scale-out a session issued on another instance just before a sign-out could survive it by the skew; revisit before running more than one instance. No margin is applied: it would refuse a genuine sign-in that follows a sign-out within the margin. Roles stay as the sign-in token gave them until the session ends: approval and Admin services must re-read roles and membership from the source of truth (not built yet). Decided exception (DOP-31): requesting an inventory scan checks Admin from the token's roles; the re-read comes with approvals (DOP-42) |
| Exception: sign-in callbacks (DOP-30) | The OpenID Connect and cookie event delegates (`PlatformSignIn`) take `UserRegistration` and `UserSessions` from `HttpContext.RequestServices`: the one service locator, because the options and their events are shared by every request and Microsoft.Identity.Web owns `OpenIdConnectOptions.Events` (an `EventsType` would replace its handlers). Nothing on that path reads `ICurrentUser` |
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
| Sign-in options checked at start-up (`EntraSignInOptionsValidator`, `OpenIdConnectOptionsValidator`, DOP-47) | Configuration can't widen which Entra tokens are accepted. Code-only, not caught: a custom document or configuration retriever inside the handler's `ConfigurationManager`, or a custom `Backchannel` (both private or opaque to the check); the Entra issuer validator's authority is read from an internal Microsoft.IdentityModel property, so a library update that renames it stops the host from starting until the check is adapted |

## Testing (Sebs, 2026-12-05)

| Level | Covers | Tool |
| --- | --- | --- |
| Unit | Domain rules, services with fakes, mappers, authorizer | **MSTest** on Microsoft.Testing.Platform, its own assertions, hand-written fakes (no mocking library) |
| Integration | Repositories and projections against real SQL, EF translation, migrations | real SQL in a container |
| Architecture | The rules in "Enforced by architecture tests" | MSTest reading the .csproj files and sources, and reflecting over the built assemblies (no third-party library) |
| End-to-end | Full flows in the browser | **Playwright** |
| Agent-driven browser tests | Part of the testing set from the start, **local only** (skipped in CI): browser checks driven by Claude through the **Claude in Chrome** extension (not the Chrome DevTools MCP) | Claude in Chrome |
| Azure | Probes and adapters against the test environment, only when an environment variable is set | [16](16-verification-sprint.md) |

Details (frameworks, sign-in in E2E, test data, CI) come from the analysis in progress.

## Database (Sebs, 2026-12-05)

- **Every primary key is `int IDENTITY(1,1)`**, clustered. Microsoft Learn's index design guide: a clustered key with a single not-null `int` populated by `IDENTITY` is narrow, unique, ever-increasing and immutable ([index design guide](https://learn.microsoft.com/sql/relational-databases/sql-server-index-design-guide#clustered-index-design-guidelines)). EF Core sets an `int` key up as an IDENTITY column by convention ([generated values](https://learn.microsoft.com/ef/core/modeling/generated-properties)).
- Consequences: the Id is 0 until `SaveChanges` (domain logic never needs it before); EF inserts with `OUTPUT`, which tables with triggers can't use ([EF Core SQL Server notes](https://learn.microsoft.com/ef/core/providers/sql-server/misc#savechanges-triggers-and-the-output-clause)), so no triggers; identity values can have gaps, so never a gap-free business number; IDs are guessable, so every access is authorized per resource.
- **Inventory runs** (DOP-60): each sync run is an `InventoryRun` row (created idempotently by `CreationKey`, finished with its `Version`), and every scan or removal record it writes carries its `InventoryRunId`. /inventory judges groups only against the latest finished run, and a run in progress is never judged. A configured group whose newest record is a Completed scan of an older run is shown as missed, with the date of that data. Three exceptions: a Failed newest record keeps its failed line instead; a removal record (or no record at all) reads as "hasn't been scanned yet; no data"; a Running scan of a finished run reads as never finished, and when it is also the latest scan the top scan line says so instead of "Scanning". Only the job's run path writes scans and removal records: the public `InventorySync` and `InventoryScan` write methods require the run id, and the run-less overloads are internal test seams. Configuration listing the same subscription and group twice (ignoring case) stops the host at start-up.
- **`InventoryScans` ids only go up** (DOP-24): a scan's completion deletes its group's rows whose `LastScanId` is lower than the scan's id, and each group's newest record (scan or removal) is the one with the highest id. Gaps do no harm: cached identity values lost on a restart or failover, and rolled-back inserts, only skip numbers, and the engine never reuses a value ([IDENTITY](https://learn.microsoft.com/sql/t-sql/statements/create-table-transact-sql-identity-property)). Going back does: `TRUNCATE TABLE`, or dropping and recreating the table, resets the counter to the seed ("To retain the identity counter, use DELETE instead", [TRUNCATE TABLE](https://learn.microsoft.com/sql/t-sql/statements/truncate-table-transact-sql)); `DBCC CHECKIDENT ... RESEED` can set it lower ([DBCC CHECKIDENT](https://learn.microsoft.com/sql/t-sql/database-console-commands/dbcc-checkident-transact-sql)); `SET IDENTITY_INSERT` lets a row take a lower id ([SET IDENTITY_INSERT](https://learn.microsoft.com/sql/t-sql/statements/set-identity-insert-transact-sql#remarks)). Scans would then keep rows Azure no longer reports, and an old failure could stay a group's newest record. So any scan retention or cleanup removes rows with `DELETE`, never with those; `ScanIdentityTests` (architecture) fails if code or a migration under `src/` or `hosts/` uses them on `InventoryScans` (dropping it together with `InventoryItems` is allowed: no `LastScanId` is left to compare). Each scan, right after it starts, is refused with `inventory.scan_id_not_newer` when its group has a row whose `LastScanId` is at least the new id or a scan or removal record with a higher id; it is marked failed, reads nothing from Azure and deletes nothing. Other groups are not checked: their decisions don't use this scan's id. The log names the code; the page's last-scan line explains it, since the refused scan is the most recently started; the list of other failed groups picks each group's newest record by id, so after a reseed below older records it shows the older record instead. **The one allowed exception**, the remedy, run by hand by an administrator: `DBCC CHECKIDENT ('dbo.InventoryScans', RESEED, <n>)` with `<n>` one more than the larger of `MAX(InventoryItems.LastScanId)` and `MAX(InventoryScans.Id)`. Every existing id stays below `<n>`, so the next scan gets a newer id than everything before it (one more because, on a table emptied by `TRUNCATE`, the first new row takes `<n>` itself).
- **Inventory retention** (DOP-61): after each run the sync job deletes, with `DELETE` in batches of 1,000 and at most 20 batches a run, the `InventoryScans` records started before `Inventory:ScanRetention` (default 30 days, from 1 to 3,650 days) that no read uses. Always kept: each group's newest record, the newest removal that deleted rows (it dates the removal line), the newest scan (the header's last scan), every record of the latest finished run or a later one (every record of a run while none has finished), and every record an `InventoryItems.LastScanId` names. Then it deletes finished runs older than the retention that no record names (the foreign key is `Restrict`), never the latest finished one. Each batch is bounded by its highest id, so a retried delete re-checks those rows instead of taking the next ones; every row it deletes still meets the rule at that moment. Two filtered indexes, `IX_InventoryScans_NotCompleted` and `IX_InventoryScans_RemovalsWithRows`, let the latest-per-group reads start from the few records they can return; any session writing `InventoryScans` then needs `QUOTED_IDENTIFIER ON`, which SqlClient sets and `sqlcmd` doesn't without `-I` ([filtered indexes](https://learn.microsoft.com/sql/relational-databases/indexes/create-filtered-indexes)).
- **Specific cases with an extra identifier** (Sebs: "in general int"): the `int` stays the primary key; when a case needs an identifier that can't be guessed or travels outside (a link shared outside the app, an idempotency or creation key, a reference given to another system), the table gets an extra column with a **unique index** (Learn: "If you just want to enforce uniqueness on a column, define a unique index rather than an alternate key", [keys](https://learn.microsoft.com/ef/core/modeling/keys#alternate-keys)), never the clustered key.
  - An identifier another system issued: `uniqueidentifier` as received, for example `Users.ObjectId`, the Entra object ID (DOP-30). `Users` holds `Id`, `ObjectId`, `RegisteredAtUtc`, `SessionsRevokedAtUtc` (set by signing out) and `Version`; only accounts with an app role get a row, and nothing about the person beyond the object ID is kept.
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
| A first sign-in repeated (two tabs, a retried commit) | Declared exception to `CreationKey` (DOP-30): the Entra object ID is a natural key known before the insert, with a unique index on `Users.ObjectId`; a `DuplicateKey` on insert re-reads the stored row |
| Two sign-outs of the same user at once (two tabs, two browsers) | The unit of work turns a stale `Version` into `PersistenceErrorCodes.ConcurrencyConflict` and clears the change tracker; `UserSessions.RevokeAllAsync` reads the user again and stamps once more, up to five attempts, so every simultaneous sign-out (up to five at once) records its stamp. Each one clears its cookie and reaches the Entra sign-out even if its revoke still fails (DOP-44) |
| HTTP retries from the resilience handler | Retries only for idempotent calls; non-idempotent calls disable retries or send an idempotency key the receiver records |
| A person double-clicks or resubmits a form | Button disabled while running (loading flag) **and** the command carries a key the service checks |
| Approve, reject or edit the same request twice | Domain state machine refuses invalid transitions; `ExpectedVersion` makes a second save fail |
| An agent repeats a catalog request | Each tool call has a stable id recorded in the audit; a repeated id returns the first result |
| Event Grid / queue messages (at-least-once delivery) | Store the event `source` + `id` before acting; skip if already processed ([Event Grid reliability](https://learn.microsoft.com/azure/reliability/reliability-event-grid#resilience-to-transient-faults)) |
| Background jobs restarting or overlapping | Job row with a unique key and a lease; the job checks its own record before acting. Built for the inventory sync (DOP-14), see "Job lease" below |
| Running an approved script or deployment twice | The bundle hash is marked as run once; templates are declarative (ARM `PUT` is idempotent) and scripts check state before changing it |
| Notifications | One notification per (event, recipient), recorded before sending |

**Job lease** (DOP-14). The inventory sync no longer assumes one Web instance: with scale-out, a deployment slot, or the old and new process overlapping during a deploy, each process has its own timer, `ScanOnStart` and Scan-now queue, and every run goes through `InventorySyncCoordinator.RunAsync`. That is where the lease lives, because only the coordinator sees each step and each batch; the job only reports the result. The lease is a `JobLeases` row per job (`Name` with a unique index, `OwnerId`, `ExpiresAtUtc`, `Version`), taken, renewed and released only by single conditional `UPDATE` statements (`ExecuteUpdateAsync`, [ExecuteUpdate](https://learn.microsoft.com/ef/core/saving/execute-insert-update-delete)) that also increment `Version`; it is never loaded and saved. Time comes from `TimeProvider`.

- **Taking it**: `UPDATE ... WHERE Name = @job AND (ExpiresAtUtc <= @now OR OwnerId = @me)`. SQL Server finds the row under an update lock and checks the `WHERE` again once it holds it, also under read committed snapshot (the default on Azure SQL), so of two processes racing for an expired lease one gets a row back and the other none ([locking and row versioning guide](https://learn.microsoft.com/sql/relational-databases/sql-server-transaction-locking-and-row-versioning-guide)). When no row changed and none exists, the run inserts the job's row; a duplicate key means another process inserted it first, or a retried commit had already inserted ours, so it tries the conditional update once more (the same natural-key exception to `CreationKey` as `Users.ObjectId`). Each run is a new owner (`Guid.NewGuid()`), so a run never mistakes an earlier run's lease for its own.
- **A run that doesn't get it** does nothing, not even a run record, and logs at Information. A Scan now that reached that instance is not queued again: the run holding the lease is the scan the page shows.
- **Checked before every write step**: the run record, each group's scan start, each batch, each completion, a scan marked failed, the removal step, finishing the run and retention. When `Inventory:LeaseRenewAfter` (default 1 minute) has passed since the last confirmation, the check renews in the database (`UPDATE ... WHERE OwnerId = @me`); otherwise it costs nothing, since the last confirmation still leaves more than half of `Inventory:LeaseDuration` (default 5 minutes). Validation at start-up: the duration from 1 minute to 1 day, the renewal from 5 seconds to half the duration.
- **Lost lease**: a renewal that changes no row (another process took the expired lease) or that fails stops the run before its next write, with a Warning naming `TakenOver` or the error type. The scan in progress stays `Running` and the run unfinished, as when the host stops; the run that now holds the lease supersedes both. A renewal of an expired lease nobody took still succeeds: nobody else ran meanwhile.
- **Release**: a run that ends, finished or not, sets the expiry to now if it still owns the lease, so the next run anywhere need not wait. A host that is stopping leaves it to expire rather than hold its shutdown on the database; a process that dies does the same, and another instance takes the lease once it has expired, not before.
- **Limits**: a single write step longer than half the lease could still overlap with the next owner's run; today's steps are one statement or one batch of 500 rows. Instances compare expiries with their own clocks, so a clock skew larger than half the lease would do the same. Sharing one `Inventory:ResourceGroups` across instances is still required (see the inventory section).
- **Cost**: per run, one `UPDATE` to take the lease (the first run ever adds a `SELECT` and an `INSERT`), at most one `UPDATE` per `Inventory:LeaseRenewAfter` of run time to renew, and one `UPDATE` to release; a run that doesn't get the lease costs one `UPDATE` and one `SELECT`. No timer or poll is added: the lease is touched only while a run is starting or running.

### HTTP clients (2026-12-05)

- **Blazor → backend: no HTTP.** Web.UI and Hosts.Web call Application services in-process (same host), so no `HttpClient` there.
- **Azure SDK clients** (Resource Graph, ARM, Key Vault): **never** through `IHttpClientFactory`. They are thread-safe, share one internal `HttpClient`, have their own retry, and are registered as **Singletons** in DI ([Azure SDK client lifetime](https://learn.microsoft.com/dotnet/azure/sdk/thread-safety#client-lifetime)). No extra retry layers.
- **Any other HTTP** (Claude API if the SDK accepts an `HttpClient`, host-to-host calls such as Agents → Catalog API or backend → SettingsReader): **typed clients from `IHttpClientFactory`**, one per external service, injected into Scoped services. Never captured in a Singleton; if a Singleton needs one, use a named client (`CreateClient` each time) or `SocketsHttpHandler` with `PooledConnectionLifetime` ([IHttpClientFactory](https://learn.microsoft.com/dotnet/core/extensions/httpclient-factory#avoid-typed-clients-in-singleton-services)).
- **Defaults already in place:** Aspire ServiceDefaults calls `ConfigureHttpClientDefaults` with `AddStandardResilienceHandler()` (retries, circuit breaker, timeouts) and service discovery for every factory client. Its retry is limited with `Retry.DisableForUnsafeHttpMethods()`, so a factory client retries only GET, HEAD, OPTIONS and TRACE; POST, PUT, PATCH, DELETE and CONNECT go once ([HTTP resilience](https://learn.microsoft.com/dotnet/core/resilience/http-resilience)). A client whose POST is safe to repeat (it sends an idempotency key the receiver records) opts back in on its own client. Besides `msal` (below, which has no handler), the one factory client that posts today is the OTLP exporter: when `OTEL_EXPORTER_OTLP_ENDPOINT` is set and the protocol is `http/protobuf` (the default is gRPC), its exports go through the named clients `OtlpTraceExporter`, `OtlpMetricExporter` and `OtlpLogExporter`, and the handler no longer retries them. The exporter retries on its own only when the experimental `OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY` is set (`in_memory` or `disk`; README of OpenTelemetry.Exporter.OpenTelemetryProtocol 1.18.0); otherwise a failed export is not sent again.
- **MSAL has no resilience handler (DOP-52).** Microsoft.Identity.Web's default `IMsalHttpClientFactory` hands MSAL the factory's default client, so the standard handler sat under the authorization-code redemption: a `POST` to `/token` that spends a one-time code. A retry, or the 10 s attempt timeout cutting a slow answer short, posted the code again and the sign-in failed with `invalid_grant`. The Web host registers its own `IMsalHttpClientFactory` (Singleton) over the named client `msal`, which takes the handler off with `RemoveAllResilienceHandlers()` (experimental, `EXTEXP0001`, suppressed on that line only). MSAL keeps its own retry: once on a 5xx ([MSAL.NET retry policy](https://learn.microsoft.com/entra/msal/dotnet/advanced/exceptions/retry-policy), [MSAL.NET with your own HttpClient](https://learn.microsoft.com/entra/msal/dotnet/advanced/httpclient)). Microsoft.Identity.Web's issuer check does not use the factory unless `AadIssuerValidatorOptions.HttpClientName` is set, and the OpenID Connect handler's backchannel is its own `HttpClient`; neither is touched. Without the handler, `msal` also has no 30 s total timeout and no circuit breaker: a hanging token endpoint holds a sign-in for at least `HttpClient.Timeout` (100 s), longer if MSAL retries after the timeout. `MsalHttpClientFactory` does not implement `IMsalMtlsHttpClientFactory`, so bound credentials (`UseBoundCredential`, mTLS) need that overload before they are turned on.

### Caching (2026-12-05)

No Redis at the start. `HybridCache` with its in-memory level only (stampede protection included); an out-of-process level can be added later without changing calling code ([HybridCache](https://learn.microsoft.com/aspnet/core/performance/caching/hybrid#cache-storage)). Learn: "For single-server applications with simple caching needs, in-memory caching might be sufficient" ([caching in .NET](https://learn.microsoft.com/dotnet/core/extensions/caching#hybrid-caching)). When the Web host runs on more than one instance: session affinity for Blazor circuits ([Blazor SignalR](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/signalr#use-session-affinity-sticky-sessions-for-server-side-web-farm-hosting)), a shared Data Protection key ring in Blob Storage protected by Key Vault, and, if user tokens are cached for on-behalf-of reads, a distributed token cache (SQL Server or Redis) ([Blazor with Entra](https://learn.microsoft.com/aspnet/core/blazor/security/blazor-web-app-with-entra#use-a-production-distributed-token-cache-provider)). Never cache secret values or redacted settings.

### Grids and large reads (proposed 2026-12-05, Sebs: "be careful with database calls, but we can be flexible"; corrected after the second review)

**Grid component: `QuickGrid`** (Microsoft, free, sorting, paging and virtualization built in) ([QuickGrid, .NET 10](https://learn.microsoft.com/aspnet/core/blazor/components/quickgrid?view=aspnetcore-10.0)). A third-party grid only if a real need appears that QuickGrid can't cover. Links use `?view=aspnetcore-10.0`: the unversioned page now shows .NET 11 features (URL-based paging and sorting, `InitialItemIndex`) that the .NET 10 package doesn't have.

| Case | How |
| --- | --- |
| Small list with a known limit (a few hundred rows at most, for example environments of a project) | Load once through the service, `QuickGrid Items="list.AsQueryable()"` (in memory, no EF) plus `Paginator`. No virtualization. If the service's limit is reached, the page says "showing the first N" instead of hiding rows silently |
| Large or unbounded list (audit log, change history, inventory) | `QuickGrid ItemsProvider=` calling an Application service: the server filters, sorts and returns only the requested rows; QuickGrid also needs the **total count** on every result. `Paginator` by default; `Virtualize="true"` only where scrolling is the better experience (Learn: don't combine virtualization with pagination) |
| "Buffer" while scrolling | `Virtualize="true"`: QuickGrid asks for the visible rows plus `OverscanCount` before and after (QuickGrid default 3; the standalone `Virtualize` component's default is also 3 in .NET 10, 15 in .NET 11) ([OverscanCount](https://learn.microsoft.com/dotnet/api/microsoft.aspnetcore.components.quickgrid.quickgrid-1.overscancount?view=aspnetcore-10.0)). Overscan is rendering, not a cache: scrolling back asks the provider again. The real buffer, if wanted, is a **block cache in the ItemsProvider** (see rules). `ItemSize` = the real row height, and every row must keep that constant height (no wrapping text) ([virtualization](https://learn.microsoft.com/aspnet/core/blazor/components/virtualization?view=aspnetcore-10.0#item-size)). `ItemKey="r => r.Id"` |
| Long feed read forward (activity, "load more") | Not QuickGrid: a plain list with a "Load more" button and keyset pagination (see below), no total count |

Rules:

- **No `QuickGrid.EntityFrameworkAdapter`** and no `request.ApplySorting(...)`: both need an `IQueryable`, and no `IQueryable` leaves Persistence. The `ItemsProvider` calls an Application service, which calls the repository with its projection.
- **Each `ItemsProvider` call runs in its own DI scope** (the per-operation scope runner, disposed with `await using` even when cancelled), so it gets its own `DbContext`. QuickGrid cancels the previous request when a new one starts, but cancellation is cooperative, so one shared context could still see two queries at once (Learn: `InvalidOperationException`, [QuickGrid and EF Core](https://learn.microsoft.com/aspnet/core/blazor/components/quickgrid?view=aspnetcore-10.0#multiple-concurrent-ef-core-queries-trigger-systeminvalidoperationexception)). `request.CancellationToken` goes all the way to `ToListAsync(ct)`. The runner copies the circuit user into `ICurrentUser` of the new scope, as for every operation.
- **Errors:** an exception escaping the provider is fatal to the circuit ([handle errors](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/handle-errors?view=aspnetcore-10.0#lifecycle-methods)). Let `OperationCanceledException` propagate (QuickGrid handles the cancellation of its own requests); catch anything else, log it, show an error message and return an empty result.
- **Every list is limited.** `GridItemsProviderRequest.Count` is `int?` (null means "unlimited"), so the repository applies a default and caps it (200) whatever the UI asks; a query without `Take` is a review finding ([limit the result set](https://learn.microsoft.com/ef/core/performance/efficient-querying#limit-the-resultset-size)). `PaginationState.ItemsPerPage` stays at or below the cap (otherwise the page shows fewer rows than the count promises).
- **Order is always fully unique** (the sort column plus `Id` last); otherwise pages skip or repeat rows ([pagination](https://learn.microsoft.com/ef/core/querying/pagination)).
- **Sorting from the UI is a closed list.** Each grid has an enum of sortable columns in **Domain**, next to its filter type (the repository interface takes it and Persistence sees only Domain). The Web layer maps `request.SortByColumn` (the column instance) and `request.SortByAscending` to that enum through a fixed table; an unknown column falls back to the default sort. Only columns in the enum have `Sortable="true"`; set `Sortable` explicitly on every column. The repository maps the enum to `OrderBy`; the UI never sends an expression or a column name string. Each enum value needs a supporting index (below), or it doesn't become sortable.
- **Filter input:** apply on Enter or after a short debounce (about 300 ms), not on every keystroke; each change means a new count and a new page query.
- **Offset or keyset:** `ItemsProvider` gives a `StartIndex`, so grids use `Skip/Take` (offset). Learn recommends keyset because offset reads every skipped row and shifts when rows change, but keyset can't jump to a page. So: offset for grids, keyset for forward feeds and for every background batch. Keyset with two keys is written expanded, `Sort > @s || (Sort == @s && Id > @id)` (`<` for a descending order): neither EF Core LINQ nor T-SQL supports the row-value form `(Sort, Id) > (...)`. Deep offsets stay cheap only if the list is narrowed (see the date window below).
- **Indexes:** one per grid query shape: equality filter columns first, then the sort column, then `Id`, in the same direction ([pagination: indexes](https://learn.microsoft.com/ef/core/querying/pagination#indexes), [index design guide](https://learn.microsoft.com/sql/relational-databases/sql-server-index-design-guide)). `INCLUDE` the projected columns only for hot grids.
- **Total count: not on every call.** Learn's sample runs `CountAsync` on every provider call; with virtualization that means a `COUNT` per scroll. The repository has a separate `CountAsync(filter)`; the grid component keeps the count for the current filter and runs it again only when the filter changes, on explicit refresh, or when a page comes back shorter than expected. No shared `HybridCache` for counts: the count depends on what the user may see, so a key without the user's visibility scope leaks numbers between users, and invalidation adds complexity for little gain.
- **Repository shape** (Domain types only):
  `Task<IReadOnlyList<TResult>> ListPageAsync<TResult>(AuditEntryFilter filter, PageRequest<AuditEntrySort> page, Expression<Func<AuditEntry, TResult>> selector, CancellationToken ct)` and `Task<int> CountAsync(AuditEntryFilter filter, CancellationToken ct)`, with `PageRequest<TSort>(int StartIndex, int? Count, TSort Sort, bool Descending) where TSort : struct, Enum`. One concrete filter type per aggregate in Domain, never a generic `TFilter`. The service exposes the same two calls (a page of DTOs, and the count); the grid component builds `GridItemsProviderResult` from the page and the count it keeps (see Total count), so a page call never runs a `COUNT`. **The visibility part of the filter is set by the Application service from `ICurrentUser`**, never received from the UI: the UI filter type has no user or scope fields. The earlier `ListByProjectAsync(pageSize)` is the "small list" shape (first N, no start index); a list that can outgrow N moves to `ListPageAsync`.

**Large background reads** (exports, sync, recalculations):

- **Never one giant query.** With `EnableRetryOnFailure`, EF buffers the whole result in memory even when streaming with `AsAsyncEnumerable`, and `ToList` then holds it twice ([buffering and streaming](https://learn.microsoft.com/ef/core/performance/efficient-querying#buffering-and-streaming), [connection resiliency](https://learn.microsoft.com/ef/core/miscellaneous/connection-resiliency)). Grid pages of at most 200 rows are unaffected.
- Process in **keyset batches by `Id`** (500 to 1000 rows; `Id` is the clustered key, so each batch is a range seek). Each batch gets a fresh scope and `DbContext` and is idempotent. The checkpoint (last `Id` processed) is saved **in the same transaction** as the batch's own writes when they go to the same database; otherwise the batch must be safe to repeat (see Idempotency).
- `Id > checkpoint` is right for a fixed snapshot (an export, a one-off recalculation). It is **not** a "new rows since last run" detector: IDENTITY values are assigned at insert and transactions commit in any order, so a lower `Id` can appear after the checkpoint passed it. Incremental work uses a status column or a job row per item instead.
- **Azure Resource Graph** (the inventory sync):
  - At most 1000 rows per page. The .NET SDK (`Azure.ResourceManager.ResourceGraph`, `TenantResource.GetResourcesAsync`) returns **one page** (`ResourceQueryResult`), not a pageable: the job loops, passing `result.SkipToken` back in `ResourceQueryRequestOptions.SkipToken` with the same query and scopes, and each page costs one unit of throttling quota (for example 15 queries per 5 seconds per user; read `x-ms-user-quota-remaining` and back off) ([throttling: pagination](https://learn.microsoft.com/azure/governance/resource-graph/concepts/guidance-for-throttled-requests#pagination), [GetResourcesAsync](https://learn.microsoft.com/dotnet/api/azure.resourcemanager.resourcegraph.resourcegraphextensions.getresourcesasync)).
  - No `$skipToken` when the query has `limit`, `take` or `sample`, or when every output column is `dynamic`/`null`: always project `id` (Learn's PowerShell reference says `id` is mandatory to get a token). Order by a unique column (`order by id asc`, or `order by x asc, id asc`): with a non-unique order, pages repeat or miss rows even when nothing changes ([paging results](https://learn.microsoft.com/azure/governance/resource-graph/concepts/paging-results)).
  - Resources created or deleted while paging still cause duplicates or gaps. The sync therefore **upserts by resource id** (duplicates absorbed) and deletes rows missing from Azure **only after a complete run** (a run that failed halfway deletes nothing). If the inventory grows large, Learn's hash partitioning (`hash(tolower(id)) % N`, partitions queried separately, each under 1000 rows and 16 MB) replaces the token loop.
  - The inventory is copied into SQL by a background job, and **grids read SQL, never Resource Graph directly**.
  - A resource group taken out of `Inventory:ResourceGroups` is removed by the job's last step, after the scans: its rows are deleted and a removal record (an `InventoryScans` row of kind `Removal`, completed, with the number removed) supersedes its last failed scan, so that line stops showing; a log line names the group, and the page shows "Removed N resources of rg-x" for the latest removal. The header's "last scan" skips removal records: they read nothing from Azure. The step is refused, deleting nothing and logging the code, when it would keep no rows (every group mistyped), when it would remove more than half of an inventory of 10 rows or more (the thresholds of the per-scan guard), or when there are 1000 groups or more (the counts may be incomplete). With an empty configuration the job stays idle; the step also refuses one, as a defence. A mistyped minority group is removed and comes back on the next scan once the name is fixed: the inventory is a copy, and nothing in Azure changes.
  - Group names compare ignoring case, as Azure does. The comparison runs in C# while the deletes run in SQL, so this assumes the database's default case-insensitive collation (Azure SQL's `SQL_Latin1_General_CP1_CI_AS`); a case-sensitive collation would make a group written in two casings look like two groups.
  - Every instance and slot on one database runs the job, but the job lease ("Job lease" under "Idempotency everywhere") lets only one run at a time (DOP-14). They must still share one `Inventory:ResourceGroups`: each run removes the groups its own configuration lacks, so two instances or a slot configured differently would delete each other's groups on alternate runs.

#### Corrections after the second (adversarial) review, 2026-12-05

| # | Item | Finding | Fix |
| --- | --- | --- | --- |
| 1 | Total count | "One COUNT per filter change" contradicted the shape: `Page` returned `TotalCount` on every call, and QuickGrid needs a count on every result (Learn's sample counts on every call) | Separate `CountAsync`; the component keeps the count per filter and refreshes it only on filter change, refresh or a short page |
| 2 | Count cache | `HybridCache` "keyed by the filter" without the user's visibility scope shares counts between users; staleness not handled | No shared cache for counts; count lives in the component |
| 3 | Visibility filter | "The filter includes what the user may see" let the UI build the visibility part | The service sets it from `ICurrentUser`; the UI filter has no scope fields |
| 4 | Keyset syntax | `WHERE (Sort, Id) > (last)`: row values aren't supported by EF Core LINQ nor by T-SQL | Expanded `Sort > @s OR (Sort = @s AND Id > @id)` |
| 5 | Sorting | No mapping from QuickGrid's `SortByColumn` to the closed enum; `ApplySorting` needs `IQueryable` | Web maps column → enum through a fixed table, unknown → default; `Sortable` explicit per column; no `ApplySorting` |
| 6 | Page size | `GridItemsProviderRequest.Count` is `int?` (null = unlimited); a silent cap breaks paging if `ItemsPerPage` > cap | Default + cap in the repository; `ItemsPerPage` ≤ cap |
| 7 | "Buffer" | `OverscanCount` was presented as the buffer; it only renders extra rows and scrolling back re-queries | Stated; real buffer = block cache in the ItemsProvider (**Sebs decides**, below) |
| 8 | Docs version | Unversioned QuickGrid links now show .NET 11 (URL-based paging/sorting, `InitialItemIndex`); not in .NET 10 | Links pinned to `aspnetcore-10.0`; no reliance on .NET 11 features |
| 9 | Errors | An exception in the ItemsProvider kills the circuit | Catch (except cancellation), log, show message, return empty |
| 10 | Virtualize details | Constant row height and `ItemKey` missing; Learn advises against Virtualize together with pagination | Added; `Paginator` is the default |
| 11 | Indexes | "Indexes match the ordering" ignored filter columns and user-selectable sorts | Equality filters, then sort column, then `Id`; each sortable enum value needs an index |
| 12 | Repository shape | Generic `TFilter` unbound; `PageRequest` sort key untyped; earlier `ListByProjectAsync(pageSize)` silently truncates | Concrete filter per aggregate, `PageRequest<TSort>`, `CountAsync`; first-N lists say "showing the first N" or move to `ListPageAsync` |
| 13 | Background keyset | Checkpoint vs batch writes not atomic; `Id > checkpoint` misses rows committed late | Checkpoint in the batch transaction; `Id` keyset only for snapshots, status/job rows for incremental work |
| 14 | Resource Graph SDK | SDK doesn't page by itself; `id` must be projected; non-unique `order by` repeats/misses; changes during paging cause gaps | Manual token loop with quota backoff, `order by id`, upsert by id, delete only after a complete run, hash partitioning if large |
| 15 | Filter input | Filter on every keystroke = count + page query per key | Enter or ~300 ms debounce |
| 16 | Claims verified as correct | QuickGrid `OverscanCount` default 3; `EnableRetryOnFailure` buffers even with `AsAsyncEnumerable`; Resource Graph 1000 rows/page, `limit`/`take` disable the token, quota per page | Kept |

#### Third review (check of fixes), 2026-12-05

Rechecked on Microsoft Learn pinned to .NET 10 / EF Core 10: QuickGrid (`OverscanCount` 3, `Virtualize` constant row height and "not with pagination", `GridItemsProviderRequest.Count` is `int?` with null = unlimited, URL paging and `InitialItemIndex` only in the .NET 11 moniker), `Virtualize` overscan 3 in .NET 10 and 15 in .NET 11, EF pagination (row values not supported in LINQ, fully unique order), retry buffering, Resource Graph paging (one page per SDK call, `$skipToken` rules, unique `order by`, 15 queries per 5 s, hash partitioning). Corrections 2–16 hold and are in the body.

| # | Item | Finding | Fix applied |
| --- | --- | --- | --- |
| 1 | Correction 1 leftover | The repository shape still said "the service returns `Page<TDto>(Items, TotalCount)`", which brings back a count per call | Service exposes a page call and a count call; the component builds the result with the count it keeps |
| 2 | Sort enum location | "Enum of sortable columns in Application" while `PageRequest<TSort>` is in the Domain repository interface and Persistence references Domain only: it would not compile | Enum lives in Domain next to the filter (Web sees it through Application, like `Status` in DTOs) |
| 3 | Keyset direction | The expanded form shows `>` only; grids and feeds here sort descending | "`<` for a descending order" added |
| 4 | Typed IDs (outside this section) | 17's projections line and 18 (gap 3, IDs row "Open: typed IDs or plain `int`", sprint step 4) contradicted the "plain `int`, no wrappers" decision | Reworded to plain `int`; R2 history kept |
| 5 | Consistency with the rest of 17 | Per-operation runner, `ICurrentUser`, `IServiceScopeFactory` limit, HybridCache scope, idempotent batches and upsert: consistent | — |

**Needs Sebs's decision:**

- **A. Date window on heavy grids** (audit log, change history): open with a default window (for example the last 30 days, changeable). It bounds the `COUNT` and the deepest `OFFSET`; without it both grow with the table.
- **B. The "buffer"**: (1) only `OverscanCount` (simplest, one small query per scroll step), or (2) a block cache in the ItemsProvider: fetch aligned blocks (for example 100 rows) and keep the last 2–3 blocks of the current filter in the component, so scrolling back and small scrolls cost no query; costs a little circuit memory per open grid. Recommendation: (2) only for virtualized grids, (1) for paginated ones.
- **C. Page in the URL** (shareable links, back button): .NET 11 QuickGrid does it built in; on .NET 10 it's manual (Learn's "return to the same page" pattern). Wait for .NET 11 or build it now.

### Base of every entity and auditing

Three layers, each with its own job (Sebs, 2026-12-05; proposed, built from Learn):

| Layer | What | How |
| --- | --- | --- |
| 1. Base columns on every entity | `Id` (`int IDENTITY`), `CreatedAtUtc`, `CreatedByUserId`, `ModifiedAtUtc?`, `ModifiedByUserId?`, `Version` | An `AuditableEntity` base class in Domain with private setters. A stateless `SaveChangesInterceptor` fills them from the current user and `TimeProvider` ([interceptors](https://learn.microsoft.com/ef/core/logging-events-diagnostics/interceptors#savechanges-interception)); the "current user" interface lives in Domain because Persistence references Domain only. `Users` table: `int` key plus the Entra object ID (`uniqueidentifier`, unique index); the `...ByUserId` columns are FKs to it |
| 2. Row history | Previous versions of each row | **Temporal tables** (`IsTemporal()`) on mutable tables (projects, environments, settings): query any point in time and restore deleted rows ([temporal tables](https://learn.microsoft.com/ef/core/providers/sql-server/temporal-tables)). **Updatable ledger** on sensitive tables (approvals, Admin settings, allow list, roles): history plus tamper evidence; both can be combined ([updatable ledger](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-updatable-ledger-tables)) |
| 3. Business audit log | Who did what, on which resource, when, result, trace id, approved bundle hash | `AuditEntries` as an **append-only ledger** table, written explicitly by the services in the same transaction as the change. The interceptor is not the audit: Learn says its sample "is not intended to be a robust auditing solution" |

Not on every entity: `IsDeleted` (only where needed; temporal history already keeps deleted rows) and a tenant column (one installation). Ledger cautions from Learn: data can't be deleted and dropping a table only renames it; only nullable columns can be added later ([ledger limits](https://learn.microsoft.com/sql/relational-databases/security/ledger/ledger-limits)).

- **SQL and C# follow Microsoft's best practices, checked in Microsoft Learn** (through the Microsoft Learn MCP) and cited by link in the docs and ADRs. A conventions document built from Learn is in progress.

## UI component library (Sebs, 2026-12-05)

- **Microsoft Fluent 2** ([fluent2.microsoft.design](https://fluent2.microsoft.design/)) through **Fluent UI Blazor 5.1** (`Microsoft.FluentUI.AspNetCore.Components`, MIT), in `Web.UI` and the Web host. Version pinned in `Directory.Packages.props`; release notes read on every upgrade.
- **Themes:** Dark (Fluent colours, default) and Dark DS (Decasoft: warm graphite neutrals, sand accent `#e8d2a6`, dark ink on brand fills), chosen by the user. Light is built and kept working but not offered. Colours come only from Fluent alias tokens; theme values live in one stylesheet in the host.
- **Status colour:** "needs attention" states (awaiting approval, pending change, medium risk) are the warning badge with only its ⚠ icon red; red is reserved for failures, denials and high risk.
- **Grid:** QuickGrid stays (see "Grids and large reads"), styled with Fluent tokens; `FluentDataGrid` only if a real need appears.
- **Static SSR pages** (AccessDenied, SignedOut, Error, NotFound): the stylesheet and tokens only, no interactive components. They render through their own plain layout (or a shell that branches on render mode), never through the Fluent shell; today `Routes.razor` makes `MainLayout` the default layout and `NotFound` declares it.
- **Component injection, widened for Fluent:** app components never derive from `FluentComponentBase`, which injects `IServiceProvider` and `IJSRuntime` ([source at v5.1.0](https://github.com/microsoft/fluentui-blazor/blob/v5.1.0/src/Core/Components/Base/FluentComponentBase.cs)): that is the service locator invariant 8 forbids, and `ComponentInjectionTests` rejects it through inherited `[Inject]` properties. They use Fluent components by composition. The only Fluent base class allowed is `FluentDialogInstance`, which brings `IFluentLocalizer` and nothing else. Besides the operation runner, `NavigationManager` and `ILogger<T>`, components may inject the UI-only Fluent services `IDialogService`, `INotificationService` and `IThemeService`; never `IServiceProvider`, never `IJSRuntime` directly, never a service with data or Azure access. "Enforced by architecture tests" below still states the narrower rule; the app-shell ticket widens `ComponentInjectionTests` to exactly this.
- Invariant 9 holds for every Fluent component: no `MarkupString` over Azure or user text. `data-testid` stays on host elements.
- **Planned, each only with its ticket:** DOP-55 "Pending for N h" age text on waiting items (off by default, 24 h); DOP-56 configurable red count in the nav (low priority).
- How to apply it: the `fluent-ui` skill (`.claude/skills/fluent-ui/`).

## Decided by Sebs (2026-12-05)

Clean Architecture with SOLID; repositories never know DTOs or ViewModels; `AsNoTracking` by default; no lazy loading; projections passed in by the service for reads and writes; Scoped by default, Singleton and Transient only for special cases.

## Enforced by architecture tests

Project references as in the table; components take no constructor parameters and inject only the operation runner, `NavigationManager` and `ILogger<T>`; the `SignedIn` policy is used only by the layout; no `*Dto` or ViewModel type in Persistence; no reference to `Microsoft.EntityFrameworkCore.Proxies`; no `Include` outside `GetForUpdate*` methods; the agent host has no write ports; no Singleton depends on a Scoped service; every non-Scoped registration carries its reason; only the two operation runners use `IServiceScopeFactory`; pages and components never use `IBackgroundOperationRunner`.

Build files (DOP-47), for each production project, asked of MSBuild with the project alone in Release (`dotnet msbuild`, about 1 to 2 s per project): every source file and additional file the compiler gets, and every `Compile` and `ProjectReference` item, lies under `src/` or `hosts/`; every assembly and analyzer it gets, and every `Reference` (with its `HintPath`), `ReferencePath` and `Analyzer` item, lies under `src/`, `hosts/`, the NuGet packages folder or the installed .NET SDK; every imported file lies under `src/` or `hosts/`, is the root `Directory.Build.props`/`.targets` or `Directory.Packages.props`, or comes from the NuGet packages folder or the .NET SDK, and MSBuild SDKs resolve only from the .NET SDK; paths compare ignoring case on Windows and exactly elsewhere. Read as text, no imported repository file declares a `Target` or `UsingTask`, names a property the check sets, reads `System.Environment`, reads a property a solution build or a publish sets (`BuildingSolutionFile`, `CurrentSolutionConfigurationContents`, `Solution*`, `_IsPublishing`, `DeployOnBuild`), or reads a property no build file defines (only the environment or the command line can set it; NuGet's generated `obj/<project>.nuget.g.props` and `.targets` are exempt from this last rule); and no `Directory.Build.rsp` sits between the project and the root. Not covered: what the build files of a NuGet package or of the .NET SDK do; a property the .NET SDK defines whose value differs between this evaluation and a solution build or a publish (`Platform`, for example); a property passed with `-p` on the CI command line (today only `-c Release`); a condition on whether a file exists; and the case rule on Windows, where `SRC/` and `src/` are the same folder (its test runs only on Linux, which CI uses).
