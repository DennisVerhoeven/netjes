---
name: netjes-verification
description: Use whenever a Netjes change has to be proven to work, before calling a branch done, before a merge, or after merging several branches together. Lists the suites, the end-to-end rules, the image and package checks, and how to treat a flaky test.
---

# Proving a Netjes change works

A branch is done when these pass on its final commit and you have the output to show it.

## The gate

Run what the change touches. Before a merge to `main`, run all of it.

| Check | Command | What it covers |
|---|---|---|
| Install and build | `npm ci && npm run build` | The package's `dist/`, which the examples and their tests import, then the examples' production builds. Run it before the other suites after any change in `packages/netjes`. |
| .NET | `dotnet test Netjes.slnx -c Release` | Netjes.Tests, Blog.Tests and TaskBoard.Tests. It also compiles the examples and the benchmark app. Report the total, failed and skipped counts. |
| JS | `npm test` | The package and both examples. |
| Types | `npm run typecheck` | Strict TypeScript in every workspace, and in `scripts/` from its JSDoc types. |
| Generated types | `npx netjes generate --check` in each example | Fails when `generated/netjes.ts` is stale. |
| Docs | `npm run docs:check` | Fails when `llms.txt` or `llms-full.txt` no longer match the docs. Fails when a link in a tracked Markdown file points at a file, folder or heading that is not there, or at a folder that holds a `README.md` instead of at that file. |
| Blog end to end | `cd examples/Blog && CI=1 npm run test:e2e` | Development, production and base-path servers, a production server with no sidecar ready (the client-render fallback), and a `netjes export` of the production build served from its files. |
| TaskBoard end to end | `cd examples/TaskBoard && CI=1 npm run test:e2e` | Starts and removes a throwaway Postgres (8432, or `E2E_DB_PORT`). Runs every spec in Chromium. Runs the guard spec (`e2e/guard.spec.ts`: holding links, Back and Forward) in Firefox against the production server, and in WebKit against the development server. WebKit keeps no `Secure` cookie over plain http. |
| Benchmark harness | `cd bench/netjes && npm test && npm run typecheck` | The load generator's tests and its JSDoc type check. `bench/netjes` is not a workspace, so the root commands leave it out. `BENCH_TEST_PORT_BASE` puts its test servers on fixed ports. |
| Packages | `scripts/check-packages.sh` | Packs the packages, scaffolds an app and checks it, then checks a pnpm workspace. See "The package check". |
| Existing app | `scripts/check-existing-app.sh` | Install from the guide, upgrade and return with a tab open. |
| Script tests | `node --test scripts/test/*.test.mjs` | See "The script tests". `npm test` runs them too. |

