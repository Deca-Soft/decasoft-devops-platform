# tools/ado

A small CLI for Azure DevOps pull requests, CI runs and branch policies, over the REST API (api-version 7.1).
Plain Node (25+), no npm dependencies.

## Why not `az repos` / `az pipelines`

For this account the `azure-devops` CLI extension fails with `TF400813` (401), while direct REST calls with
an Entra token work. The tool takes that token from `az account get-access-token` (resource
`499b84ac-1321-427f-aa17-267ca6975798`), keeps it in memory only, and calls REST directly. Run `az login` first.

## Use

```
node tools/ado/ado.mjs <group> <command> [flags]
```

| Command | Does |
| --- | --- |
| `pr create --source <branch> [--target main] --title <t> --description-file <path>` | Opens a PR |
| `pr list [--status active\|completed\|all] [--top 25]` | Lists PRs |
| `pr show <id>` | Status, merge status, branches, last merge source commit, URL, policy evaluations |
| `pr update-description <id> --description-file <path>` | Replaces the description (max 4000 characters) |
| `pr complete <id> --commit <sha> [--target main] [--message <text>]` | Merges the reviewed commit with no fast-forward and deletes the source branch. Refuses (exit 3) if the PR is no longer at `<sha>`, targets another branch, has conflicts, or a blocking policy is not approved; fails (exit 3, with `status` and `mergeStatus`) if the PR is still not completed about 10 seconds after the merge request |
| `pipeline runs [--top 5] [--pipeline <id>]` | Latest runs of the CI pipeline |
| `policy list [--branch main]` | Branch policies that apply to the branch |
| `policy set-build-validation [--branch main] [--path-filter "/*;!/docs/*;!*.md"] [--pipeline <id>]` | Creates or updates the blocking build-validation policy for the CI pipeline; refuses if a policy for that pipeline also covers other repositories or branches |

Defaults (organization, project, repository and its id, CI pipeline definition) live in `config.json`;
`--org`, `--project` and `--repo` override them. The configured repository id is used only when none of the three
is given, and the configured pipeline only when neither `--org` nor `--project` is: elsewhere the repository is
looked up by name and the pipeline commands need `--pipeline`.

On Windows `az` runs through the absolute `cmd.exe` with `NoDefaultCurrentDirectoryInExePath=1`, so an `az.cmd`
in the current directory is never picked up.

Output is compact JSON on stdout. Errors are JSON on stderr with the HTTP status and the Azure DevOps message;
exit codes are 1 (failure), 2 (usage) and 3 (`pr complete` refused).

## Tests

```
node --test "tools/ado/*.test.mjs"
```

The tests cover the helpers in `lib.mjs` and the commands in `commands.mjs` against a fake server; no network.
