import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';
import { spawnSync } from 'node:child_process';

const depot = 'tests/fixtures/existing-app';
test('Depot starts without Netjes or a frontend', () => {
  for (const path of readdirSync(depot, { recursive: true, withFileTypes: true })) {
    assert.doesNotMatch(path.name, /^(app|package.json|vite\.config\..*)$/);
    if (path.isFile()) assert.doesNotMatch(readFileSync(path.parentPath + '/' + path.name, 'utf8'), /netjes/i);
  }
});
// Windows can't start a shell script, and CI runs this check on Linux.
test('unknown stages are usage errors', { skip: process.platform === 'win32' }, () => {
  assert.equal(spawnSync('scripts/check-existing-app.sh', ['--until', 'missing']).status, 2);
});

test('all eight steps are accounted for and the pipeline keeps every original line', async () => {
  const { steps, insert } = await import('../existing-app/follow-guide.mjs');
  const guide = readFileSync('docs/getting-started.md', 'utf8');
  const files = steps(guide);
  assert.equal(files.length, 13);
  assert.throws(() => steps(guide.replace('## Next', '9. More\n## Next')));
  assert.throws(() => steps(guide.replace('## Next', '   ```ts\n   extra\n   ```\n## Next')));
  const original = readFileSync(depot + '/Program.cs', 'utf8');
  const lines = insert(original, 'add').split('\n');
  for (const line of original.split('\n')) {
    const index = lines.indexOf(line);
    assert.ok(index >= 0, line);
    lines.splice(0, index + 1);
  }
  assert.match(insert(original, 'add'), /app\.UseNetjes\(\);/);
});

test('the guide runner accepts only version and feed overrides', async () => {
  const { overrides } = await import('../existing-app/follow-guide.mjs');
  assert.deepEqual(overrides(['--feed', '/feed', '--version', '0.0.6']), { version: '0.0.6', feed: '/feed' });
  assert.throws(() => overrides(['--version', '0.0.6', '--skip', '7']));
  assert.throws(() => overrides(['--version', 'invalid']));
});
