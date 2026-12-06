import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  BUILD_VALIDATION_TYPE_ID,
  MAX_DESCRIPTION_LENGTH,
  UsageError,
  apiUrl,
  blockingEvaluations,
  buildBuildValidationPolicy,
  buildCompletePrBody,
  buildCreatePrBody,
  completionRefusal,
  findBuildValidationPolicies,
  findOverlappingBuildValidationPolicies,
  httpErrorMessage,
  normaliseDescription,
  parseCommandLine,
  parseCommitSha,
  parsePathFilter,
  parsePipelineName,
  parsePositiveInt,
  parsePrStatus,
  parseTop,
  parseYamlPath,
  policiesForBranch,
  policyArtifactId,
  repoPath,
  resolveTarget,
  summariseBuilds,
  summarisePolicies,
  summarisePullRequest,
  toRefName,
  usageText,
} from './lib.mjs';

const REPO_ID = '0cb23e0e-1ac4-4db9-9cbe-55469d6f7a9d';
const OTHER_REPO_ID = '11111111-2222-3333-4444-555555555555';
const SHA = 'a'.repeat(40);
const config = {
  organization: 'org',
  project: 'proj',
  repository: 'repo',
  repositoryId: REPO_ID,
  ciPipelineDefinitionId: 8,
};

function buildValidation(id, { repositoryId = REPO_ID, refName = 'refs/heads/main', buildDefinitionId = 8, matchKind = 'Exact' } = {}) {
  return {
    id,
    isBlocking: true,
    isEnabled: true,
    type: { id: BUILD_VALIDATION_TYPE_ID, displayName: 'Build' },
    settings: { buildDefinitionId, filenamePatterns: ['/*'], scope: [{ repositoryId, refName, matchKind }] },
  };
}

describe('parseCommandLine', () => {
  it('parses a command with a positional and target overrides', () => {
    const parsed = parseCommandLine(['pr', 'show', '15', '--org', 'other']);
    assert.deepEqual(parsed.name, 'pr show');
    assert.deepEqual(parsed.args, { id: '15' });
    assert.equal(parsed.values.org, 'other');
  });

  it('rejects an unknown command', () => {
    assert.throws(() => parseCommandLine(['pr', 'delete', '1']), UsageError);
  });

  it('rejects a flag the command does not take', () => {
    assert.throws(() => parseCommandLine(['pr', 'list', '--bypass']), UsageError);
  });

  it('rejects a missing required flag', () => {
    assert.throws(() => parseCommandLine(['pr', 'create', '--source', 'feat/x', '--title', 'T']), /--description-file/);
  });

  it('rejects a blank required flag', () => {
    assert.throws(() => parseCommandLine(['pr', 'create', '--source', ' ', '--title', 'T', '--description-file', 'd.md']), /--source/);
  });

  it('accepts --pipeline only on the commands that use a pipeline definition', () => {
    assert.equal(parseCommandLine(['pipeline', 'runs', '--pipeline', '12']).values.pipeline, '12');
    assert.equal(parseCommandLine(['policy', 'set-build-validation', '--pipeline', '12']).values.pipeline, '12');
    assert.throws(() => parseCommandLine(['pr', 'list', '--pipeline', '12']), UsageError);
  });

  it('rejects a missing or extra positional', () => {
    assert.throws(() => parseCommandLine(['pr', 'show']), UsageError);
    assert.throws(() => parseCommandLine(['pr', 'show', '1', '2']), UsageError);
  });
});

