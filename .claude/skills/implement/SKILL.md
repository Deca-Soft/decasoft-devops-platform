---
name: implement
description: >-
  Implement an approved plan, ADR or described change on a branch cut from main, verify it with the
  commands in CLAUDE.md, run the review rounds, then commit, push and open the PR, reporting every
  deviation and the real verification numbers.
when_to_use: >-
  A ticket or agreed change is ready to build: the main session runs it (Sebs may also type /implement).
argument-hint: "[plan or ADR path, or a description of the agreed change]"
---

Implement this:

$ARGUMENTS

## Before any edit

1. Start from a Jira DOP ticket (create it first if there is none, with `ticket-writing`). If the argument is a path, read it. If
   what to build is still open (no agreed plan, competing options), stop and ask Sebs rather than choosing.
2. Read `CLAUDE.md`: invariants, implementer rules, git rules and traps.
3. Cut the branch from a freshly fetched `main` in a worktree of its own, so other work in the main
   checkout is never switched out from under it:

   ```
   git fetch origin
   git worktree add -b <branch> ..\DevopsApp-wt\<branch-folder> origin/main
   ```

   Never work on `main` directly. Name it `feat/DOP-<n>-<slug>` or `fix/DOP-<n>-<slug>`; no OK needed.
   Brief the implementer with the worktree's absolute path, and remove the worktree once the PR merges.
4. Delegate the unclear parts of "what does this touch" to the **investigator** agent (or `/investigate`)
   before writing code, not after.

## The work

Delegate to the **implementer** agent. It loads `dotnet`, `ef-core` and `testing` as the change needs,
edits only the files the plan implicates plus their tests, and declares every deviation.

## Verify

Run the build and test commands from `CLAUDE.md` ("Build and test"), exactly as written there, yourself,
after the implementer reports. Compare with the baseline stated there. Never report a run that did not
happen. Run the SQL `LocalOnly` tests when the change touches persistence; the Azure and Claude ones
only when Sebs asks.

## Then review, commit and open the PR

Run the review rounds of `CLAUDE.md` ("Working process") through `/review-change`; findings go back to
the same implementer by message, or to a fresh one under `CLAUDE.md` rule 4. When a round is clean, commit on the feature branch, push it and open
the PR with its `GATE:` line (`CLAUDE.md` "Git"). Report to Sebs:

- the branch and the PR
- what was built, in three sentences
- every deviation from the plan, with why
- the verification numbers, and anything that could not be verified
