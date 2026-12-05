import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { BlockedError, HttpError, createClient, handlers } from './commands.mjs';
import * as lib from './lib.mjs';

const REPO_ID = '0cb23e0e-1ac4-4db9-9cbe-55469d6f7a9d';
const REVIEWED_SHA = 'a'.repeat(40);
const NEWER_SHA = 'b'.repeat(40);
const target = {
  organization: 'org',
  project: 'proj',
  repository: 'repo',
  repositoryId: REPO_ID,
  ciPipelineDefinitionId: 8,
};

function fakeServer(routes) {
  const calls = [];
  async function request(method, url, body) {
    calls.push({ method, url, body });
    const path = new URL(url).pathname;
    const route = routes.find((r) => r.method === method && path.endsWith(r.path));
    if (!route) {
      throw new Error(`Unexpected ${method} ${path}`);
    }
    return { body: route.body, headers: new Headers(route.headers ?? {}) };
  }
  return { request, calls, writes: () => calls.filter((c) => c.method !== 'GET') };
}

function pullRequest(overrides = {}) {
  return {
    pullRequestId: 15,
    status: 'active',
    mergeStatus: 'succeeded',
    sourceRefName: 'refs/heads/feat/x',
    targetRefName: 'refs/heads/main',
    lastMergeSourceCommit: { commitId: REVIEWED_SHA },
    repository: { name: 'repo', project: { id: 'pid', name: 'proj' } },
    ...overrides,
  };
}

function evaluation(status) {
  return { status, configuration: { isBlocking: true, isEnabled: true, type: { displayName: 'Build' } } };
}

function completeServer(pr, evaluations = [evaluation('approved')]) {
  return fakeServer([
    { method: 'GET', path: '/pullrequests/15', body: pr },
    { method: 'GET', path: '/policy/evaluations', body: { value: evaluations } },
    { method: 'PATCH', path: '/pullrequests/15', body: { ...pr, status: 'completed' } },
  ]);
}

function completeArgs(values = {}) {
  return { args: { id: '15' }, values: { commit: REVIEWED_SHA, ...values } };
}

function buildValidation(id, scope, buildDefinitionId = 8) {
  return {
    id,
    isBlocking: true,
    isEnabled: true,
    type: { id: lib.BUILD_VALIDATION_TYPE_ID, displayName: 'Build' },
    settings: { buildDefinitionId, filenamePatterns: ['/*'], scope },
  };
}

const mainScope = { repositoryId: REPO_ID, refName: 'refs/heads/main', matchKind: 'Exact' };

function policyServer(configurations) {
  return fakeServer([
    { method: 'GET', path: '/policy/configurations', body: { value: configurations } },
    { method: 'PUT', path: '/policy/configurations/5', body: buildValidation(5, [mainScope]) },
    { method: 'POST', path: '/policy/configurations', body: buildValidation(9, [mainScope]) },
  ]);
}

describe('pr complete', () => {
  it('needs the reviewed commit on the command line', () => {
    assert.throws(() => lib.parseCommandLine(['pr', 'complete', '15']), /--commit/);
  });

  it('merges at the reviewed commit with no fast-forward and deletes the source branch', async () => {
    const server = completeServer(pullRequest());
    await handlers['pr complete'](server.request, target, completeArgs({ message: 'Merge PR 15' }));
    const [patch] = server.writes();
    assert.equal(patch.method, 'PATCH');
    assert.deepEqual(patch.body, {
      status: 'completed',
      lastMergeSourceCommit: { commitId: REVIEWED_SHA },
      completionOptions: { mergeStrategy: 'noFastForward', deleteSourceBranch: true, mergeCommitMessage: 'Merge PR 15' },
    });
  });

  it('refuses when the source branch moved past the reviewed commit', async () => {
    const server = completeServer(pullRequest({ lastMergeSourceCommit: { commitId: NEWER_SHA } }));
    await assert.rejects(handlers['pr complete'](server.request, target, completeArgs()), BlockedError);
    assert.deepEqual(server.writes(), []);
  });

  it('refuses when the pull request targets another branch', async () => {
    const server = completeServer(pullRequest({ targetRefName: 'refs/heads/release' }));
    await assert.rejects(handlers['pr complete'](server.request, target, completeArgs()), BlockedError);
    assert.deepEqual(server.writes(), []);
  });

  it('refuses while a blocking policy is not approved', async () => {
    const server = completeServer(pullRequest(), [evaluation('approved'), evaluation('running')]);
    await assert.rejects(handlers['pr complete'](server.request, target, completeArgs()), BlockedError);
    assert.deepEqual(server.writes(), []);
  });

  it('refuses when the merge has conflicts', async () => {
    const server = completeServer(pullRequest({ mergeStatus: 'conflicts' }));
    await assert.rejects(handlers['pr complete'](server.request, target, completeArgs()), BlockedError);
    assert.deepEqual(server.writes(), []);
  });
});

