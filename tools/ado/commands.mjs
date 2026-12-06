import { execFile } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import {
  POLICY_EVALUATIONS_API_VERSION,
  apiUrl,
  azTokenProcess,
  blockingEvaluations,
  buildBuildValidationPolicy,
  buildCompletePrBody,
  buildCreatePrBody,
  buildUpdateDescriptionBody,
  completionRefusal,
  findBuildValidationPolicies,
  findOverlappingBuildValidationPolicies,
  httpErrorMessage,
  normaliseDescription,
  parseCommitSha,
  parsePathFilter,
  parsePositiveInt,
  parsePrStatus,
  parseTop,
  policiesForBranch,
  policyArtifactId,
  repoPath,
  requirePipelineDefinitionId,
  summariseBuilds,
  summariseEvaluations,
  summarisePolicies,
  summarisePullRequest,
  summarisePullRequestListItem,
  toRefName,
  tokenFromAzOutput,
} from './lib.mjs';

const MAX_POLICY_PAGES = 20;
const AZURE_DEVOPS_RESOURCE = '499b84ac-1321-427f-aa17-267ca6975798';
const COMPLETION_CHECKS = 5;
const COMPLETION_CHECK_DELAY_MS = 2000;

const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

export async function getAzToken(execFileImpl = execFile, platform = process.platform, env = process.env) {
  const azArgs = ['account', 'get-access-token', '--resource', AZURE_DEVOPS_RESOURCE, '--query', 'accessToken', '-o', 'tsv'];
  const { file, args, env: childEnv } = azTokenProcess(platform, env, azArgs);
  return new Promise((resolve, reject) => {
    execFileImpl(file, args, { windowsHide: true, maxBuffer: 1024 * 1024, env: childEnv }, (error, stdout, stderr) => {
      if (error) {
        const firstLine = String(stderr).split(/\r?\n/).find((l) => l.trim() !== '') ?? 'no output';
        reject(new Error(`az account get-access-token failed: ${firstLine.slice(0, 300)}`));
        return;
      }
      try {
        resolve(tokenFromAzOutput(stdout));
      } catch (invalid) {
        reject(invalid);
      }
    });
  });
}

export class HttpError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

export class BlockedError extends Error {
  constructor(message, details) {
    super(message);
    this.details = details;
  }
}

export function createClient(token, fetchImpl = globalThis.fetch) {
  const bearer = tokenFromAzOutput(token);
  return async function request(method, url, body) {
    const headers = { Authorization: `Bearer ${bearer}`, Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    let response;
    let text;
    try {
      response = await fetchImpl(url, {
        method,
        headers,
        body: body === undefined ? undefined : JSON.stringify(body),
        redirect: 'manual',
      });
      text = await response.text();
    } catch (error) {
      // fetch errors can quote header values, so only the error's name and code leave this function.
      const code = error?.cause?.code ?? error?.code;
      const detail = typeof code === 'string' && /^[A-Z0-9_]+$/.test(code) ? `${error.name}, ${code}` : String(error?.name);
      throw new Error(`Request to Azure DevOps failed (${detail}).`);
    }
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

export const handlers = {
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

  async 'pr complete'(request, target, { args, values }, { sleep = wait } = {}) {
    const id = parsePositiveInt('<id>', args.id);
    const commitId = parseCommitSha(values.commit);
    const targetRefName = toRefName(values.target ?? 'main');
    const pr = await getPullRequest(request, target, id);
    const refusal = completionRefusal(pr, { commitId, targetRefName });
    if (refusal) {
      throw new BlockedError(refusal, { mergeStatus: pr.mergeStatus });
    }
    const blocking = blockingEvaluations(await getEvaluations(request, target, pr));
    if (blocking.length > 0) {
      throw new BlockedError(`Pull request ${id} cannot be completed yet.`, { mergeStatus: pr.mergeStatus, blockingPolicies: blocking });
    }
    const body = buildCompletePrBody(commitId, values.message);
    let { body: completed } = await request('PATCH', apiUrl(target, repoPath(target, `/pullrequests/${id}`)), body);
    // The merge runs asynchronously, so the PATCH can answer while the pull request is still active.
    for (let check = 0; completed.status === 'active' && check < COMPLETION_CHECKS; check++) {
      await sleep(COMPLETION_CHECK_DELAY_MS);
      completed = await getPullRequest(request, target, id);
    }
    if (completed.status !== 'completed') {
      const stillBlocking = blockingEvaluations(await getEvaluations(request, target, completed));
      const details = { status: completed.status, mergeStatus: completed.mergeStatus };
      if (stillBlocking.length > 0) {
        throw new BlockedError(`Pull request ${id} was not completed.`, { ...details, blockingPolicies: stillBlocking });
      }
      throw new BlockedError(`Pull request ${id} is still ${completed.status} after the completion request.`, details);
    }
    return { ...summarisePullRequest(target.organization, completed), completionQueueTime: completed.completionQueueTime };
  },

  async 'pipeline runs'(request, target, { values }) {
    const top = parseTop(values.top, 5);
    const definitionId = requirePipelineDefinitionId(target);
    const { body } = await request('GET', apiUrl(target, 'build/builds', {
      definitions: definitionId,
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
    const buildDefinitionId = requirePipelineDefinitionId(target);
    const repositoryId = await resolveRepositoryId(request, target);
    const configurations = await listPolicyConfigurations(request, target);
    const overlapping = findOverlappingBuildValidationPolicies(configurations, { repositoryId, refName, buildDefinitionId });
    if (overlapping.length > 0) {
      throw new Error(`Build-validation policies for this pipeline also cover other repositories or branches (ids ${overlapping.map((c) => c.id).join(', ')}); change them by hand.`);
    }
    const existing = findBuildValidationPolicies(configurations, { repositoryId, refName, buildDefinitionId });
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
