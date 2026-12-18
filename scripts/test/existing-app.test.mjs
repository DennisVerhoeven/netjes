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
test('unknown stages are usage errors', () => {
  assert.equal(spawnSync('scripts/check-existing-app.sh', ['--until', 'missing']).status, 2);
});
