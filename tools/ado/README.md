# tools/ado

A small CLI for Azure DevOps pull requests, pipelines and their runs, and branch policies, over the REST API (api-version 7.1).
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
| `pr complete <id> --commit <sha> [--target main] [--message <text>]` | Merges the reviewed commit with no fast-forward and deletes the source branch. Refuses (exit 3) if the PR is no longer at `<sha>`, targets another branch, has conflicts, or a blocking policy is not approved. Once the merge is requested it re-reads the PR for about 10 seconds: exit 4 if it is still not confirmed (check with `pr show`), exit 5 if the merge failed, the PR ended other than completed, or it merged another commit |
| `pipeline runs [--top 5] [--pipeline <id>]` | Latest runs of the CI pipeline, or of the pipeline given |
| `pipeline list` | Every pipeline of the project: id, name and folder |
| `pipeline create --name <name> --yaml <path>` | Registers a YAML file of the repository (such as `azure-pipelines-nightly.yml`) as a pipeline in the root folder and prints its id. If a pipeline with that name in the root folder already runs that file from this repository it reports it (`"action": "exists"`) and creates nothing; if that name there is taken by anything else it refuses |
| `pipeline run --pipeline <id> [--branch main]` | Queues one run of the pipeline on the branch and prints the run id and URL. Not idempotent: each call queues another run and spends hosted minutes |
| `policy list [--branch main]` | Branch policies that apply to the branch |
| `policy set-build-validation [--branch main] [--path-filter "/*;!/docs/*;!*.md"] [--pipeline <id>]` | Creates or updates the blocking build-validation policy for the CI pipeline; refuses if a policy for that pipeline also covers other repositories or branches |

Defaults (organization, project, repository and its id, CI pipeline definition) live in `config.json`;
`--org`, `--project` and `--repo` override them. The configured repository id and pipeline are used only when none of
the three is given; otherwise the repository is looked up by name (the configured name unless `--repo` is given) and
the pipeline commands need `--pipeline`.

On Windows `az` runs through `%SystemRoot%\System32\cmd.exe` (or a local, drive-letter `ComSpec` when `SystemRoot` is
missing or not a local drive-letter path) with `NoDefaultCurrentDirectoryInExePath=1`, so an `az.cmd` in the current directory is not picked up through
the implicit current-directory search (an explicit `.` in `PATH` still is).

Output is compact JSON on stdout. Errors are JSON on stderr with the HTTP status and the Azure DevOps message.
Exit codes:

| Code | Meaning |
| --- | --- |
| 1 | Failure |
| 2 | Usage |
| 3 | `pr complete` refused; nothing was sent |
| 4 | `pr complete` requested the merge but could not confirm it (`requested`, `status`, `mergeStatus`, and `checkError` when a re-read failed); check with `pr show` |
| 5 | `pr complete` requested the merge and it failed, the PR ended other than completed, or it merged another commit |

## Tests

```
node --test "tools/ado/*.test.mjs"
```

The tests cover the helpers in `lib.mjs` and the commands in `commands.mjs` against a fake server; no network.
