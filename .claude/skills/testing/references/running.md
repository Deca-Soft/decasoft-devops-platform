### Running the suites

- Run the build and test commands in `CLAUDE.md` ("Build and test") as written there. `dotnet test` runs
  on Microsoft.Testing.Platform (selected in `global.json`), so it takes `--solution` or `--project` and
  MTP options; check the `run-tests` plugin skill before adding flags.
- Narrowing a run with an extra `--filter` while working is fine; the result that counts is the
  registered command.
- `LocalOnly` SQL tests run through their own command in `CLAUDE.md` when a change touches persistence.
  The end-to-end browser tests run through theirs when a change touches Web.UI, the host's components,
  sign-in or sessions, and before a batch closes. The Azure and Claude ones run only when Sebs asks; Claude never sets their variables on its own.
- Read the exit code and the output, not the summary line alone. Compare with the baseline in
  `CLAUDE.md`. A local-only test whose variable is unset ends inconclusive or returns early without
  testing anything, so a report always says whether `LocalOnly` tests actually ran.
- A red run is classified before it is acted on: a failure in code the change never touched, or one
  that needs a database or credential the environment lacks, is not this change's failure. Report it as
  such rather than routing around it.
