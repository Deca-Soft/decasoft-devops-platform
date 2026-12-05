---
name: requirements
description: >-
  Writing, splitting or reviewing an acceptance criterion for DevopsApp: stating the problem in the
  terms of whoever has it, writing "done when" lines somebody else can check without reading the
  implementation, one assertion each, naming what is out of scope, telling a ticket that is two tickets
  from one that is not, and recording an open question for Sebs instead of resolving it by assumption.
when_to_use: >-
  A criterion for a Jira DOP ticket, an ADR or a plan is being written or judged. Not for a ticket's
  shape, its size or which parts it earns a heading for: use ticket-writing.
---

A requirement is a statement someone can build against and someone else can check. Anything else is a
wish with a ticket number.

### Shape

State **the problem in the terms of whoever has it** (a developer requesting infrastructure, the DevOps
approver, Sebs running the platform), not the solution dressed as a problem: that is a decision
smuggled past the person entitled to make it. State **what is true today**, cited: a current behaviour
nobody established gets argued about rather than built. And state **what is out of scope**, always,
even when the answer is "nothing".

### Criteria that work

- Written as observable behaviour: "a request whose approver is its requester is refused, and the
  refusal names the rule". Not "approvals should be validated".
- Checkable without reading the implementation, by the check the line names: a test and its suite, a
  command, a behaviour in the browser, or an artifact.
- One assertion each. A criterion joined by "and" is two criteria, and half of it will ship.
- Free of solution detail unless the solution is the requirement (a decided rule in
  `docs/17-code-architecture.md` or `CLAUDE.md` can be).

### Sizing and splitting

One ticket per independently shippable change. If a ticket cannot be described without "and" at the
top level, it is more than one ticket. Cut where a partial delivery would still be worth having, never
along layers: "the Persistence half" is not a delivery anybody can check.

The exception is a wide refactor whose blast radius crosses the solution and where no vertical slice
lands green. Sequence it as expand, migrate the call sites in batches each blocked by the expand, then
contract. `CLAUDE.md` ("Working process", refactors) says what comes before the first code change.

When an estimate turns out wrong by more than about twice, that is information about the ticket, not
the estimate. Say so and re-scope rather than absorbing it quietly.

### Honesty about gaps

An unanswered question is part of the requirement. Record it as a question with Sebs named as the one
who decides, rather than resolving it by assumption: an assumption written as a requirement looks like
a decision, and nobody will know to revisit it. When Sebs answers in a ticket comment, `CLAUDE.md`
("Working process", step 1) says what that answer is; read the comments before asking again.

### When not to use this skill

This is the criterion, not the document around it: how much ticket the work earns, which parts it has
and the dimensions a change crosses are `ticket-writing`. Once a ticket is agreed and the work is to
build it, re-deriving its criteria reopens a decision somebody already made. Prose written to be read
rather than built against (a handoff, a doc, a bridge message) is `technical-writing`.
