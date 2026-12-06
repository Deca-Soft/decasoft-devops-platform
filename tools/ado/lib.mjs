import { win32 } from 'node:path';
import { parseArgs } from 'node:util';

export const API_VERSION = '7.1';
export const POLICY_EVALUATIONS_API_VERSION = '7.1-preview.1';
export const BUILD_VALIDATION_TYPE_ID = '0609b952-1397-4640-95ec-e00a01b2c241';
export const DEFAULT_PATH_FILTER = '/*;!/docs/*;!*.md';
export const MAX_DESCRIPTION_LENGTH = 4000;
export const MAX_TOP = 100;
const MAX_ERROR_MESSAGE_LENGTH = 1000;

export class UsageError extends Error {}

const TARGET_OPTIONS = {
  org: { type: 'string' },
  project: { type: 'string' },
  repo: { type: 'string' },
};

export const COMMANDS = {
  'pr create': {
    usage: 'pr create --source <branch> [--target main] --title <t> --description-file <path>',
    options: { source: { type: 'string' }, target: { type: 'string' }, title: { type: 'string' }, 'description-file': { type: 'string' } },
    required: ['source', 'title', 'description-file'],
    positionals: [],
  },
  'pr list': {
    usage: 'pr list [--status active|completed|all] [--top 25]',
    options: { status: { type: 'string' }, top: { type: 'string' } },
    required: [],
    positionals: [],
  },
  'pr show': {
    usage: 'pr show <id>',
    options: {},
    required: [],
    positionals: ['id'],
  },
  'pr update-description': {
    usage: 'pr update-description <id> --description-file <path>',
    options: { 'description-file': { type: 'string' } },
    required: ['description-file'],
    positionals: ['id'],
  },
  'pr complete': {
    usage: 'pr complete <id> --commit <reviewed sha> [--target main] [--message <text>]',
    options: { commit: { type: 'string' }, target: { type: 'string' }, message: { type: 'string' } },
    required: ['commit'],
    positionals: ['id'],
  },
  'pipeline runs': {
    usage: 'pipeline runs [--top 5] [--pipeline <definition id>]',
    options: { top: { type: 'string' }, pipeline: { type: 'string' } },
    required: [],
    positionals: [],
  },
  'pipeline list': {
    usage: 'pipeline list',
    options: {},
    required: [],
    positionals: [],
  },
  'pipeline create': {
    usage: 'pipeline create --name <name> --yaml <path of the YAML file in the repository>',
    options: { name: { type: 'string' }, yaml: { type: 'string' } },
    required: ['name', 'yaml'],
    positionals: [],
  },
  'pipeline run': {
    usage: 'pipeline run --pipeline <pipeline id> [--branch main]',
    options: { pipeline: { type: 'string' }, branch: { type: 'string' } },
    required: ['pipeline'],
    positionals: [],
  },
  'policy list': {
    usage: 'policy list [--branch main]',
    options: { branch: { type: 'string' } },
    required: [],
    positionals: [],
  },
  'policy set-build-validation': {
    usage: `policy set-build-validation [--branch main] [--path-filter "${DEFAULT_PATH_FILTER}"] [--pipeline <definition id>]`,
    options: { branch: { type: 'string' }, 'path-filter': { type: 'string' }, pipeline: { type: 'string' } },
    required: [],
    positionals: [],
  },
};

export function usageText() {
  const lines = Object.values(COMMANDS).map((c) => `  node tools/ado/ado.mjs ${c.usage}`);
  return [
    'Usage:',
    ...lines,
    'Every command accepts --org, --project and --repo to override tools/ado/config.json.',
    "With --org, --project or --repo, the configured repository id and pipeline are not used: the repository is looked up by name (config.json's repository name unless --repo is given), and the pipeline commands need --pipeline.",
  ].join('\n');
}

