---
name: review-findings
description: >-
  How to review a DevopsApp change and write findings: locating a defect at a file and line, citing the
  evidence that makes the claim true, stating the consequence, keeping severity separate from
  confidence, sweeping the family of a defect rather than the single instance, telling a defect the
  change introduced from a pre-existing one, leaving settled style alone, and giving a merge verdict
  that names what was not checked.
when_to_use: >-
  The change is written and the question is whether it is safe to merge into main. Preloaded by the
  code-reviewer agent; also useful when judging a diff by hand.
---

### What a finding is

A finding names a concrete defect at a concrete location and says what happens because of it:

- **Location**: file and line, from the diff or the file you read. Not "the service layer".
- **Evidence**: the code that makes the claim true, quoted or cited. If you could not find it, you do
  not have a finding; you have a question.
- **Consequence**: what breaks, for whom, under which input. "This is not ideal" is not a consequence.
- **Severity**: how bad the consequence is if it happens.
- **Confidence**: how sure you are that it does. Keep the two separate: a low-confidence,
  high-severity finding is worth raising, and saying so makes it useful rather than alarming.

### What to look for first

Trust boundaries, in this order: input that crosses one (a form, an Azure response, a queue message,
model output); authorization checked in one service method and not its sibling; an invariant asserted in
the constructor and bypassed by a second construction path; an error handled in one branch and swallowed
in another; concurrency on shared state (a circuit-scoped service, a shared `DbContext`); anything whose
failure mode is silence.

Then this repository's invariants: the list in `CLAUDE.md` ("Invariants"), detailed in
`docs/17-code-architecture.md`. Each breach is a defect, not a preference. The ones a diff breaks most
quietly:

- a DTO or ViewModel reaching Persistence; an `IQueryable` leaving it;
- `Include` on a read, or single children of a tracked collection returned by `GetForUpdate*`;
- a read selector that returns an entity (or wraps one);
- a list without `Take`, or with an order that is not fully unique;
- a write without `ExpectedVersion`, or an aggregate method that does not bump `Version` (exceptions: docs/17 "Concurrency");
- an insert or call that is not safe to retry or repeat;
- `IServiceScopeFactory` outside the per-operation runner and the job worker; a Singleton holding a
  Scoped service; an optional or defaulted security port;
- `MarkupString` over text from Azure or users;
- `DateTime.Now`/`UtcNow` instead of `TimeProvider`;
- a secret, token, connection string or prompt body in a log, exception message or signature.

When you find one defect, look for its siblings. Defects arrive in families: the same mistake in the
second call site, the same missing check in the neighbouring service. Report a family as one finding,
with the other places as its siblings.

### Where a defect came from

A defect is the change's when the change added or altered the code at fault, or broke code it did not
touch (a caller of a method it changed). It is pre-existing only when it was already on the base
revision and the change neither added nor worsened it; say what shows that. Report a pre-existing
defect, labelled as one, rather than leaving it out or charging it to the change, and never use the
label to soften a defect the change caused.

### What to leave alone

- Style the repository has settled; the build already enforces code style. Match the surrounding file.
- Rewrites presented as findings. "I would have structured this differently" is not a defect.
- Speculation about code you did not read.

One exception to leaving style alone: flag every new or changed comment that restates the code, narrates
history, summarises an obvious member, cites a doc nobody needs at that line, or runs past two lines. A
comment belongs only where the code alone would mislead. Group them in one finding with every location;
it is fixed in the same round, never deferred to a ticket (`CLAUDE.md` invariant 15).

Noise is not free: a review with twenty findings, fifteen of them preference, gets the other five skimmed.

### Verdicts

Say plainly whether the change is safe to merge into `main`. If a single finding blocks it, say which.
Say which commands you ran (a search is not a verification) and whether `LocalOnly` tests ran. If you ran
out of budget before checking something that would change your verdict, say what you did not check; an
honest gap is worth more than an implied all-clear.

### When not to use this skill

This produces findings about a change that already exists. It is the wrong lens for deciding what to
build, and for fixing what you found: the worth of a second reader comes from not having written the
code, and it is gone the moment the reviewer edits it.
