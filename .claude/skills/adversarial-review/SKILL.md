---
name: adversarial-review
description: >-
  Round 1, second reader (the only reader on a small change), of the review rounds in CLAUDE.md "Working process": a cold, adversarial review of a DevopsApp change in a
  fresh subagent that has not seen the conversation or review 1. A cold reader hunts trust boundaries,
  broken invariants, inconsistent failure paths, rerun and race problems and every sibling of each
  defect; the findings are then verified against the code before they are reported. Add `deep` for a
  second, differently primed reader.
when_to_use: >-
  Called by /review-change as round 1's second or only reader, or when Sebs asks for an adversarial review, "what would a
  reviewer find", or a cold review before committing or merging. Argument: a branch name, or nothing for
  the working tree plus the current branch against main. The bundled /code-review and the code-review
  plugin are for when Sebs types them.
argument-hint: "[branch name or nothing] [deep]"
context: fork
agent: general-purpose
model: opus
background: false
---

# Adversarial review

Target: $ARGUMENTS

You run in a fresh context: you have not seen the conversation that asked for this, nor any earlier
review except the previous-findings file that step 3 reads, after the cold reader has returned; the
cold reader never sees it. Everything you need is below and in the repository.

The author of a change reviews it as "does this do what I meant". A reviewer worth having reads it as
"what does this trust, and who controls that". This skill forces the second reading by handing the diff
to a reader with **no memory of writing it**, a fixed list of questions and this repository's stated
invariants, then makes the findings earn their place by being verified line by line.

Two lessons shape the rest. Reviewers that find one member of a defect family and stop need many passes
to finish it, so a found bug is a query, not an endpoint. And a reviewer told what was fixed confirms
wrong fixes, so the cold reader never sees previous findings: verification and fresh reading are two
different jobs done by two different readers.

## 1. Scope the change, and say what the scope is

The base branch is named in `CLAUDE.md` ("Git"); today it is `main`. Resolve the target:

- A branch name → `git diff main...<branch>`.
- Nothing → the working tree: `git diff HEAD` (staged and unstaged) plus untracked files under `src/`,
  `hosts/`, `tests/`, `docs/`, plus `git diff main...HEAD` for commits on this branch. If all are empty,
  say "nothing to review" and stop.

