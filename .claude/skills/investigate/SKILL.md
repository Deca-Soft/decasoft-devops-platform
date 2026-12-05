---
name: investigate
description: >-
  Find out what the DevopsApp code does today about a question, an area, a type or a path, with a
  file-and-line citation behind every claim. Runs the read-only investigator agent in a fresh context
  and returns a five-part report.
when_to_use: >-
  Before planning or implementing a change, when "what is there today" is unclear, or when Sebs asks how
  something currently works.
argument-hint: "[question, area or path]"
context: fork
agent: investigator
background: false
---

Investigate this in the DevopsApp repository:

$ARGUMENTS

You start with no memory of the conversation that asked for this: the line above is the whole question.
Use the `code-reading` skill, and `dotnet`, `ef-core` or `testing` for whichever area the question lands
in. The rules the code is meant to follow are in `CLAUDE.md` ("Invariants") and
`docs/17-code-architecture.md`.

Report, in this order:

1. **Answer**: three sentences. What is true today about the thing asked.
2. **Findings**: one fact per entry, each with the repository-relative path and a line number, each
   marked `Central`, `Supporting` or `Background`.
3. **Likely touch points**: the files a change here would reach, one clause on why each. Say plainly
   whether it crosses a layer border (Web.UI → Application → Domain ← Persistence, or an Azure/Claude
   adapter), whether it needs a migration, and whether it touches a `LocalOnly` test.
4. **Conventions to follow**: the pattern this codebase already uses for this shape of thing, with one
   example.
5. **Open questions and what was not checked**: stated even when short. An omitted line reads as
   "checked and fine".

Do not propose a design, and do not edit, format or generate anything. Never quote a secret or a setting
value.
