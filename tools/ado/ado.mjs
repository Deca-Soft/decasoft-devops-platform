import { execFile } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import {
  POLICY_EVALUATIONS_API_VERSION,
  UsageError,
  apiUrl,
  blockingEvaluations,
  buildBuildValidationPolicy,
  buildCompletePrBody,
  buildCreatePrBody,
  buildUpdateDescriptionBody,
  findBuildValidationPolicies,
  normaliseDescription,
  parseCommandLine,
  parsePathFilter,
  parsePositiveInt,
  parsePrStatus,
  parseTop,
  policiesForBranch,
  policyArtifactId,
  repoPath,
  resolveTarget,
  summariseBuilds,
  summariseEvaluations,
  summarisePolicies,
  summarisePullRequest,
  summarisePullRequestListItem,
  toRefName,
  usageText,
  httpErrorMessage,
} from './lib.mjs';

const AZURE_DEVOPS_RESOURCE = '499b84ac-1321-427f-aa17-267ca6975798';
const MAX_POLICY_PAGES = 20;
const EXIT_FAILURE = 1;
const EXIT_USAGE = 2;
const EXIT_BLOCKED = 3;

class HttpError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

class BlockedError extends Error {
  constructor(message, details) {
    super(message);
    this.details = details;
  }
}

function getToken() {
  const azArgs = ['account', 'get-access-token', '--resource', AZURE_DEVOPS_RESOURCE, '--query', 'accessToken', '-o', 'tsv'];
  // az is a .cmd on Windows, which Node will not spawn without a shell; the arguments are constants.
  const [file, args] = process.platform === 'win32'
    ? [process.env.ComSpec ?? 'cmd.exe', ['/d', '/c', 'az', ...azArgs]]
    : ['az', azArgs];
  return new Promise((resolve, reject) => {
    execFile(file, args, { windowsHide: true, maxBuffer: 1024 * 1024 }, (error, stdout, stderr) => {
      const token = String(stdout).trim();
      if (error || token === '') {
        const firstLine = String(stderr).split(/\r?\n/).find((l) => l.trim() !== '') ?? 'no output';
        reject(new Error(`az account get-access-token failed: ${firstLine.slice(0, 300)}`));
        return;
      }
      resolve(token);
    });
  });
}

