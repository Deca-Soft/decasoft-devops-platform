---
name: ef-core
description: >-
  EF Core 10 on Azure SQL in DevopsApp: where EF may exist, repositories that take the service's
  projection, AsNoTracking reads and tracked projections for writes, Include only for whole collections,
  the app-managed Version concurrency token, int IDENTITY keys and retry-safe inserts, entity
  configurations, paging and N+1, the unit of work, and adding and applying migrations.
when_to_use: >-
  Touching Infrastructure.Persistence, a repository interface in Domain, a projection in Application, an
  entity's persisted shape, or a migration.
paths:
  - "src/Decasoft.DevOpsPlatform.Infrastructure.Persistence/**"
  - "src/Decasoft.DevOpsPlatform.Domain/**/I*Repository.cs"
  - "src/**/*Projections.cs"
---

The decided rules are `docs/17-code-architecture.md` ("Repositories and services", "Database",
"Grids and large reads") and `docs/20-conventions-from-learn.md` §§1–4; `CLAUDE.md` lists them as
invariants. This skill is how to apply them.

### Where EF Core is allowed to exist

Only in `Infrastructure.Persistence`, which references Domain only. `DbContext`, `DbSet` and
`IQueryable` never appear in Domain, Application or Web.UI: a caller in another layer deciding what SQL
runs is the whole boundary gone. `PlatformDbContext` is `internal`; the compiler keeps DTOs out.

### Reading

- The repository owns the filter, the service owns the shape: a read method is generic over `TResult`
  and takes an `Expression<Func<Entity, TResult>>` from the service; it runs
  `AsNoTracking().Where(...).OrderBy(...).Take(...).Select(selector)`. The repository never names a DTO.
- No `Include` on reads. Navigations inside the selector (`r.Versions.Count`) are fine.
- A read selector whose result type is or contains an entity is rejected (type check plus test): an
  untracked entity loses every change silently.
- Projections hold only property access and constructors, never `ToDto()` or other methods. Each one has
  a test against real SQL proving it translates.
- Every list has a capped `Take` and a fully unique order (sort column, then `Id`). Grids use offset
  paging; feeds and background batches use keyset, written expanded (`Sort > @s || (Sort == @s && Id > @id)`).
- Watch for N+1: a loop that touches a navigation or calls a repository per item is one. For lists that
  grow (audit, history, inventory), inspect the SQL that runs.

### Writing

- `GetForUpdateAsync<TResult>` runs `AsTracking()` with a projection that returns the entity itself plus
  the facts the rule needs, in one query. `Include`, or projecting the full child list, only when the rule
  needs the whole collection. Never return single children of a tracked collection: EF fills the
  navigation with what it loaded and the aggregate believes it has fewer children than it does.
- Entity methods never read collections that may not be loaded; facts come as parameters or root counters.
- Every aggregate method (exceptions: docs/17 "Concurrency"), including adding a child, increments the app-managed `int Version`, configured
  as the concurrency token; commands carry `ExpectedVersion` and the entity compares it. A plain
  `RowVersion` is not enough: adding a child does not touch the root row.
- Repositories add and remove but never save; the Application service owns the unit of work.
- Inserts that a retried commit could duplicate go through `IUnitOfWork.ExecuteInTransactionAsync`,
  which runs the whole operation again after a lost commit (no `verifySucceeded`). The operation first
  looks up its client-created key (unique index, never the IDENTITY `Id`) or returns from a state it
  already reached; the key counts as done only for the same command (same action, subject and person, and a
  row found by its key matching the command), and another command's key is refused. A lone `SaveAsync` or
  bulk statement (`ExecuteUpdate`, `ExecuteDelete`) is run again on its own by the execution strategy, so it
  stays only where that repeat is harmless (or in a test seam the job never calls), on the closed list in
  docs/17 "Idempotency everywhere" that `LoneWriteTests` checks.
- Async EF methods only, `CancellationToken` passed down. `SaveChanges` (sync) throws by design.

### Modelling

See `references/modelling.md` when an entity, configuration, key, index, relationship, concurrency token
or seed data changes, or a repository is added.

### Migrations

See `references/migrations.md` when a migration is added, edited or applied. The commands are in
`CLAUDE.md` ("Build and test").

### When not to use this skill

Code that never touches the model has nothing here to reason about. When the question is the SQL that
actually ran rather than the model that expressed it (a plan, an index, a lock), say so and look at the
SQL (logged locally, or `ToQueryString()` in a test): inferring the statement from the model is guesswork
wearing a citation.