export function parseCommandLine(argv) {
  const [group, command, ...rest] = argv;
  const name = `${group ?? ''} ${command ?? ''}`.trim();
  const spec = COMMANDS[name];
  if (!spec) {
    throw new UsageError(`Unknown command '${name}'.`);
  }

  let parsed;
  try {
    parsed = parseArgs({ args: rest, options: { ...TARGET_OPTIONS, ...spec.options }, allowPositionals: true, strict: true });
  } catch (error) {
    throw new UsageError(error.message);
  }

  if (parsed.positionals.length !== spec.positionals.length) {
    throw new UsageError(`Usage: ${spec.usage}`);
  }
  for (const flag of spec.required) {
    if (parsed.values[flag] === undefined || parsed.values[flag].trim() === '') {
      throw new UsageError(`Missing --${flag}. Usage: ${spec.usage}`);
    }
  }

  const args = Object.fromEntries(spec.positionals.map((p, i) => [p, parsed.positionals[i]]));
  return { name, args, values: parsed.values };
}

export function resolveTarget(config, values) {
  const configuredRepository = values.org === undefined && values.project === undefined && values.repo === undefined;
  const target = {
    organization: values.org ?? config.organization,
    project: values.project ?? config.project,
    repository: values.repo ?? config.repository,
    repositoryId: configuredRepository ? config.repositoryId : undefined,
    ciPipelineDefinitionId: undefined,
  };
  for (const key of ['organization', 'project', 'repository']) {
    if (typeof target[key] !== 'string' || target[key].trim() === '') {
      throw new UsageError(`No ${key} given and none in config.json.`);
    }
  }
  if (!Number.isInteger(config.ciPipelineDefinitionId) || config.ciPipelineDefinitionId <= 0) {
    throw new UsageError('config.json needs a positive integer ciPipelineDefinitionId.');
  }
  if (values.pipeline !== undefined) {
    target.ciPipelineDefinitionId = parsePositiveInt('--pipeline', values.pipeline);
  } else if (configuredRepository) {
    target.ciPipelineDefinitionId = config.ciPipelineDefinitionId;
  }
  return target;
}

export function requirePipelineDefinitionId(target) {
  if (target.ciPipelineDefinitionId === undefined) {
    throw new UsageError("config.json's pipeline builds its own repository only; give --pipeline <definition id> with --org, --project or --repo.");
  }
  return target.ciPipelineDefinitionId;
}

export function azTokenProcess(platform, env, azArgs) {
  if (platform !== 'win32') {
    return { file: 'az', args: azArgs, env };
  }
  const lookup = (name) => Object.entries(env).find(([key]) => key.toLowerCase() === name.toLowerCase())?.[1];
  // A drive-letter path only: ComSpec also accepts a UNC path, which would run cmd.exe from a share.
  const isLocalAbsolute = (path) => typeof path === 'string' && /^[A-Za-z]:[\\/]/.test(path);
  const systemRoot = lookup('SystemRoot');
  const comSpec = lookup('ComSpec');
  const shell = isLocalAbsolute(systemRoot)
    ? win32.join(systemRoot, 'System32', 'cmd.exe')
    : isLocalAbsolute(comSpec) ? comSpec : undefined;
  if (shell === undefined) {
    throw new Error('No local absolute path to cmd.exe in SystemRoot or ComSpec; az was not started.');
  }
  // az is a .cmd, which Node will not spawn without a shell. Without this variable cmd.exe runs an az.cmd
  // from the current directory before the one on PATH.
  const childEnv = Object.fromEntries(Object.entries(env).filter(([key]) => key.toLowerCase() !== 'nodefaultcurrentdirectoryinexepath'));
  childEnv.NoDefaultCurrentDirectoryInExePath = '1';
  return { file: shell, args: ['/d', '/c', 'az', ...azArgs], env: childEnv };
}

export function parsePositiveInt(label, value) {
  if (typeof value !== 'string' || !/^[1-9][0-9]{0,9}$/.test(value)) {
    throw new UsageError(`${label} must be a positive integer.`);
  }
  const number = Number(value);
  if (!Number.isSafeInteger(number) || number > 2147483647) {
    throw new UsageError(`${label} must be a positive integer.`);
  }
  return number;
}

export function parseTop(value, fallback) {
  if (value === undefined) {
    return fallback;
  }
  const top = parsePositiveInt('--top', value);
  if (top > MAX_TOP) {
    throw new UsageError(`--top must be at most ${MAX_TOP}.`);
  }
  return top;
}

export function parsePrStatus(value) {
  const status = value ?? 'active';
  if (!['active', 'completed', 'all'].includes(status)) {
    throw new UsageError('--status must be active, completed or all.');
  }
  return status;
}

