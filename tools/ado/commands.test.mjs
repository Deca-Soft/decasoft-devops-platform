import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import * as commands from './commands.mjs';
import { BlockedError, HttpError, createClient, getAzToken, handlers } from './commands.mjs';
import * as lib from './lib.mjs';

const { CompletionFailedError, UnconfirmedCompletionError } = commands;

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
const config = { ...target };
const noWait = { sleep: async () => {} };

function fakeServer(routes) {
  const calls = [];
  async function request(method, url, body) {
    calls.push({ method, url, body });
    const path = new URL(url).pathname;
    const route = routes.find((r) => r.method === method && path.endsWith(r.path));
    if (!route) {
      throw new Error(`Unexpected ${method} ${path}`);
    }
    const responseBody = route.bodies ? (route.bodies.length > 1 ? route.bodies.shift() : route.bodies[0]) : route.body;
    if (responseBody instanceof Error) {
      throw responseBody;
    }
    return { body: responseBody, headers: new Headers(route.headers ?? {}) };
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

  it('prints the completed pull request with the same fields as before', async () => {
    const server = completeServer(pullRequest());
    const result = await handlers['pr complete'](server.request, target, completeArgs(), noWait);
    assert.equal(result.status, 'completed');
    assert.deepEqual(Object.keys(result), [
      'id', 'title', 'status', 'isDraft', 'mergeStatus', 'source', 'target', 'createdBy', 'creationDate', 'closedDate',
      'lastMergeSourceCommit', 'lastMergeCommit', 'url', 'completionQueueTime',
    ]);
  });

  function afterPatchServer(rereads, patched = pullRequest({ mergeStatus: 'queued' })) {
    return fakeServer([
      { method: 'GET', path: '/pullrequests/15', bodies: [pullRequest(), ...rereads] },
      { method: 'GET', path: '/policy/evaluations', body: { value: [evaluation('approved')] } },
      { method: 'PATCH', path: '/pullrequests/15', body: patched },
    ]);
  }

  function recordingSleep() {
    const delays = [];
    return { delays, sleep: async (ms) => { delays.push(ms); } };
  }

  const prReads = (server) => server.calls.filter((c) => c.method === 'GET' && new URL(c.url).pathname.endsWith('/pullrequests/15')).length;

  it('reports a requested but unconfirmed completion, not a refusal, when the pull request stays active', async () => {
    const server = afterPatchServer([pullRequest({ mergeStatus: 'queued' })]);
    const clock = recordingSleep();
    await assert.rejects(
      handlers['pr complete'](server.request, target, completeArgs(), clock),
      (e) => e instanceof UnconfirmedCompletionError && !(e instanceof BlockedError) && /pr show 15/.test(e.message) &&
        e.details.requested === true && e.details.status === 'active' && e.details.mergeStatus === 'queued');
    assert.deepEqual(clock.delays, [2000, 2000, 2000, 2000, 2000]);
    assert.equal(prReads(server), 6);
  });

  it('reports an unconfirmed completion when a re-read fails after the completion request', async () => {
    const server = afterPatchServer([new Error('Request to Azure DevOps failed (TypeError, ECONNRESET).')]);
    await assert.rejects(
      handlers['pr complete'](server.request, target, completeArgs(), noWait),
      (e) => e instanceof UnconfirmedCompletionError && e.details.requested === true && e.details.mergeStatus === 'queued');
  });

  it('stops polling and fails with the merge status as soon as the merge has failed', async () => {
    const server = afterPatchServer([pullRequest({ mergeStatus: 'rejectedByPolicy' })]);
    const clock = recordingSleep();
    await assert.rejects(
      handlers['pr complete'](server.request, target, completeArgs(), clock),
      (e) => e instanceof CompletionFailedError && e.details.requested === true && e.details.mergeStatus === 'rejectedByPolicy');
    assert.equal(clock.delays.length, 1);
  });

  it('does not poll when the completion request itself answers with a failed merge', async () => {
    const server = afterPatchServer([], pullRequest({ mergeStatus: 'failure' }));
    const clock = recordingSleep();
    await assert.rejects(
      handlers['pr complete'](server.request, target, completeArgs(), clock),
      (e) => e instanceof CompletionFailedError && e.details.mergeStatus === 'failure');
    assert.deepEqual(clock.delays, []);
  });

  it('fails with both commit ids when the completed pull request merged another commit', async () => {
    const server = afterPatchServer([], pullRequest({ status: 'completed', lastMergeSourceCommit: { commitId: NEWER_SHA } }));
    await assert.rejects(
      handlers['pr complete'](server.request, target, completeArgs(), noWait),
      (e) => e instanceof CompletionFailedError && e.message.includes(REVIEWED_SHA) && e.message.includes(NEWER_SHA));
  });

  it('succeeds when a re-read shows the queued merge finished', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/pullrequests/15', bodies: [pullRequest(), pullRequest({ status: 'completed' })] },
      { method: 'GET', path: '/policy/evaluations', body: { value: [evaluation('approved')] } },
      { method: 'PATCH', path: '/pullrequests/15', body: pullRequest({ mergeStatus: 'queued' }) },
    ]);
    const result = await handlers['pr complete'](server.request, target, completeArgs(), noWait);
    assert.equal(result.status, 'completed');
    assert.deepEqual(server.writes().map((w) => w.method), ['PATCH']);
  });
});

