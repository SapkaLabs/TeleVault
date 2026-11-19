const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { test } = require('node:test');

const workflow = readFileSync(join(__dirname, '../workflows/close-mvp-pr.yml'), 'utf8');
const scriptBlock = workflow.split(/\r?\n/);
const scriptStart = scriptBlock.indexOf('          script: |');
assert.notEqual(scriptStart, -1);
const inlineScript = scriptBlock.slice(scriptStart + 1).map(line => {
  assert.match(line, /^(?: {12}|$)/);
  return line.slice(12);
}).join('\n');
const AsyncFunction = (async () => {}).constructor;
const runWorkflow = new AsyncFunction('github', 'context', 'core', inlineScript);

const repo = { owner: 'Example', repo: 'Archive' };
const repositoryName = 'Example/Archive';
const repoId = 100;
const issueNumber = 11;
const pullNumber = 22;
const head = 'mvp/issue-11';
const context = { repo, payload: { repository: { id: repoId }, issue: { number: issueNumber } } };

function linkedIssues(...numbers) {
  return {
    totalCount: numbers.length,
    nodes: numbers.map(number => ({ number, repository: { nameWithOwner: repositoryName } })),
  };
}

function fixture() {
  const listed = {
    number: pullNumber,
    state: 'open',
    head: { ref: head, repo: { id: repoId } },
    base: { ref: 'main', repo: { id: repoId } },
  };
  const initial = {
    candidates: [listed],
    issue: { state: 'CLOSED', milestone: { title: 'Windows MVP' } },
    pull: {
      state: 'OPEN',
      body: 'Summary\r\n\r\nCloses #11\r\n',
      baseRefName: 'main',
      headRefName: head,
      baseRepository: { nameWithOwner: repositoryName },
      headRepository: { nameWithOwner: repositoryName },
      allLinks: linkedIssues(issueNumber),
      bodyLinks: linkedIssues(issueNumber),
    },
  };
  const calls = [];
  const client = {
    rest: {
      pulls: {
        list() {},
        update(input) {
          calls.push('close');
          assert.deepEqual(input, { ...repo, pull_number: pullNumber, state: 'closed' });
        },
      },
    },
    paginate(method, input) {
      calls.push('list');
      assert.equal(method, client.rest.pulls.list);
      assert.deepEqual(input, { ...repo, state: 'open', base: 'main', head: 'Example:mvp/issue-11', per_page: 100 });
      return initial.candidates;
    },
    graphql(query, input) {
      calls.push('read-current');
      assert.match(query, /bodyLinks: closingIssuesReferences\(first: 2, excludeUserLinked: true\)/);
      assert.deepEqual(input, { ...repo, issueNumber, pullNumber });
      return { repository: { issue: initial.issue, pullRequest: initial.pull } };
    },
  };
  return { initial, listed, calls, run: () => runWorkflow(client, context, { info() {} }) };
}

test('closes the exact pair after reading current state, with no merge or branch operation', async () => {
  const { calls, run } = fixture();
  await run();
  assert.deepEqual(calls, ['list', 'read-current', 'close']);
});

const cases = [
  ['no open PR exists', ({ initial }) => { initial.candidates = []; }, false],
  ['a duplicate delivery sees the already closed PR', ({ listed }) => { listed.state = 'closed'; }, false],
  ['a fork has the matching branch', ({ listed }) => { listed.head.repo.id = 200; }, false],
  ['the head repository no longer exists', ({ listed }) => { listed.head.repo = null; }, false],
  ['the PR targets a different base', ({ listed }) => { listed.base.ref = 'release'; }, false],
  ['the PR has a different head branch', ({ listed }) => { listed.head.ref += '0'; }, false],
  ['the branch maps to more than one PR', ({ initial, listed }) => { initial.candidates.push({ ...listed, number: 23 }); }, false],
  ['the issue reopened', ({ initial }) => { initial.issue.state = 'OPEN'; }, true],
  ['the issue was removed from the milestone', ({ initial }) => { initial.issue.milestone = null; }, true],
  ['the PR merged between list and re-read', ({ initial }) => { initial.pull.state = 'MERGED'; }, true],
  ['the PR base changed between list and re-read', ({ initial }) => { initial.pull.baseRefName = 'release'; }, true],
  ['the PR only mentions the issue', ({ initial }) => { initial.pull.body = 'See #11'; }, true],
  ['the closing keyword is an inline reference', ({ initial }) => { initial.pull.body = 'Summary. Closes #11'; }, true],
  ['the exact text appears as inert Markdown with only a manual link', ({ initial }) => {
    initial.pull.body = '\x60\x60\x60\nCloses #11\n\x60\x60\x60';
    initial.pull.bodyLinks = linkedIssues();
  }, true],
  ['the PR also closes another issue', ({ initial }) => { initial.pull.allLinks = linkedIssues(11, 12); }, true],
  ['the same number is in a different repository', ({ initial }) => {
    initial.pull.allLinks.nodes[0].repository.nameWithOwner = 'Example/Other';
  }, true],
];

for (const [reason, setup, expectsReRead] of cases) {
  test(`takes no action when ${reason}`, async () => {
    const instance = fixture();
    setup(instance);
    await instance.run();
    assert.deepEqual(instance.calls, expectsReRead ? ['list', 'read-current'] : ['list']);
  });
}