describe('policy set-build-validation', () => {
  const run = (server) => handlers['policy set-build-validation'](server.request, target, { args: {}, values: {} });

  it('creates the policy when none exists for the pipeline and branch', async () => {
    const server = policyServer([buildValidation(3, [mainScope], 9)]);
    const result = await run(server);
    assert.equal(result.action, 'created');
    const [post] = server.writes();
    assert.equal(post.method, 'POST');
    assert.deepEqual(post.body.settings.scope, [{ repositoryId: REPO_ID, refName: 'refs/heads/main', matchKind: 'exact' }]);
  });

  it('updates the existing single-scope policy instead of creating a duplicate', async () => {
    const server = policyServer([buildValidation(5, [mainScope])]);
    const result = await run(server);
    assert.equal(result.action, 'updated');
    assert.deepEqual(server.writes().map((w) => w.method), ['PUT']);
  });

  it('refuses when two policies already match', async () => {
    const server = policyServer([buildValidation(5, [mainScope]), buildValidation(6, [mainScope])]);
    await assert.rejects(run(server), /5, 6/);
    assert.deepEqual(server.writes(), []);
  });

  it('refuses to narrow a policy that has several scopes', async () => {
    const devScope = { ...mainScope, refName: 'refs/heads/dev' };
    const server = policyServer([buildValidation(7, [mainScope, devScope])]);
    await assert.rejects(run(server), /\b7\b/);
    assert.deepEqual(server.writes(), []);
  });

  it('refuses to narrow a policy scoped to every repository', async () => {
    const server = policyServer([buildValidation(8, [{ repositoryId: null, refName: 'refs/heads/main', matchKind: 'Exact' }])]);
    await assert.rejects(run(server), /\b8\b/);
    assert.deepEqual(server.writes(), []);
  });
});

describe('client', () => {
  const respond = (status, contentType, text) => async () => new Response(text, { status, headers: { 'content-type': contentType } });

  it('treats a 203 sign-in page as an error', async () => {
    const request = createClient('token', respond(203, 'text/html', '<html>sign in</html>'));
    await assert.rejects(request('GET', 'https://dev.azure.com/x'), (e) => e instanceof HttpError && e.status === 203);
  });

  it('treats a non-JSON success as an error', async () => {
    const request = createClient('token', respond(200, 'text/plain', 'ok'));
    await assert.rejects(request('GET', 'https://dev.azure.com/x'), HttpError);
  });

  it('returns the parsed JSON body', async () => {
    const request = createClient('token', respond(200, 'application/json; charset=utf-8', '{"count":1}'));
    assert.deepEqual((await request('GET', 'https://dev.azure.com/x')).body, { count: 1 });
  });

  it('never echoes a fetch error that carries the authorization header', async () => {
    const leakyFetch = async () => {
      throw new TypeError('Headers.append: "Bearer token-value" is an invalid header value.');
    };
    const request = createClient('token-value', leakyFetch);
    await assert.rejects(request('GET', 'https://dev.azure.com/x'), (e) => !e.message.includes('token-value'));
  });

  it('refuses a malformed token without showing it', () => {
    assert.throws(() => createClient('first\r\nsecond'), (e) => !e.message.includes('first') && !e.message.includes('second'));
  });
});

describe('tokenFromAzOutput', () => {
  it('returns the trimmed token', () => {
    assert.equal(lib.tokenFromAzOutput('eyJ0.abc-_9\r\n'), 'eyJ0.abc-_9');
  });

  it('rejects empty or malformed output without showing it', () => {
    for (const output of ['', '  \n', 'first\nsecond', 'has space', 'Beareré']) {
      assert.throws(() => lib.tokenFromAzOutput(output), (e) => e.message === 'az returned no usable access token.', JSON.stringify(output));
    }
  });
});