export function toRefName(branch) {
  if (typeof branch !== 'string' || branch.trim() === '' || /\s/.test(branch)) {
    throw new UsageError('A branch name must be non-empty and contain no whitespace.');
  }
  return branch.startsWith('refs/') ? branch : `refs/heads/${branch}`;
}

export function shortRef(refName) {
  return typeof refName === 'string' && refName.startsWith('refs/heads/') ? refName.slice('refs/heads/'.length) : refName;
}

export function normaliseDescription(text) {
  const description = text.replace(/^﻿/, '').replace(/\r\n/g, '\n');
  if (description.trim() === '') {
    throw new UsageError('The description file is empty.');
  }
  if (description.length > MAX_DESCRIPTION_LENGTH) {
    throw new UsageError(`The description has ${description.length} characters; Azure DevOps accepts at most ${MAX_DESCRIPTION_LENGTH}.`);
  }
  return description;
}

export function parsePathFilter(text) {
  const patterns = (text ?? DEFAULT_PATH_FILTER).split(';').map((p) => p.trim()).filter((p) => p !== '');
  if (patterns.length === 0) {
    throw new UsageError('--path-filter has no patterns.');
  }
  for (const pattern of patterns) {
    const path = pattern.startsWith('!') ? pattern.slice(1) : pattern;
    if (!path.startsWith('/') && !path.startsWith('*')) {
      throw new UsageError(`Path filter '${pattern}' must start with '/' or '*' (after an optional '!').`);
    }
  }
  if (patterns.every((p) => p.startsWith('!'))) {
    throw new UsageError('--path-filter needs at least one include pattern; only exclusions would never trigger the build.');
  }
  return patterns;
}

export function apiUrl(target, path, query = {}, apiVersion = API_VERSION) {
  const url = new URL(`https://dev.azure.com/${encodeURIComponent(target.organization)}/${encodeURIComponent(target.project)}/_apis/${path}`);
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined) {
      url.searchParams.set(key, String(value));
    }
  }
  url.searchParams.set('api-version', apiVersion);
  return url.toString();
}

export function repoPath(target, suffix = '') {
  return `git/repositories/${encodeURIComponent(target.repositoryId ?? target.repository)}${suffix}`;
}

export function pullRequestWebUrl(organization, pr) {
  const project = pr?.repository?.project?.name;
  const repository = pr?.repository?.name;
  if (!project || !repository) {
    return undefined;
  }
  return `https://dev.azure.com/${encodeURIComponent(organization)}/${encodeURIComponent(project)}/_git/${encodeURIComponent(repository)}/pullrequest/${pr.pullRequestId}`;
}

export function policyArtifactId(projectId, pullRequestId) {
  return `vstfs:///CodeReview/CodeReviewId/${projectId}/${pullRequestId}`;
}

export function buildCreatePrBody({ source, target, title, description }) {
  const sourceRefName = toRefName(source);
  const targetRefName = toRefName(target ?? 'main');
  if (sourceRefName === targetRefName) {
    throw new UsageError('Source and target branch are the same.');
  }
  if (title.trim() === '') {
    throw new UsageError('--title is empty.');
  }
  return { sourceRefName, targetRefName, title, description };
}

export function buildUpdateDescriptionBody(description) {
  return { description };
}

export function parseCommitSha(value) {
  if (typeof value !== 'string' || !/^[0-9a-fA-F]{40}$/.test(value)) {
    throw new UsageError('--commit must be a full 40-character commit SHA.');
  }
  return value.toLowerCase();
}

export function completionRefusal(pr, { commitId, targetRefName }) {
  if (pr.status !== 'active') {
    return `Pull request ${pr.pullRequestId} is ${pr.status}, not active.`;
  }
  if (pr.targetRefName !== targetRefName) {
    return `Pull request ${pr.pullRequestId} targets ${pr.targetRefName}, not ${targetRefName}.`;
  }
  const current = pr.lastMergeSourceCommit?.commitId;
  if (typeof current !== 'string' || current.toLowerCase() !== commitId) {
    return `Pull request ${pr.pullRequestId} is at ${current ?? 'no commit'}, not the reviewed ${commitId}.`;
  }
  if (pr.mergeStatus === 'conflicts') {
    return `Pull request ${pr.pullRequestId} has merge conflicts.`;
  }
  return undefined;
}