describe('target overrides', () => {
  it('pipeline runs refuses, before any request, when no pipeline definition applies', async () => {
    const server = fakeServer([{ method: 'GET', path: '/build/builds', body: { value: [] } }]);
    const elsewhere = lib.resolveTarget(config, { org: 'other-org' });
    await assert.rejects(handlers['pipeline runs'](server.request, elsewhere, { args: {}, values: {} }), (e) => e instanceof lib.UsageError && /--pipeline/.test(e.message));
    assert.deepEqual(server.calls, []);
  });

  it('pipeline runs queries the definition given with --pipeline', async () => {
    const server = fakeServer([{ method: 'GET', path: '/build/builds', body: { value: [] } }]);
    const elsewhere = lib.resolveTarget(config, { project: 'other-project', pipeline: '12' });
    await handlers['pipeline runs'](server.request, elsewhere, { args: {}, values: {} });
    assert.equal(new URL(server.calls[0].url).searchParams.get('definitions'), '12');
  });

  it('policy set-build-validation refuses, before any request, when --project points elsewhere without --pipeline', async () => {
    const server = policyServer([]);
    const elsewhere = lib.resolveTarget(config, { project: 'other-project' });
    await assert.rejects(handlers['policy set-build-validation'](server.request, elsewhere, { args: {}, values: {} }), /--pipeline/);
    assert.deepEqual(server.calls, []);
  });

  it('policy set-build-validation refuses, before any request, when --repo alone points at another repository without --pipeline', async () => {
    const server = policyServer([]);
    const elsewhere = lib.resolveTarget(config, { repo: 'other-repo' });
    await assert.rejects(handlers['policy set-build-validation'](server.request, elsewhere, { args: {}, values: {} }), /--pipeline/);
    assert.deepEqual(server.calls, []);
  });

  it('policy list in another project looks the repository up by name instead of using the configured id', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/git/repositories/repo', body: { id: 'other-repo-id' } },
      { method: 'GET', path: '/policy/configurations', body: { value: [] } },
    ]);
    const elsewhere = lib.resolveTarget(config, { project: 'other-project' });
    await handlers['policy list'](server.request, elsewhere, { args: {}, values: {} });
    assert.equal(new URL(server.calls[0].url).pathname, '/org/other-project/_apis/git/repositories/repo');
  });
});

