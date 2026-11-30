// @ts-check
// The package check's browser install: node --test scripts/test/check-packages.test.mjs
// scripts/check-packages.sh installs Chromium for the Playwright suite of the app it scaffolds, whose @playwright/test is
// the newest release in the template's range rather than the version this repository's lockfile pins, so it can need
// another Chromium. Each `playwright install` removes every browser in the shared cache that no Playwright it knows of
// still uses, and it knows only the folders that ran an install themselves and are still there: the scaffold is a
// temporary folder, and a worktree is removed once its branch merges. Unless the install skips that clean-up, a package
// check can remove the Chromium that the examples' end-to-end suites launch.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

const SCRIPT = fileURLToPath(new URL('../check-packages.sh', import.meta.url));
const PNPM_SCRIPT = fileURLToPath(new URL('../check-packages-pnpm.sh', import.meta.url));

describe('the package check', () => {
  it("installs the scaffolded app's Chromium without removing the browsers that other checkouts use", async () => {
    const installs = (await readFile(SCRIPT, 'utf8'))
      .split('\n')
      .filter((line) => /\bplaywright install\b/.test(line) && !/^\s*#/.test(line));

    assert.notDeepEqual(installs, [], 'check-packages.sh installs no browser any more: remove this test');
    assert.deepEqual(
      installs.filter((line) => !/(^|\s)PLAYWRIGHT_SKIP_BROWSER_GC=1\s/.test(line)),
      [],
      'Run these with PLAYWRIGHT_SKIP_BROWSER_GC=1',
    );
  });
});

describe('the pnpm package check', () => {
  it('requires the feed and version together before starting the check', { skip: process.platform === 'win32' }, () => {
    for (const args of [['--feed', '.'], ['--version', '0.0.5']]) {
      const result = spawnSync('bash', [PNPM_SCRIPT, ...args], { encoding: 'utf8' });

      assert.match(result.stderr, /--feed and --version must be given together/);
      assert.equal(result.status, 2);
    }
  });
});