describe('resolveTarget', () => {
  it('uses config defaults including the repository id', () => {
    assert.deepEqual(resolveTarget(config, {}), {
      organization: 'org', project: 'proj', repository: 'repo', repositoryId: REPO_ID, ciPipelineDefinitionId: 8,
    });
  });

  it('drops the configured repository id when --repo overrides the repository', () => {
    const target = resolveTarget(config, { repo: 'other', org: 'o2', project: 'p2' });
    assert.equal(target.repository, 'other');
    assert.equal(target.repositoryId, undefined);
    assert.equal(target.organization, 'o2');
    assert.equal(target.project, 'p2');
  });

  it('drops the configured repository id and pipeline when --org or --project points elsewhere without --repo', () => {
    for (const values of [{ org: 'o2' }, { project: 'p2' }]) {
      const target = resolveTarget(config, values);
      assert.equal(target.repository, 'repo', JSON.stringify(values));
      assert.equal(target.repositoryId, undefined, JSON.stringify(values));
      assert.equal(target.ciPipelineDefinitionId, undefined, JSON.stringify(values));
    }
  });

  it('takes the pipeline definition from --pipeline', () => {
    assert.equal(resolveTarget(config, { project: 'p2', pipeline: '12' }).ciPipelineDefinitionId, 12);
    assert.throws(() => resolveTarget(config, { pipeline: '0' }), /--pipeline/);
  });

  it('drops the configured pipeline when only --repo changes', () => {
    assert.equal(resolveTarget(config, { repo: 'other' }).ciPipelineDefinitionId, undefined);
  });

  it('describes the overrides as the code applies them', () => {
    const text = usageText();
    assert.doesNotMatch(text, /give --repo/);
    assert.match(text, /config\.json's repository name/);
    assert.match(text, /--org, --project or --repo/);
  });

  it('rejects a config without a pipeline definition id', () => {
    assert.throws(() => resolveTarget({ ...config, ciPipelineDefinitionId: undefined }, {}), UsageError);
  });
});

describe('number and status parsing', () => {
  it('accepts positive integers only', () => {
    assert.equal(parsePositiveInt('<id>', '15'), 15);
    for (const bad of ['0', '-1', '1.5', 'abc', '15abc', '', '99999999999']) {
      assert.throws(() => parsePositiveInt('<id>', bad), UsageError, bad);
    }
  });

  it('caps --top and falls back to the default', () => {
    assert.equal(parseTop(undefined, 5), 5);
    assert.equal(parseTop('100', 5), 100);
    assert.throws(() => parseTop('101', 5), UsageError);
  });

  it('accepts only the listed pull request statuses', () => {
    assert.equal(parsePrStatus(undefined), 'active');
    assert.equal(parsePrStatus('all'), 'all');
    assert.throws(() => parsePrStatus('draft'), UsageError);
  });
});

describe('toRefName', () => {
  it('prefixes a short branch name and keeps a full ref', () => {
    assert.equal(toRefName('feat/DOP-25-ado-cli'), 'refs/heads/feat/DOP-25-ado-cli');
    assert.equal(toRefName('refs/heads/main'), 'refs/heads/main');
  });

  it('rejects empty names and whitespace', () => {
    assert.throws(() => toRefName(''), UsageError);
    assert.throws(() => toRefName('a b'), UsageError);
  });
});

describe('normaliseDescription', () => {
  it('strips a BOM and normalises line endings', () => {
    assert.equal(normaliseDescription('﻿line 1\r\nline 2'), 'line 1\nline 2');
  });

  it('rejects an empty description and one over the Azure DevOps limit', () => {
    assert.throws(() => normaliseDescription('  \n'), UsageError);
    assert.equal(normaliseDescription('x'.repeat(MAX_DESCRIPTION_LENGTH)).length, MAX_DESCRIPTION_LENGTH);
    assert.throws(() => normaliseDescription('x'.repeat(MAX_DESCRIPTION_LENGTH + 1)), /4001/);
  });
});

describe('parsePathFilter', () => {
  it('splits the default filter', () => {
    assert.deepEqual(parsePathFilter(undefined), ['/*', '!/docs/*', '!*.md']);
  });

  it('trims and drops empty entries', () => {
    assert.deepEqual(parsePathFilter(' /src/* ; ;!*.md; '), ['/src/*', '!*.md']);
  });

  it('rejects relative paths, empty filters and filters with no include', () => {
    assert.throws(() => parsePathFilter('/*;docs/*'), /docs\/\*/);
    assert.throws(() => parsePathFilter(' ; '), UsageError);
    assert.throws(() => parsePathFilter('!/docs/*'), /include/);
  });
});

describe('URLs', () => {
  it('encodes path parts and always sets the api version', () => {
    const url = new URL(apiUrl({ organization: 'my org', project: 'p/x' }, 'git/repositories/r/pullrequests', { 'searchCriteria.status': 'all', $top: 3, skipped: undefined }));
    assert.equal(url.pathname, '/my%20org/p%2Fx/_apis/git/repositories/r/pullrequests');
    assert.equal(url.searchParams.get('searchCriteria.status'), 'all');
    assert.equal(url.searchParams.get('$top'), '3');
    assert.equal(url.searchParams.has('skipped'), false);
    assert.equal(url.searchParams.get('api-version'), '7.1');
  });

  it('prefers the repository id over the name', () => {
    assert.equal(repoPath({ repository: 'repo', repositoryId: REPO_ID }, '/pullrequests'), `git/repositories/${REPO_ID}/pullrequests`);
    assert.equal(repoPath({ repository: 'my repo' }), 'git/repositories/my%20repo');
  });

  it('builds the policy artifact id of a pull request', () => {
    assert.equal(policyArtifactId('proj-guid', 15), 'vstfs:///CodeReview/CodeReviewId/proj-guid/15');
  });
});

describe('request bodies', () => {
  it('builds a create body targeting main by default', () => {
    assert.deepEqual(buildCreatePrBody({ source: 'feat/x', title: 'T', description: 'D' }), {
      sourceRefName: 'refs/heads/feat/x', targetRefName: 'refs/heads/main', title: 'T', description: 'D',
    });
  });

  it('refuses a pull request from a branch into itself', () => {
    assert.throws(() => buildCreatePrBody({ source: 'main', target: 'refs/heads/main', title: 'T', description: 'D' }), UsageError);
  });

  it('completes at the given commit with no fast forward and source branch deletion', () => {
    assert.deepEqual(buildCompletePrBody(SHA, 'Merge PR 15'), {
      status: 'completed',
      lastMergeSourceCommit: { commitId: SHA },
      completionOptions: { mergeStrategy: 'noFastForward', deleteSourceBranch: true, mergeCommitMessage: 'Merge PR 15' },
    });
    assert.equal('mergeCommitMessage' in buildCompletePrBody(SHA, undefined).completionOptions, false);
  });

  it('accepts only a full commit SHA and lower-cases it', () => {
    assert.equal(parseCommitSha(SHA.toUpperCase()), SHA);
    for (const bad of [undefined, 'abc', `${SHA}0`, 'g'.repeat(40)]) {
      assert.throws(() => parseCommitSha(bad), UsageError, String(bad));
    }
  });

  it('allows completion only for an active PR on the expected target at the reviewed commit without conflicts', () => {
    const expected = { commitId: SHA, targetRefName: 'refs/heads/main' };
    const pr = { pullRequestId: 1, status: 'active', mergeStatus: 'succeeded', targetRefName: 'refs/heads/main', lastMergeSourceCommit: { commitId: SHA.toUpperCase() } };
    assert.equal(completionRefusal(pr, expected), undefined);
    assert.match(completionRefusal({ ...pr, status: 'completed' }, expected), /completed/);
    assert.match(completionRefusal({ ...pr, targetRefName: 'refs/heads/dev' }, expected), /refs\/heads\/dev/);
    assert.match(completionRefusal({ ...pr, lastMergeSourceCommit: { commitId: 'b'.repeat(40) } }, expected), /reviewed/);
    assert.match(completionRefusal({ ...pr, lastMergeSourceCommit: undefined }, expected), /no commit/);
    assert.match(completionRefusal({ ...pr, mergeStatus: 'conflicts' }, expected), /conflicts/);
  });

  it('builds a blocking build-validation policy scoped to one branch', () => {
    assert.deepEqual(buildBuildValidationPolicy({ repositoryId: REPO_ID, refName: 'refs/heads/main', buildDefinitionId: 8, filenamePatterns: ['/*'] }), {
      isEnabled: true,
      isBlocking: true,
      type: { id: BUILD_VALIDATION_TYPE_ID },
      settings: {
        buildDefinitionId: 8,
        queueOnSourceUpdateOnly: true,
        manualQueueOnly: false,
        displayName: null,
        validDuration: 720,
        filenamePatterns: ['/*'],
        scope: [{ repositoryId: REPO_ID, refName: 'refs/heads/main', matchKind: 'exact' }],
      },
    });
  });
});

describe('policy matching', () => {
  const projectWide = { id: 1, type: { id: 'x', displayName: 'Path length' }, settings: { scope: [{ repositoryId: null }] } };
  const otherRepo = buildValidation(2, { repositoryId: OTHER_REPO_ID });
  const otherBranch = buildValidation(3, { refName: 'refs/heads/dev' });
  const prefix = buildValidation(4, { refName: 'refs/heads/', matchKind: 'Prefix' });
  const exact = buildValidation(5, { repositoryId: REPO_ID.toUpperCase() });
  const noScope = { id: 6, type: { id: 'y', displayName: 'Other' }, settings: {} };

  it('keeps project-wide, prefix and exact policies for the branch and drops other repos and branches', () => {
    const ids = policiesForBranch([projectWide, otherRepo, otherBranch, prefix, exact, noScope], REPO_ID, 'refs/heads/main').map((c) => c.id);
    assert.deepEqual(ids, [1, 4, 5, 6]);
  });

  it('finds only the exact build-validation policy for the pipeline, so an update replaces it', () => {
    const otherPipeline = buildValidation(7, { buildDefinitionId: 9 });
    const found = findBuildValidationPolicies([projectWide, otherRepo, otherBranch, prefix, exact, otherPipeline], { repositoryId: REPO_ID, refName: 'refs/heads/main', buildDefinitionId: 8 });
    assert.deepEqual(found.map((c) => c.id), [5]);
  });

  it('flags build-validation policies for the pipeline that also cover other repositories or branches', () => {
    const multiScope = buildValidation(8);
    multiScope.settings.scope.push({ repositoryId: REPO_ID, refName: 'refs/heads/dev', matchKind: 'Exact' });
    const allRepos = buildValidation(9, { repositoryId: null });
    const found = findOverlappingBuildValidationPolicies([projectWide, otherRepo, otherBranch, prefix, exact, multiScope, allRepos], { repositoryId: REPO_ID, refName: 'refs/heads/main', buildDefinitionId: 8 });
    assert.deepEqual(found.map((c) => c.id), [4, 8, 9]);
  });
});

describe('summaries', () => {
  it('summarises a pull request with short branch names and a web URL', () => {
    const pr = {
      pullRequestId: 15,
      title: 'Inventory',
      status: 'completed',
      mergeStatus: 'succeeded',
      sourceRefName: 'refs/heads/feat/x',
      targetRefName: 'refs/heads/main',
      lastMergeSourceCommit: { commitId: 'abc' },
      repository: { name: 'Repo', project: { id: 'pid', name: 'Proj' } },
    };
    const summary = summarisePullRequest('org', pr);
    assert.equal(summary.source, 'feat/x');
    assert.equal(summary.target, 'main');
    assert.equal(summary.lastMergeSourceCommit, 'abc');
    assert.equal(summary.url, 'https://dev.azure.com/org/Proj/_git/Repo/pullrequest/15');
  });

  it('lists only blocking, enabled evaluations that are not approved', () => {
    const evaluation = (status, isBlocking = true, isEnabled = true) => ({ status, configuration: { isBlocking, isEnabled, type: { displayName: status } } });
    const blocking = blockingEvaluations([
      evaluation('approved'), evaluation('notApplicable'), evaluation('rejected'), evaluation('running'),
      evaluation('queued', false), evaluation('rejected', true, false),
    ]);
    assert.deepEqual(blocking.map((e) => e.status), ['rejected', 'running']);
  });

  it('summarises builds and policies', () => {
    const [build] = summariseBuilds([{ id: 1, buildNumber: '20261205.1', result: 'succeeded', status: 'completed', sourceBranch: 'refs/heads/main', _links: { web: { href: 'https://x' } } }]);
    assert.deepEqual(build, { id: 1, buildNumber: '20261205.1', result: 'succeeded', state: 'completed', sourceBranch: 'main', url: 'https://x' });
    const [policy] = summarisePolicies([buildValidation(5)]);
    assert.equal(policy.buildDefinitionId, 8);
    assert.deepEqual(policy.filenamePatterns, ['/*']);
  });
});

describe('httpErrorMessage', () => {
  it('returns the Azure DevOps message from a JSON error body', () => {
    assert.equal(httpErrorMessage(404, '{"message":"TF401019: not found","typeKey":"X"}'), 'TF401019: not found');
  });

  it('explains a sign-in page answer without echoing the HTML', () => {
    assert.match(httpErrorMessage(203, '<html>sign in</html>'), /az login/);
  });

  it('truncates long messages', () => {
    assert.equal(httpErrorMessage(500, JSON.stringify({ message: 'x'.repeat(5000) })).length, 1003);
  });
});

describe('pipeline parameters', () => {
  it('normalises the YAML path to start at the repository root', () => {
    assert.equal(parseYamlPath('azure-pipelines-nightly.yml'), '/azure-pipelines-nightly.yml');
    assert.equal(parseYamlPath('/build\\nightly.yaml'), '/build/nightly.yaml');
  });

  it('refuses a path that is not a YAML file or climbs out of the repository', () => {
    for (const path of ['azure-pipelines.json', '../x.yml', 'a/./b.yml', 'a/../../b.yml', 'a//b.yml', '', '/']) {
      assert.throws(() => parseYamlPath(path), UsageError, path);
    }
  });

  it('refuses a pipeline name with characters Azure DevOps does not allow', () => {
    assert.equal(parsePipelineName(' Nightly '), 'Nightly');
    assert.throws(() => parsePipelineName('a/b'), UsageError);
  });
});