describe('getAzToken', () => {
  const COMSPEC = 'C:\\Windows\\system32\\cmd.exe';

  function fakeExecFile(stdout = 'tok.en\n') {
    const calls = [];
    const execFileImpl = (file, args, options, callback) => {
      calls.push({ file, args, options });
      callback(null, stdout, '');
    };
    return { execFileImpl, calls };
  }

  it('on Windows, runs az through cmd.exe with the current directory left out of the command search', async () => {
    const fake = fakeExecFile();
    assert.equal(await getAzToken(fake.execFileImpl, 'win32', { ComSpec: COMSPEC, Path: 'C:\\tools' }), 'tok.en');
    const [call] = fake.calls;
    assert.equal(call.file, COMSPEC);
    assert.deepEqual(call.args.slice(0, 3), ['/d', '/c', 'az']);
    assert.equal(call.options.env.NoDefaultCurrentDirectoryInExePath, '1');
    assert.equal(call.options.env.Path, 'C:\\tools');
  });

  it('overrides a differently cased NoDefaultCurrentDirectoryInExePath the caller set', async () => {
    const fake = fakeExecFile();
    await getAzToken(fake.execFileImpl, 'win32', { ComSpec: COMSPEC, nodefaultcurrentdirectoryinexepath: '0' });
    const entries = Object.entries(fake.calls[0].options.env).filter(([k]) => k.toLowerCase() === 'nodefaultcurrentdirectoryinexepath');
    assert.deepEqual(entries, [['NoDefaultCurrentDirectoryInExePath', '1']]);
  });

  it('uses the System32 cmd.exe, never a bare name searched from the current directory', async () => {
    const fake = fakeExecFile();
    await getAzToken(fake.execFileImpl, 'win32', { SystemRoot: 'C:\\Windows' });
    assert.equal(fake.calls[0].file, 'C:\\Windows\\System32\\cmd.exe');
  });

  it('prefers the System32 cmd.exe over ComSpec', async () => {
    const fake = fakeExecFile();
    await getAzToken(fake.execFileImpl, 'win32', { SystemRoot: 'C:\\Windows', ComSpec: 'D:\\elsewhere\\cmd.exe' });
    assert.equal(fake.calls[0].file, 'C:\\Windows\\System32\\cmd.exe');
  });

  it('refuses a ComSpec on a network share', async () => {
    for (const comSpec of ['\\\\server\\share\\cmd.exe', '//server/share/cmd.exe']) {
      const fake = fakeExecFile();
      await assert.rejects(getAzToken(fake.execFileImpl, 'win32', { ComSpec: comSpec }), /cmd\.exe/, comSpec);
      assert.deepEqual(fake.calls, [], comSpec);
    }
  });

  it('refuses to start anything when no absolute cmd.exe path is known', async () => {
    const fake = fakeExecFile();
    await assert.rejects(getAzToken(fake.execFileImpl, 'win32', { ComSpec: 'cmd.exe' }), /cmd\.exe/);
    assert.deepEqual(fake.calls, []);
  });

  it('runs az directly elsewhere', async () => {
    const fake = fakeExecFile();
    await getAzToken(fake.execFileImpl, 'linux', { PATH: '/usr/bin' });
    assert.equal(fake.calls[0].file, 'az');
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

describe('pipeline create', () => {
  const values = { name: 'Nightly', yaml: 'azure-pipelines-nightly.yml' };
  const run = (server, overrides = {}) => handlers['pipeline create'](server.request, target, { args: {}, values: { ...values, ...overrides } });
  const nightly = (overrides = {}) => ({
    id: 12,
    name: 'Nightly',
    folder: '\\',
    configuration: { type: 'yaml', path: '/azure-pipelines-nightly.yml', repository: { id: REPO_ID, type: 'azureReposGit' } },
    ...overrides,
  });

  it('creates a YAML pipeline on the configured repository when the name is free', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/pipelines', body: { value: [{ id: 8, name: 'CI' }] } },
      { method: 'POST', path: '/pipelines', body: nightly() },
    ]);
    const result = await run(server);
    assert.equal(result.action, 'created');
    assert.equal(result.pipeline.id, 12);
    const [post] = server.writes();
    assert.deepEqual(post.body, {
      name: 'Nightly',
      folder: '\\',
      configuration: { type: 'yaml', path: '/azure-pipelines-nightly.yml', repository: { id: REPO_ID, type: 'azureReposGit' } },
    });
  });

  it('creates in the root folder when the same name exists only in another folder', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/pipelines', body: { value: [{ id: 30, name: 'Nightly', folder: '\\archive' }] } },
      { method: 'POST', path: '/pipelines', body: nightly() },
    ]);
    const result = await run(server);
    assert.equal(result.action, 'created');
    assert.deepEqual(server.calls.map((c) => c.method), ['GET', 'POST']);
  });

  it('reports the existing pipeline instead of creating a second one for the same file', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/pipelines', body: { value: [{ id: 12, name: 'nightly' }] } },
      { method: 'GET', path: '/pipelines/12', body: nightly() },
    ]);
    const result = await run(server);
    assert.equal(result.action, 'exists');
    assert.deepEqual(server.writes(), []);
  });

  it('refuses when the name already runs another YAML file', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/pipelines', body: { value: [{ id: 12, name: 'Nightly' }] } },
      { method: 'GET', path: '/pipelines/12', body: nightly({ configuration: { type: 'yaml', path: '/other.yml', repository: { id: REPO_ID } } }) },
    ]);
    await assert.rejects(run(server), /other\.yml/);
    assert.deepEqual(server.writes(), []);
  });

  it('refuses when the name already runs the same file from another repository', async () => {
    const server = fakeServer([
      { method: 'GET', path: '/pipelines', body: { value: [{ id: 12, name: 'Nightly' }] } },
      { method: 'GET', path: '/pipelines/12', body: nightly({ configuration: { type: 'yaml', path: '/azure-pipelines-nightly.yml', repository: { id: 'another-repo' } } }) },
    ]);
    await assert.rejects(run(server), /already named/);
    assert.deepEqual(server.writes(), []);
  });

  it('reads every page of pipelines before deciding the name is free', async () => {
    const calls = [];
    const pages = [
      { body: { value: [{ id: 8, name: 'CI' }] }, headers: new Headers({ 'x-ms-continuationtoken': 'next' }) },
      { body: { value: [{ id: 12, name: 'Nightly' }] }, headers: new Headers() },
    ];
    const request = async (method, url) => {
      calls.push({ method, url });
      return new URL(url).pathname.endsWith('/pipelines/12') ? { body: nightly(), headers: new Headers() } : pages.shift();
    };
    const result = await handlers['pipeline create'](request, target, { args: {}, values });
    assert.equal(result.action, 'exists');
    assert.equal(new URL(calls[1].url).searchParams.get('continuationToken'), 'next');
    assert.deepEqual(calls.map((call) => call.method), ['GET', 'GET', 'GET']);
  });

  it('refuses a path that leaves the repository before any request', async () => {
    const server = fakeServer([]);
    await assert.rejects(run(server, { yaml: '../elsewhere.yml' }), lib.UsageError);
    assert.deepEqual(server.calls, []);
  });
});