export function buildCompletePrBody(commitId, message) {
  const completionOptions = { mergeStrategy: 'noFastForward', deleteSourceBranch: true };
  if (message !== undefined) {
    completionOptions.mergeCommitMessage = message;
  }
  return { status: 'completed', lastMergeSourceCommit: { commitId }, completionOptions };
}

export function buildBuildValidationPolicy({ repositoryId, refName, buildDefinitionId, filenamePatterns }) {
  return {
    isEnabled: true,
    isBlocking: true,
    type: { id: BUILD_VALIDATION_TYPE_ID },
    settings: {
      buildDefinitionId,
      queueOnSourceUpdateOnly: true,
      manualQueueOnly: false,
      displayName: null,
      validDuration: 720,
      filenamePatterns,
      scope: [{ repositoryId, refName, matchKind: 'exact' }],
    },
  };
}

export function parseYamlPath(value) {
  const path = `/${value.trim().replace(/\\/g, '/').replace(/^\/+/, '')}`;
  if (!/\.ya?ml$/i.test(path) || path.split('/').slice(1).some((segment) => segment === '' || segment === '..' || segment === '.')) {
    throw new UsageError('--yaml must be the path of a .yml or .yaml file inside the repository, such as azure-pipelines-nightly.yml.');
  }
  return path;
}