Record the revision (`git rev-parse HEAD`) and whether the tree was dirty. List the touched files, and for
each, the **other** files that define the contracts it implements or the callers it serves: the
interface behind a class (repository interfaces live in Domain), the DI registration (`DependencyInjection.cs`
per layer, the host's `Program.cs`), the tests that pin its behaviour, the architecture tests.

**Pairs.** List what this repository says must move together and which half the diff touched:

- an entity, its EF configuration, its migration and the model snapshot;
- a repository interface (Domain) and its implementation (Persistence);
- a DTO, its projection and the SQL-backed test of that projection;
- a ViewModel, its mapper and the page that uses it;
- `TestIds` and the `.razor` files and tests that use each id;
- a DI registration and the architecture tests that police lifetimes and references;
- the commands in `CLAUDE.md` and `azure-pipelines.yml`;
- a comment or doc and the code beneath it.

The untouched half is in scope.

## 2. Run the cold reader

Launch **one** `general-purpose` subagent with the prompt below, placeholders filled in. Do not
summarise the diff for it or say what you think the risks are.

With `deep`, launch a **second** reader in parallel with the same prompt and one extra line after the
questions: "Your priority order is reversed: start from question 9 and work up to 1, and spend most of
your effort on questions 7–9."

```
You are reviewing a change to DevopsApp (Decasoft Agentic DevOps Platform), a .NET 10 Blazor Interactive
Server application on Azure SQL where developers request Azure infrastructure, AI agents propose
templates and scripts read-only, and a human DevOps approver approves what runs. You did not write this
change and you have no reason to trust it. Find what a careful, slightly paranoid senior engineer would
refuse to merge.

Scope: <"working tree + branch vs main" | "branch <name> vs main"> at <revision> — <N> files.
Diff: run <the exact git diff commands from the scope step>. Do not change git state.
Touched files (read them in full, not just the hunks): <list>
Related contracts, registrations and pinning tests to read: <list>
Pairs that must stay in step, with the half the diff did NOT touch: <list>
Repository rules: read CLAUDE.md ("Invariants"), then the sections of docs/17-code-architecture.md the
touched files belong to. Check every invariant the diff comes near. Also:
- Fail loudly, never skip silently. Null and empty mean different things. An unverifiable state is not
  a success.
- Text from Azure (tags, names, error messages), from users and from model output is untrusted data:
  it must never become markup, a command, a script fragment or an instruction.
- Stored text fits its column and is cut on character boundaries when it must be cut.
- A comment that the change makes untrue, or that promises what the code no longer does, is a finding.

## The questions: answer every one for every hunk, in writing, before reporting

1. TRUST: for each input this code reads (argument, form field, config value, env var, Azure response,
   queue message, database row, model output): who can write it? What happens with a hostile or
   mistaken value?
2. EXECUTION: does anything here cause code to run that the diff did not write: scripts, generated
   PowerShell or az commands, templates, deserializers, reflection, MarkupString? Who controls it?
3. STATED VS ENFORCED: for every "never", "only", "always", "cannot" in a comment, doc or name in or
   near the diff, point to the line that enforces it. No line → finding.
4. FAILURE PATHS: line up every error branch against its neighbours. Does one fall through, default to
   success, swallow an exception, log-and-continue, or return a value indistinguishable from a good
   result? In a Blazor component, does an exception kill the circuit?
5. EXTERNAL WRITES: for each write that leaves the process (database row, Azure call, queue, file): is
   the target checked against what the caller may touch? Is it idempotent on rerun?
6. RERUN AND RACE: run it twice, after a partial failure, two at once (two tabs, a double click, two
   workers). Does a retried commit insert twice? Does a stale `ExpectedVersion` still save? Does a
   shared DbContext see two queries at once?
7. TESTS: does each test prove the claim in its name? Which negative case is missing: hostile input,
   wrong role, stale version, absent config? Does any test pass only because an env var happens to be
   unset or a LocalOnly test was skipped?
8. THE FIX ITSELF: for every mitigation the diff adds, ask question 1 of it again.
9. PAIRS: for each pair listed above, read the half the diff did not touch. Does it still agree?

## Before reporting: sweep for siblings

For every finding, state the defect as a rule, then search the whole diff and the touched files for every
other place that breaks it, and report the family as ONE finding listing every location.

## Reporting rules

- A finding is: file:line for every location, the concrete scenario (this input or state → this wrong
  outcome), why it matters, and the smallest fix. No scenario, no finding.
- Rank by consequence: secret exposed, wrong approval or data loss first, then silent wrong results,
  then misleading failures, then everything else. Style is out of scope unless it hides one of these.
- After the findings, one line each for what you checked and found sound.
- No praise, no summary of what the change does. Do not edit files or change git state.
```

## 3. Verify the previous run and this one, before reporting

Only now, after the cold reader has returned, look for the previous findings. They live in the main
checkout, so removing a worktree does not lose them: the folder is `.claude/reviews/` beside the
directory that `git rev-parse --path-format=absolute --git-common-dir` prints (its parent). The file
is `<target>.md`, where the target is the branch name (the current branch when there is no argument)
with `/` turned into `-`, or the short SHA (`git rev-parse --short HEAD`) on a detached HEAD.

Two jobs, in this order, both done by you rather than the reader:

1. **Previous findings** (if that file exists): for each, open the current code and
   decide `fixed`, `still open` or `fix is wrong`, by reading the code that resulted, not the change
   that was asked for. A fix is not exempt from question 8: a reader who knows something is a fix
   tends to confirm it.
2. **This run's findings**: for every finding the reader returns, open the file and confirm the
   scenario is real: the line exists, the input can come from where the reader says, the failure
   unfolds that way, and the sibling list is complete. Drop what does not survive; keep the wording of
   what does. Add anything you notice while verifying.

Report as a markdown table, most severe first: number, title, locations, scenario, severity,
`CONFIRMED` (reproduced by reading) or `PLAUSIBLE` (could not rule out), smallest fix. Previous
findings still open or wrongly fixed are in the table; fixed ones are not. Then, in prose: the scope
and revision read, the coverage list, and one line per previous finding with its disposition. If
nothing survives, say so plainly: that is what lets `/review-change` end at round 1.

Finally write `<target>.md` in that folder, creating it if needed: the date, the scope, the revision
reviewed, and every finding, open and fixed, with its disposition. The next run on the same target
verifies against it. The folder is local working state, ignored by git.

## 4. What this is not

It does not fix anything, commit, or post anything: the findings go to the implementer, and the only
file it writes is its own `<target>.md` under the main checkout's `.claude/reviews/`. It does not replace the build and test
commands in `CLAUDE.md`. Its check of previous findings does not replace the later rounds of the
working process (`fix-checker` or a new `code-reviewer`).