The golden files fail their tests when stale, and `UPDATE_GOLDEN=1` rewrites them. [AGENTS.md](../../../AGENTS.md#generated-files) lists them.

CI (`.github/workflows/ci.yml`) runs the whole gate on every pull request and push to `main`, in parallel jobs:

- On Linux: `build-and-test`, `e2e (Blog)`, `e2e (TaskBoard)` and `packages`.
- On macOS and Windows: `build-and-test (macos-latest)` and `build-and-test (windows-latest)`. They run the build, the type checks, `npm test`, the generated-types and docs checks and the .NET tests without the Docker ones.

A failed end-to-end job uploads its Playwright report and traces as an artifact. Run what the change touches locally first. CI is the record that the whole gate passed.

### The .NET tests

- TaskBoard needs Docker (Testcontainers). So do the tests in Netjes.Tests of the template's and the examples' production images and of the template's Compose files.
- Those tests carry `[Trait("Category", "Docker")]`. `dotnet test Netjes.slnx -c Release --filter-not-trait Category=Docker` leaves them out, as CI does on macOS and Windows.
- TaskBoard's `SidecarCrashTests` needs the production build (`npm run build`) and `pgrep`. It runs on Linux and macOS and is skipped elsewhere. It listens on a free port, or on `TASKBOARD_TEST_PORT`.

### The package check

`scripts/check-packages.sh` packs the NuGet and npm packages. Then it:

- scaffolds an npm app in a temporary folder, outside the repository's `global.json`;
- runs the app's Vitest and C# tests;
- checks that the typecheck covers every TypeScript file, and checks create-vite's React-TS flags and `noPropertyAccessFromIndexSignature`;
- mounts the example page package from its packed halves;
- publishes and serves the app, and runs its Playwright suite.

It installs Chromium with `PLAYWRIGHT_SKIP_BROWSER_GC=1` to preserve the cache's other browsers. On Linux outside CI, run `npx playwright install-deps chromium` once first.

The script then checks a pnpm workspace from the same feed. That check requires pnpm: `npm install -g pnpm@10.28.2`, the version CI uses. It:

- checks both install layouts;
- generates types and builds;
- serves the published app, and the linked page module in development;
- runs one Vitest file;
- builds and serves the generated workspace image when Docker is installed.

After you build the npm package, run `scripts/check-packages-pnpm.sh` on its own to pack and exercise just that workspace. The scripts stop the apps they start by PID.

### The script tests

`node --test scripts/test/*.test.mjs` runs:

- the checks the release workflow runs before it publishes, and the `links` command that moves the package READMEs' links to the tag (`scripts/release.mjs`);
- the tests of the `llms.txt` generator and the link checker;
- the docs checks that [AGENTS.md](../../../AGENTS.md#llmstxt-and-docs-checks) lists: the decision indexes, the getting-started guide's TypeScript configs, the guide groups and their order, and Mermaid sequence diagrams;
- the check that every text file has LF line endings;
- the check that the package check's browser install removes no other browser.

## End-to-end rules

- Outside CI the configs reuse any server that is already listening, so two runs on the same ports would test each other's code. `CI=1` always starts fresh servers.
- To run several suites at once, give each run its own checkout and its own ports. A run builds into `dist/`, `obj/` and the Vite caches under `node_modules/`, and `scripts/check-packages.sh` empties and rebuilds `packages/netjes/dist/`, which every suite imports. [AGENTS.md](../../../AGENTS.md#ports) lists every port, its default and the variable that moves it.
- The throwaway Postgres is the container `taskboard-e2e-db-<E2E_DB_PORT>`, or `taskboard-e2e-db` on the default 8432. The run removes it when it ends.
- Before a run, check that its ports are free. For the defaults:

  ```bash
  ss -ltn | grep -E ':(5090|5091|5092|5093|5190|5192|5394|5395|5396|5397|5398|5399|8090|8091|8190|8432)\b'
  ```

- Install Chromium once, in the checkout. TaskBoard also needs Firefox and WebKit. On Linux outside CI, run `npx playwright install-deps firefox webkit` once first.

  ```bash
  npx playwright install chromium                  # every suite
  npx playwright install chromium firefox webkit   # TaskBoard
  ```

- An install by another Playwright version removes every browser in the shared cache that no Playwright it knows of still uses. That includes an `npx playwright` outside any checkout, and another project's. It knows only the folders that ran an install and still exist. A Chromium installed from a worktree can go once that worktree is removed.
- When a suite starts with `browserType.launch: Executable doesn't exist`, the Chromium of the lockfile's Playwright is missing. Install it again. This is not a failure of the change.

## Infrastructure changes

A change to a `Dockerfile`, a compose file or `.dockerignore` needs a real image build. Build with a throwaway tag, run it on a free port, request a page, and remove the image afterwards:

```bash
docker build -f examples/Blog/Dockerfile -t netjes-check-blog .
docker run -d --rm -p 127.0.0.1:20581:8080 netjes-check-blog
curl -sI http://127.0.0.1:20581/
docker rmi -f netjes-check-blog
```

Validate a compose file with `docker compose -f <file> config`. A running container is not proof of health: request `/healthz`.

## Proving a fix, not just a pass

- Revert the fix, keep the test, and watch the test fail. Restore the fix and watch it pass. A test that passes either way proves nothing.
- For a security fix, also try the original attack and its variants against the fixed code.

## A test that fails sometimes

Do not rerun it until it passes. Run it alone, then under load (the full suite, or several runs in parallel), and find the race. The usual causes are a shared static cache, a process still exiting, a port or file left behind, and a time budget in a test. Fix the cause and make the test deterministic: count work instead of measuring time, and wait on a signal instead of sleeping.

Rule out the host first. A Playwright trace in which Chromium aborts requests with `net::ERR_NETWORK_CHANGED` means the host's network changed during the run. A container starting or stopping, or a VPN or Wi-Fi change, does that. It is not a race in Netjes. In development the aborted requests are often the page's Vite modules: the page never hydrates and the test times out waiting for the client.
