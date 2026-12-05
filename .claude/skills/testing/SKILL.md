---
name: testing
description: >-
  Tests in DevopsApp with MSTest 4 on Microsoft.Testing.Platform: which suite a test belongs in, naming
  it after the behaviour, asserting the observable outcome with MSTest's own assertions and hand-written
  fakes, the LocalOnly mechanism, running the suites, judging tests somebody else wrote, and classifying
  a failure before proposing a fix.
when_to_use: >-
  Adding, changing, running or judging tests under tests/, or when a red run needs explaining.
paths:
  - "tests/**"
---

The testing levels and tools are decided in `docs/17-code-architecture.md` "Testing" and
`docs/18-architecture-gaps.md` "Testing strategy"; the commands and the current baseline are only in
`CLAUDE.md` ("Build and test"). For MSTest API details (assertions, attributes, lifecycle, conditions)
use the `dotnet-test` plugin skills (`writing-mstest-tests`, `run-tests`).

### Tools

MSTest 4 with its own `Assert` API (`Assert.AreEqual`, `Assert.HasCount`, `Assert.ThrowsExactly...`).
**No xUnit, no FluentAssertions, no Moq or other mocking library, no EF Core in-memory provider**: fakes
are hand-written classes honouring the real contract, time comes from `FakeTimeProvider`, and anything
about a query runs against real SQL. The in-memory provider answers nothing about SQL Server.

### What a test is for

A test pins behaviour somebody would notice breaking. Assert the observable outcome (the result, the
state the entity moved to, which call was refused, what the projection returned), not the shape of the
implementation. A test mirroring the code changes whenever the code changes and catches nothing. Cover
the failure path as well as the success path: the hostile input, the stale `ExpectedVersion`, the wrong
role, the duplicate delivery.

Name a test after the behaviour, in its neighbours' style: a PascalCase sentence such as
`TheSameEventDeliveredTwiceIsRecordedOnce` or `ADuplicateKeyOnSaveCountsAsAlreadyRecorded`. Test classes
are `sealed` with `[TestClass]`; arrange, act, assert separated by blank lines; a message argument on an
assertion only when it explains why.

### Where a test belongs

See `references/suites.md` when a test is added, moved, or judged for being in the wrong suite.

### Running

See `references/running.md` before running a suite or reading a run's result.

### Classifying a failure

Say which of these it is before proposing a fix:

- The change is wrong.
- The test encoded an assumption the change deliberately broke.
- The environment is missing something (no SQL Server, no Azure sign-in, no Docker, a variable unset):
  name it; the fix is the environment, not the test.
- The test is flaky: timing, ordering, or state shared across tests (a static, a shared database).

Never "fix" a test by weakening the assertion, deleting the case, or adding `LocalOnly` to get it out of
CI. A failing test that is right about the code is the suite's most valuable output. A test asserting a
denial (a requester refused approval, a scope check, a hostile value rejected) describes a security claim
and is never weakened to make a change pass.

### When not to use this skill

Do not invent tests for work that produces no code (a plan, an investigation). Judging tests somebody
else wrote is in scope.