describe('pipeline run', () => {
  it('queues one run of the given pipeline on main', async () => {
    const server = fakeServer([{ method: 'POST', path: '/pipelines/12/runs', body: { id: 300, name: '20261206.1', state: 'inProgress', pipeline: { id: 12 } } }]);
    const result = await handlers['pipeline run'](server.request, target, { args: {}, values: { pipeline: '12' } });
    assert.deepEqual(server.calls.map((c) => c.method), ['POST']);
    assert.deepEqual(server.calls[0].body, { resources: { repositories: { self: { refName: 'refs/heads/main' } } } });
    assert.equal(result.id, 300);
    assert.equal(result.state, 'inProgress');
  });

  it('needs the pipeline on the command line instead of falling back to CI', () => {
    assert.throws(() => lib.parseCommandLine(['pipeline', 'run']), (e) => e instanceof lib.UsageError && /--pipeline/.test(e.message));
  });
});

describe('pipeline list', () => {
  it('lists every pipeline with its id, name and folder across pages', async () => {
    const pages = [
      { body: { value: [{ id: 8, name: 'CI', folder: '\\', revision: 3 }] }, headers: new Headers({ 'x-ms-continuationtoken': 'next' }) },
      { body: { value: [{ id: 12, name: 'Nightly', folder: '\\'}] }, headers: new Headers() },
    ];
    const urls = [];
    const request = async (method, url) => {
      urls.push(url);
      return pages.shift();
    };
    const result = await handlers['pipeline list'](request, target, { args: {}, values: {} });
    assert.deepEqual(result, [{ id: 8, name: 'CI', folder: '\\'}, { id: 12, name: 'Nightly', folder: '\\'}]);
    assert.equal(new URL(urls[1]).searchParams.get('continuationToken'), 'next');
  });
});
