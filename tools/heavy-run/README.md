# heavy-run: one heavy command at a time

Several agents and sessions work on this machine at once. When two of them run a whole test suite at
the same time, they fill the CPU and memory (Sebs, 2026-12-07). `heavy-run.ps1` puts heavy commands in
a single line: each one waits for a machine-wide lock, runs, and releases it. If a run crashes, Windows
frees the lock, so nobody stays blocked.

## What goes through it

| Heavy: always through `heavy-run` | Light: run directly |
| --- | --- |
| The CI filter over the whole solution | A build of the worktree you are editing |
| The SQL integration project (`DEVOPSAPP_SQL_TESTS=1`) | Tests of one project, class or method with `--filter` |
| The end-to-end project (`DEVOPSAPP_E2E_TESTS=1`) | One E2E, SQL or functional test class you are fixing, with `--filter` |
| The functional project (`DEVOPSAPP_FUNCTIONAL_TESTS=1`) | |
| A clean-archive gate (restore, build and tests on a `git archive` copy) | `git`, `node tools/ado/ado.mjs`, reading files |
| Approving E2E baselines | |
| Any loop that repeats a suite (for example "3 CI runs in a row") | |

## How to call it

Always use the copy in the main checkout (the first entry of `git worktree list`), so every worktree uses the same lock:

```bash
pwsh -NoProfile -File <main checkout>/tools/heavy-run/heavy-run.ps1 \
  -Label "DOP-96 CI filter" \
  -Command 'cd <worktree of DOP-96> && dotnet test --solution Decasoft.DevOpsPlatform.slnx --filter "TestCategory!=LocalOnly"'
```

- `-Label`: the ticket and what runs. It is shown to whoever waits.
- `-Command`: runs in Git Bash by default. Pass `-Shell pwsh` for a PowerShell command.
- The exit code is the command's own.
- While it waits, it prints once a minute what is running. A wait can be long, so start heavy runs in
  the background and don't sit on a foreground timeout.
- After 180 minutes of waiting it gives up. Change that with `-WaitMinutes`.

The holder and a history of every run (start, end, exit code, minutes) are in
`%LOCALAPPDATA%\DevopsApp-heavy-run\`.
