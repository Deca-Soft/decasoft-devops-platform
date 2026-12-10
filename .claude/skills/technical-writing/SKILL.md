---
name: technical-writing
description: >-
  Wording for DevopsApp prose once the claims are settled: a doc under docs/, CLAUDE.md, a skill or
  agent, an ADR, a handoff, a bridge message, a commit message, or material shared with people outside
  the repository. Sentences, structure, tables, noise to cut, length, and the project rules for shared
  material.
when_to_use: >-
  After audience and truthfulness are settled, when what is left is the wording.
paths:
  - "docs/**/*.md"
  - "**/CLAUDE.md"
  - ".claude/**/*.md"
---

Settle two things before the wording: **who is reading**, and **whether every claim is true of the code
and the decisions today**. Tightening prose around something wrong only makes it more persuasive. What
follows is about the prose.

### Project rules

- Everything in the repository is in English. Chat with Sebs is in Spanish.
- Tables for parallel facts; short sentences; a soft, friendly tone.
- Material shared outside the repository (artifacts, narrated pages, documents for IT or the team): no
  references to repository files or paths, less fine detail, and none of the topics `docs/13-project-status.md`
  ("Decisions taken by Sebs") rules out.
- Technical choices cite their Microsoft Learn link.
- Docs that went through reviews record them at the end (date, findings, fixes).

### Sentences

- One idea per sentence. Two clauses joined by "and" usually want a full stop.
- Active voice with a named actor: "the service sets the visibility filter", not "the filter is set".
  Passive voice hides who does the thing, and in a document about a system that is the whole content.
- Present tense for behaviour that exists. Future tense only for work not yet done, and say so plainly.
- Concrete nouns. "`ChangeFeedIngestion.IngestBatchAsync`" beats "the relevant service".

### Structure

- A heading is a promise about what follows. If the section drifted, fix the heading or the section.
- Put the constraint before the elaboration. A reader who stops early should stop holding the correct belief.
- Code, commands, paths and identifiers in backticks, every time. In a `CLAUDE.md`, a bare `@path` is an
  import rather than a mention, so backtick any path you only mean to name.
- Tables for parallel facts; prose for reasoning. A table of arguments is a table nobody can follow.
- Give a command with what it needs and what it prints. `dotnet test` is useless to a reader who does
  not know whether it wants a database.

### Things that read as noise

- Restating the heading in the first sentence.
- Adverbs of certainty: "clearly", "obviously", "simply".
- Stacked hedges: "it may possibly be somewhat unclear whether".
- Apologising for the document inside the document.
- Repeating what a skill, `CLAUDE.md` or doc 17 already says. Link to a rule; do not fork it. Commands,
  counts and baselines live only in `CLAUDE.md`.

### Length

Cut every sentence that does not change what the reader will do or believe. A document half as long is
read twice as carefully.

### When not to use this skill

If the open question is whether a claim is true, stop and settle that first. Writing acceptance criteria
is a different craft: they are built against, not read.
