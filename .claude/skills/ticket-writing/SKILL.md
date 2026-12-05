---
name: ticket-writing
description: >-
  Writing or rewriting a Jira DOP ticket and deciding its shape and size: searching DOP for duplicates
  first, how much ticket a one-line fix earns, the five parts, the check each "done when" line names,
  the dimensions a DevopsApp change crosses that nobody wrote down, Sebs's comments as the decision, and
  the fresh reviewer who reads the ticket against the code before work starts.
when_to_use: >-
  Step 1 of CLAUDE.md "Working process", before any work starts: the ticket is the deliverable. Also
  when a ticket already written is about to be handed to an implementer and the question is what it
  leaves to be discovered. Not for whether one criterion is checkable, where to cut work in two or how
  to record an open question: use requirements.
---

A ticket is what somebody starts work from without coming back to ask. Its shape follows the work:
there is no template here, and no heading is owed a paragraph. The process around it (ticket first,
branches, no "Closes #", no Claude attribution) is in `CLAUDE.md`; this is how to write the ticket.
What makes a single criterion checkable is the `requirements` skill.

### Before writing: duplicates and decisions

Search Jira project DOP, open and closed, with the Atlassian MCP (`searchJiraIssuesUsingJql`, for example
`project = DOP AND text ~ "<key words>"`, with no status clause so closed work shows too). Try two or
three phrasings. Say in the ticket what turned up, by key. If the search could not run, write "could
not check", never "none".

What Sebs's comments on a ticket mean is in `CLAUDE.md` ("Working process", step 1). The craft: read
them (`listJiraIssueComments`) before asking him anything, and never brief "the stricter reading" over
them.

DOP tickets are written for Sebs, in Spanish; identifiers, paths and commands stay as they are. The
five parts below are headed Problema, No es el arreglo, Alcance, Fuera de alcance and Terminado cuando
(DOP-29 shows the shape). The parts and the example here are shown in English.

### Size before shape

Match the ticket to the change. A one-line fix is six sentences, worked below. A change crossing every
dimension below earns a line for each.

### The shape

Five parts.

- **Problem.** What is wrong and what is true today, precise enough that a reader can go and check it.
  Name types, services and behaviour rather than paths and line numbers: a ticket waits in the backlog
  while files move. Evidence checked today is the exception, dated.
- **Not the fix.** One line, and only where an obvious wrong fix exists. It stops the answer nobody
  argued against from being the one that ships.
- **Scope.** What changes. Anything that could be got wrong on its own is its own item.
- **Out of scope.** Always written, even when the answer is "nothing": a reader who finds no such line
  assumes the neighbouring work is included.
- **Done when.** What somebody who did not write the ticket can check.

Open questions go under their own heading, each naming Sebs as the one who decides (`requirements`,
"Honesty about gaps").

### One check per done-when line

> Each task MUST state how to verify completion (a test, command, observable behavior, or delivered
> artifact).

One assertion per line, and the line names its check: the test (and its suite: unit, architecture, SQL
integration, `LocalOnly`), the command, the behaviour seen in the browser, or the artifact delivered.
Every scope item has at least one "done when" that checks it.

The other half is what to leave out (read *ticket* for *spec*):

> if the implementation can change without changing externally visible behavior, it likely does not
> belong in the spec

Source of both quotes: [OpenSpec](https://github.com/Fission-AI/OpenSpec).

### The dimensions

A list the writer runs. Most changes cross two or three; name the ones this one crosses.

- Every layer it touches, and the project references that layer may have (`CLAUDE.md` invariant 1).
- Every exit of anything that must fail closed: authorization, approval, the agent host's missing write
  ports, the secret guards.
- Persistence: entity, configuration, migration, snapshot, and the SQL integration test that proves the
  projection or the write.
- Rerun, retry and two at once: idempotency and the `Version` check (`CLAUDE.md` invariants 4 and 7).
- The UI at desktop and phone width, and every state a screen can be in.
- Azure: what it creates or calls, what that costs and which limit it spends (`resource-impact`).
- Observability: whether a log or an audit row shows afterwards which path ran.
- Measurement: a before and an after number, from the same machine.
- The documents and comments this makes untrue.

### A six-sentence ticket

An illustration of the shape, not a real defect:

```text
Problem. The inventory list reads every resource group a scan found, with no cap, so one large
subscription loads thousands of rows into a single circuit.
Not the fix. Paging in the component; the cap belongs in the read (CLAUDE.md invariant 3).
Scope. The inventory read takes a capped Take and a fully unique order.
Out of scope. Filters and search on the inventory page.
Done when. A SQL integration test with more rows than the cap gets exactly the cap back.
Done when. The same test gets the same rows in the same order on two reads.
```

### The reviewer step

`CLAUDE.md` ("Working process", step 1) has a fresh reviewer read the ticket before work starts. The
reviewer did not write the ticket and edits nothing. The `investigator` cannot read Jira, so paste the
ticket text and its comments into its prompt, or brief a general-purpose reader that can read Jira to
stay read-only. It reads the ticket against the code, not as prose:

- whether what it says is true today still is;
- whether every item carries a check;
- which dimension above the change crosses that the ticket never mentions;
- whether two people would build the same thing from it.

What that finds goes back into the ticket. A criterion found here costs a sentence; found in review,
it costs the change.

### When not to use this skill

This is the ticket as a document: how much of one the work earns, which parts it has, the check each
item carries. What makes a single criterion checkable, where to cut work in two and how to record a
question instead of resolving it by assumption are the `requirements` skill.
