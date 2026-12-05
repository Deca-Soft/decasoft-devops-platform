---
name: code-reading
description: >-
  Investigating existing DevopsApp code to answer what is there today: following a call path from a
  Blazor page through the Application service and the repository to the DbContext, or through a port to
  an Azure adapter, citing file and line for every claim, reading tests, migrations and comments as
  evidence, separating what the code does from what it is supposed to do, changing nothing, and
  stopping with the gaps recorded.
when_to_use: >-
  The question is what the code does today, before anybody has proposed a change to it. Preloaded by the
  investigator agent.
---

### The output is evidence, not impression

Every statement about what the code does carries the file and line it came from. A claim you cannot
cite is a hypothesis, and must be labelled as one. "Ingestion seems to skip duplicates" is worthless
next to "`ChangeFeedIngestion.RecordAsync` treats a `DuplicateKey` `DomainException` on save as already
recorded (`ChangeFeedIngestion.cs:82`), and the batch still completes the message (`:51`)" (as of 2026-12-05).

### How to find the thing

1. Start from a name that must exist: a page route, a `TestIds` value, a service method, a DTO, an
   entity, a column, an options section, a log message.
2. Follow the call path in the direction the data moves, and record the seams you cross. In this
   repository they are:
   - page or component (`src/Decasoft.DevOpsPlatform.Web.UI`, ViewModels and mappers) →
     Application service (`src/Decasoft.DevOpsPlatform.Application`, DTOs, projections, ports) →
     repository interface (`src/Decasoft.DevOpsPlatform.Domain`) → repository and configuration
     (`src/Decasoft.DevOpsPlatform.Infrastructure.Persistence`) → `PlatformDbContext`;
   - Application port (for example `IInventoryReader`, `IChangeFeed`, `IPreviewService`) → adapter in
     `src/Decasoft.DevOpsPlatform.Infrastructure.Azure`;
   - wiring: each layer's `DependencyInjection.cs`, then the host's `Program.cs` under `hosts/`
     (Aspire `AppHost` and `ServiceDefaults` for local orchestration).
   The seam is usually where the answer is.
3. Read the tests (`tests/`). They state intended behaviour more directly than the implementation, and
   a missing test is itself a finding about how well understood the area is.
4. For anything persisted, read the entity configuration and then the migration that created the column.
5. Read the comments: they often cite the doc or Learn page behind a choice. Use `git log` on the file
   when a shell is available and the code looks deliberate but strange.

### Distinguish four things, and label which you are giving

- **What the code does**: cited.
- **What the code is supposed to do**: from `docs/17-code-architecture.md`, `docs/18-architecture-gaps.md`,
  `CLAUDE.md`, a test or an ADR, cited. `CLAUDE.md` ("Traps") names documents known to be out of date.
- **Where those two differ**: the most valuable output you can produce.
- **What you did not check**: the second most valuable, and the one most often left out.

### Do not change anything

Investigation answers "what is there today". A file edited during the investigation makes the answer
untrue, and the next reader cannot tell which observations predate the edit. That includes a formatter,
a generator or a build that writes into the tree. Never open secret files or quote setting values.

### Stopping

Verify the things that would change the conclusion, not everything you could check. About three
quarters through, stop reading and write what you have, recording the gaps. A shorter honest answer
beats a thorough one that never arrives.

### When not to use this skill

This answers "what is there today", so it is the wrong lens once a change has been written and the
question is whether it is safe to merge (that is `review-findings`). It is also the wrong lens while
implementing, because it forbids editing.