function createClient(token) {
  return async function request(method, url, body) {
    const headers = { Authorization: `Bearer ${token}`, Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    const response = await fetch(url, {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      redirect: 'manual',
    });
    const text = await response.text();
    const isJson = (response.headers.get('content-type') ?? '').includes('application/json');
    // Azure DevOps answers a bad token with 203 and an HTML sign-in page, not 401.
    if (!response.ok || response.status === 203 || !isJson) {
      throw new HttpError(response.status, httpErrorMessage(response.status, text));
    }
    return { body: JSON.parse(text), headers: response.headers };
  };
}

async function readDescription(path) {
  return normaliseDescription(await readFile(path, 'utf8'));
}

async function resolveRepositoryId(request, target) {
  if (target.repositoryId) {
    return target.repositoryId;
  }
  const { body } = await request('GET', apiUrl(target, repoPath(target)));
  return body.id;
}

async function getPullRequest(request, target, id) {
  const { body } = await request('GET', apiUrl(target, repoPath(target, `/pullrequests/${id}`)));
  return body;
}

async function getEvaluations(request, target, pr) {
  const artifactId = policyArtifactId(pr.repository.project.id, pr.pullRequestId);
  const { body } = await request('GET', apiUrl(target, 'policy/evaluations', { artifactId }, POLICY_EVALUATIONS_API_VERSION));
  return body.value ?? [];
}

async function listPolicyConfigurations(request, target) {
  const configurations = [];
  let continuationToken;
  for (let page = 0; page < MAX_POLICY_PAGES; page++) {
    const { body, headers } = await request('GET', apiUrl(target, 'policy/configurations', { continuationToken }));
    configurations.push(...(body.value ?? []));
    continuationToken = headers.get('x-ms-continuationtoken') ?? undefined;
    if (!continuationToken) {
      return configurations;
    }
  }
  throw new Error(`More than ${MAX_POLICY_PAGES} pages of policy configurations; stopped.`);
}

const handlers = {
  async 'pr create'(request, target, { values }) {
    const description = await readDescription(values['description-file']);
    const body = buildCreatePrBody({ source: values.source, target: values.target, title: values.title, description });
    const { body: pr } = await request('POST', apiUrl(target, repoPath(target, '/pullrequests')), body);
    return summarisePullRequest(target.organization, pr);
  },

  async 'pr list'(request, target, { values }) {
    const status = parsePrStatus(values.status);
    const top = parseTop(values.top, 25);
    const { body } = await request('GET', apiUrl(target, repoPath(target, '/pullrequests'), { 'searchCriteria.status': status, $top: top }));
    return (body.value ?? []).map((pr) => summarisePullRequestListItem(target.organization, pr));
  },

  async 'pr show'(request, target, { args }) {
    const pr = await getPullRequest(request, target, parsePositiveInt('<id>', args.id));
    const evaluations = await getEvaluations(request, target, pr);
    return { ...summarisePullRequest(target.organization, pr), policies: summariseEvaluations(evaluations) };
  },

  async 'pr update-description'(request, target, { args, values }) {
    const id = parsePositiveInt('<id>', args.id);
    const description = await readDescription(values['description-file']);
    const { body: pr } = await request('PATCH', apiUrl(target, repoPath(target, `/pullrequests/${id}`)), buildUpdateDescriptionBody(description));
    return summarisePullRequest(target.organization, pr);
  },

  async 'pr complete'(request, target, { args, values }) {
    const id = parsePositiveInt('<id>', args.id);
    const pr = await getPullRequest(request, target, id);
    const body = buildCompletePrBody(pr, values.message);
    const blocking = blockingEvaluations(await getEvaluations(request, target, pr));
    if (blocking.length > 0 || pr.mergeStatus === 'conflicts') {
      throw new BlockedError(`Pull request ${id} cannot be completed yet.`, { mergeStatus: pr.mergeStatus, blockingPolicies: blocking });
    }
    const { body: completed } = await request('PATCH', apiUrl(target, repoPath(target, `/pullrequests/${id}`)), body);
    const summary = { ...summarisePullRequest(target.organization, completed), completionQueueTime: completed.completionQueueTime };
    if (completed.status !== 'completed') {
      const stillBlocking = blockingEvaluations(await getEvaluations(request, target, completed));
      if (stillBlocking.length > 0) {
        throw new BlockedError(`Pull request ${id} was not completed.`, { mergeStatus: completed.mergeStatus, blockingPolicies: stillBlocking });
      }
    }
    return summary;
  },

  async 'pipeline runs'(request, target, { values }) {
    const top = parseTop(values.top, 5);
    const { body } = await request('GET', apiUrl(target, 'build/builds', {
      definitions: target.ciPipelineDefinitionId,
      $top: top,
      queryOrder: 'queueTimeDescending',
    }));
    return summariseBuilds(body.value ?? []);
  },

  async 'policy list'(request, target, { values }) {
    const refName = toRefName(values.branch ?? 'main');
    const repositoryId = await resolveRepositoryId(request, target);
    const configurations = await listPolicyConfigurations(request, target);
    return summarisePolicies(policiesForBranch(configurations, repositoryId, refName));
  },

  async 'policy set-build-validation'(request, target, { values }) {
    const refName = toRefName(values.branch ?? 'main');
    const filenamePatterns = parsePathFilter(values['path-filter']);
    const repositoryId = await resolveRepositoryId(request, target);
    const buildDefinitionId = target.ciPipelineDefinitionId;
    const existing = findBuildValidationPolicies(await listPolicyConfigurations(request, target), { repositoryId, refName, buildDefinitionId });
    if (existing.length > 1) {
      throw new Error(`Found ${existing.length} build-validation policies for this pipeline and branch (ids ${existing.map((c) => c.id).join(', ')}); resolve the duplicates by hand.`);
    }
    const policy = buildBuildValidationPolicy({ repositoryId, refName, buildDefinitionId, filenamePatterns });
    if (existing.length === 1) {
      const { body } = await request('PUT', apiUrl(target, `policy/configurations/${existing[0].id}`), policy);
      return { action: 'updated', policy: summarisePolicies([body])[0] };
    }
    const { body } = await request('POST', apiUrl(target, 'policy/configurations'), policy);
    return { action: 'created', policy: summarisePolicies([body])[0] };
  },
};

function writeError(error) {
  process.stderr.write(`${JSON.stringify({ error })}\n`);
}

async function main(argv) {
  if (argv.length === 0 || argv[0] === '--help' || argv[0] === 'help') {
    process.stdout.write(`${usageText()}\n`);
    return 0;
  }
  try {
    const parsed = parseCommandLine(argv);
    const config = JSON.parse(await readFile(new URL('./config.json', import.meta.url), 'utf8'));
    const target = resolveTarget(config, parsed.values);
    const request = createClient(await getToken());
    const result = await handlers[parsed.name](request, target, parsed);
    process.stdout.write(`${JSON.stringify(result)}\n`);
    return 0;
  } catch (error) {
    if (error instanceof UsageError) {
      writeError({ message: error.message });
      return EXIT_USAGE;
    }
    if (error instanceof HttpError) {
      writeError({ status: error.status, message: error.message });
      return EXIT_FAILURE;
    }
    if (error instanceof BlockedError) {
      writeError({ message: error.message, ...error.details });
      return EXIT_BLOCKED;
    }
    writeError({ message: error.message, cause: error.cause?.code });
    return EXIT_FAILURE;
  }
}

process.exitCode = await main(process.argv.slice(2));