export function parsePipelineName(value) {
  const name = value.trim();
  if (name.length > 255 || /[\\/:*?"<>|]/.test(name)) {
    throw new UsageError('--name must be at most 255 characters with none of \\ / : * ? " < > |.');
  }
  return name;
}

export const PIPELINE_FOLDER = '\\';

export function inPipelineFolder(pipeline) {
  return (pipeline.folder ?? PIPELINE_FOLDER) === PIPELINE_FOLDER;
}

export function buildCreatePipelineBody({ name, yamlPath, repositoryId }) {
  return {
    name,
    folder: PIPELINE_FOLDER,
    configuration: { type: 'yaml', path: yamlPath, repository: { id: repositoryId, type: 'azureReposGit' } },
  };
}

export function buildRunPipelineBody(refName) {
  return { resources: { repositories: { self: { refName } } } };
}

export function samePipelineSource(pipeline, { yamlPath, repositoryId }) {
  const configuration = pipeline?.configuration;
  return typeof configuration?.path === 'string' &&
    `/${configuration.path.replace(/\\/g, '/').replace(/^\/+/, '')}`.toLowerCase() === yamlPath.toLowerCase() &&
    sameId(configuration.repository?.id, repositoryId);
}

function sameId(a, b) {
  return typeof a === 'string' && typeof b === 'string' && a.toLowerCase() === b.toLowerCase();
}

export function scopeAppliesTo(scope, repositoryId, refName) {
  if (scope.repositoryId != null && !sameId(scope.repositoryId, repositoryId)) {
    return false;
  }
  if (scope.refName == null) {
    return true;
  }
  if (scope.matchKind?.toLowerCase() === 'prefix') {
    return refName.startsWith(scope.refName);
  }
  return scope.refName === refName;
}

export function policiesForBranch(configurations, repositoryId, refName) {
  return configurations.filter((c) => {
    const scopes = c?.settings?.scope;
    return !Array.isArray(scopes) || scopes.length === 0 || scopes.some((s) => scopeAppliesTo(s, repositoryId, refName));
  });
}

function isBuildValidationFor(configuration, buildDefinitionId) {
  return sameId(configuration?.type?.id, BUILD_VALIDATION_TYPE_ID) && configuration.settings?.buildDefinitionId === buildDefinitionId;
}

function hasOnlyScope(configuration, repositoryId, refName) {
  const scopes = configuration.settings?.scope;
  return Array.isArray(scopes) &&
    scopes.length === 1 &&
    sameId(scopes[0].repositoryId, repositoryId) &&
    scopes[0].refName === refName &&
    (scopes[0].matchKind ?? 'exact').toLowerCase() === 'exact';
}

export function findBuildValidationPolicies(configurations, { repositoryId, refName, buildDefinitionId }) {
  return configurations.filter((c) => isBuildValidationFor(c, buildDefinitionId) && hasOnlyScope(c, repositoryId, refName));
}

export function findOverlappingBuildValidationPolicies(configurations, { repositoryId, refName, buildDefinitionId }) {
  return policiesForBranch(configurations.filter((c) => isBuildValidationFor(c, buildDefinitionId)), repositoryId, refName)
    .filter((c) => !hasOnlyScope(c, repositoryId, refName));
}

export function tokenFromAzOutput(stdout) {
  const token = String(stdout).trim();
  if (!/^[A-Za-z0-9._-]+$/.test(token)) {
    throw new Error('az returned no usable access token.');
  }
  return token;
}

export function summarisePullRequest(organization, pr) {
  return {
    id: pr.pullRequestId,
    title: pr.title,
    status: pr.status,
    isDraft: pr.isDraft,
    mergeStatus: pr.mergeStatus,
    source: shortRef(pr.sourceRefName),
    target: shortRef(pr.targetRefName),
    createdBy: pr.createdBy?.displayName,
    creationDate: pr.creationDate,
    closedDate: pr.closedDate,
    lastMergeSourceCommit: pr.lastMergeSourceCommit?.commitId,
    lastMergeCommit: pr.lastMergeCommit?.commitId,
    url: pullRequestWebUrl(organization, pr),
  };
}

export function summarisePullRequestListItem(organization, pr) {
  return {
    id: pr.pullRequestId,
    title: pr.title,
    status: pr.status,
    source: shortRef(pr.sourceRefName),
    target: shortRef(pr.targetRefName),
    createdBy: pr.createdBy?.displayName,
    creationDate: pr.creationDate,
    url: pullRequestWebUrl(organization, pr),
  };
}

export function summariseEvaluations(evaluations) {
  return evaluations.map((e) => ({
    type: e.configuration?.type?.displayName,
    status: e.status,
    isBlocking: e.configuration?.isBlocking,
    isEnabled: e.configuration?.isEnabled,
    buildId: e.context?.buildId,
  }));
}

export function blockingEvaluations(evaluations) {
  return summariseEvaluations(evaluations.filter((e) =>
    e.configuration?.isBlocking === true &&
    e.configuration?.isEnabled === true &&
    e.status !== 'approved' &&
    e.status !== 'notApplicable'));
}

export function summariseBuilds(builds) {
  return builds.map((b) => ({
    id: b.id,
    buildNumber: b.buildNumber,
    result: b.result,
    state: b.status,
    sourceBranch: shortRef(b.sourceBranch),
    url: b._links?.web?.href,
  }));
}

export function summarisePipeline(pipeline) {
  return {
    id: pipeline.id,
    name: pipeline.name,
    folder: pipeline.folder,
    yaml: pipeline.configuration?.path,
    url: pipeline._links?.web?.href,
  };
}

export function summariseRun(run) {
  return {
    id: run.id,
    name: run.name,
    pipeline: run.pipeline?.id,
    state: run.state,
    result: run.result,
    url: run._links?.web?.href,
  };
}

export function summarisePolicies(configurations) {
  return configurations.map((c) => {
    const summary = {
      id: c.id,
      type: c.type?.displayName,
      isBlocking: c.isBlocking,
      isEnabled: c.isEnabled,
    };
    if (sameId(c.type?.id, BUILD_VALIDATION_TYPE_ID)) {
      summary.buildDefinitionId = c.settings?.buildDefinitionId;
      summary.filenamePatterns = c.settings?.filenamePatterns;
      summary.queueOnSourceUpdateOnly = c.settings?.queueOnSourceUpdateOnly;
      summary.validDuration = c.settings?.validDuration;
    }
    return summary;
  });
}

export function httpErrorMessage(status, bodyText) {
  let message;
  try {
    const body = JSON.parse(bodyText);
    message = typeof body?.message === 'string' ? body.message : undefined;
  } catch {
    message = undefined;
  }
  message ??= status === 203 || status === 401 ? 'Not authorised (run az login for the Azure DevOps tenant).' : 'No message in the response.';
  return message.length > MAX_ERROR_MESSAGE_LENGTH ? `${message.slice(0, MAX_ERROR_MESSAGE_LENGTH)}...` : message;
}
