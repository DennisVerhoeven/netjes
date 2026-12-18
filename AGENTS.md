# Working on Netjes

Netjes renders React pages from an ASP.NET Core app. C# owns routing, loaders, server actions, authorization and caching. A supervised Node sidecar renders React. The browser hydrates and navigates.

Read [docs/architecture.md](docs/architecture.md) before any structural change. [docs/decisions/](docs/decisions/README.md) explains why it is built this way. These instructions apply to everyone who changes Netjes itself, people and coding agents.

## Where things are

| Path | What |
|---|---|
| `src/Netjes/` | The ASP.NET Core library: routing (`Routing/`), rendering and the payload (`Rendering/`), the sidecar pool (`Sidecar/`), typegen (`TypeGen/`), images, export, server actions |
| `src/Netjes.Images.SkiaSharp/` | The optional SkiaSharp image processor |
| `packages/netjes/` | The npm package: the Vite plugin (`vite/`), the client router and components (`src/`, compiled into `dist/`, which the package exports), the sidecar (`sidecar/server.mjs`), the CLI (`cli/`), the app template (`template/`), the skill for agents building apps (`skills/netjes/`) |
| `tests/fixtures/existing-app/` | Depot, a parcel tracker tested before and after adding Netjes |
| `tests/Netjes.Tests/` | xUnit tests for the library: endpoints, rendering, typegen golden files, sidecar lifecycle, and `Packaging/` (build targets, the template's project file, the Docker images of the template and the examples, the template's Compose files) |
| `tests/TaskBoard.Tests/`, `tests/Blog.Tests/` | The examples' server tests. TaskBoard's run against Postgres in Testcontainers. Both include the mounted help center's tests |
| `examples/Blog/`, `examples/TaskBoard/` | Example apps with Vitest and Playwright suites. TaskBoard has Docker Compose for development and production |
| `examples/HelpCenter/` | A page package that both examples mount. The npm half is `@netjes-examples/help-center` (a workspace), the NuGet half is `HelpCenter.csproj`. The Blog writes its `generated/netjes.ts`. It carries the repository's version, which the release checks |
| `docs/` | The tutorial, guides and reference pages ([docs/README.md](docs/README.md) lists them), architecture, decisions (ADRs), roadmap, benchmarks |
| `bench/netjes/` | The benchmark, run on demand with `run.sh`: a load generator with no dependencies and a small app ([docs/benchmarks.md](docs/benchmarks.md)) |
| `assets/` | The Netjes mark, wordmark and lockups (for light and dark grounds) as SVG. `render.mjs` renders the committed PNGs (the NuGet packages' icon, the repository's social preview, the Blog's `app/apple-icon.png`), so packing needs no browser. It also copies the mark to the template's `app/icon.svg` |
| `.github/`, `scripts/` | CI (`workflows/ci.yml`), the release workflow and its checks (`workflows/release.yml`, `scripts/release.mjs`, [RELEASING.md](RELEASING.md)), Dependabot, the package check (`scripts/check-packages.sh`) |

## Build and test

After cloning, and after every change to `packages/netjes`, run `npm ci && npm run build`. The examples and their tests import the build in `packages/netjes/dist/`, so an edit to `packages/netjes/src/` reaches them only after a rebuild.

`npm run build --workspace=packages/netjes -- --watch` rebuilds on every change. The examples' development containers (`docker compose up`) run it.

Requirements:

- .NET SDK 10.0.405 or newer (`global.json`). An app needs only a 10.x SDK.
- Node.js `^22.22.2 || ^24.15.0 || >=26.0.0`, the `engines` of the package and the template.
- Docker, for the Postgres-backed tests, the production-image tests (template and examples) and the template's Compose-file tests.

`dotnet test Netjes.slnx -c Release --filter-not-trait Category=Docker` leaves out the Docker tests, which carry `[Trait("Category", "Docker")]`.

```bash
dotnet test Netjes.slnx -c Release             # every .NET test project; also compiles the examples and the benchmark app
npm test                                       # Vitest in the package and both examples, then the script tests
npm run typecheck                              # strict TypeScript in every workspace, and in scripts/ from its JSDoc types
cd examples/Blog && npm run test:e2e           # Playwright, dev and production servers
cd examples/TaskBoard && npm run test:e2e      # Playwright, with a throwaway Postgres; its guard spec in Firefox and WebKit too
scripts/check-packages.sh                      # pack, scaffold, publish and serve an npm app with a mounted page package, run its tests, type check and Playwright suite, then check a pnpm workspace
scripts/check-existing-app.sh                  # install in Depot, upgrade and return (Linux)
npm run docs:check                             # llms.txt and llms-full.txt match the docs, and every link resolves
cd bench/netjes && npm test                    # the benchmark harness (not a workspace, so not in the root npm test)
cd bench/netjes && npm run typecheck           # the harness's JavaScript, strict, from its JSDoc types
node --test scripts/test/*.test.mjs            # the scripts' tests: release checks, llms.txt, links, docs checks, LF line endings, the package check's browser install
```

CI (`.github/workflows/ci.yml`) runs all of these on every pull request and push to `main`, on Linux with Node.js 22.22.2, the oldest supported version. On macOS and Windows it runs the build, the type checks, `npm test`, `netjes generate --check`, the docs check and the .NET tests without the Docker ones. Only Linux runs the end-to-end suites, the package check and the benchmark harness.

The package check needs pnpm too: `npm install -g pnpm@10.28.2`, the version CI uses. After you build the npm package, `scripts/check-packages-pnpm.sh` runs the pnpm part alone. It packs a pnpm workspace with linked source packages and checks the isolated and the shamefully hoisted install, and the generated workspace image when Docker is installed.

A test that fails only under load is a bug: find the race, never retry it.

### Ports

Every port the Playwright configs and the package checks use can be moved, so several runs can share a machine. Give each run its own checkout: a run builds into `dist/`, `obj/` and the Vite caches under `node_modules/`, and `scripts/check-packages.sh` empties and rebuilds `packages/netjes/dist/`, which every suite imports. Outside CI, a server that is already listening is reused. `CI=1` always starts fresh servers.

```text
                          default                   variable
Blog
  dev server              5090                      E2E_DEV_PORT
  prod server             5091                      E2E_PROD_PORT
  Vite                    5190                      E2E_VITE_PORT
  base-path server        5092                      E2E_BASE_PORT
  base-path Vite          5192                      E2E_BASE_VITE_PORT
  client-render fallback  5093 (E2E_BASE_PORT + 1)  E2E_FALLBACK_PORT
  export                  any free port             E2E_EXPORT_PORT
TaskBoard
  dev server              8090                      E2E_DEV_PORT
  prod server             8091                      E2E_PROD_PORT
  Vite                    8190                      E2E_VITE_PORT
  Postgres                8432                      E2E_DB_PORT
scripts/check-existing-app.sh
  published app           5390                      CHECK_EXISTING_APP_PORT
  development             5391                      CHECK_EXISTING_APP_DEV_PORT
  Vite                    5392                      CHECK_EXISTING_APP_VITE_PORT
  open tab                5393                      CHECK_EXISTING_APP_TAB_PORT
scripts/check-packages.sh
  published app           5399                      CHECK_PACKAGES_PORT
  new app's dev server    5396                      CHECK_PACKAGES_E2E_DEV_PORT
  new app's prod server   5397                      CHECK_PACKAGES_E2E_PROD_PORT
  new app's Vite          5398                      CHECK_PACKAGES_E2E_VITE_PORT
scripts/check-packages-pnpm.sh (0 picks a free port)
  Vite                    5394                      CHECK_PACKAGES_PNPM_VITE_PORT
  published app           5395                      CHECK_PACKAGES_PNPM_PORT
TaskBoard.Tests
  SidecarCrashTests       any free port             TASKBOARD_TEST_PORT
```

The throwaway Postgres is the container `taskboard-e2e-db`, or `taskboard-e2e-db-<port>` off the default port, so runs never share a database.

The pnpm check's development app and image always get free host ports.

`SidecarCrashTests` runs the built app, so run `npm run build` first. It finds the sidecar with `pgrep`, so it runs on Linux and macOS and is skipped elsewhere.

### Generated files

`generated/netjes.ts` in each example comes from the C# types. Never edit it by hand: run `npx netjes generate` in the example, or start the app in Development. `npx netjes generate --check` fails when the file is stale.

`UPDATE_GOLDEN=1 dotnet test --project tests/Netjes.Tests` rewrites these golden files. Review the diff.

- `packages/netjes/test/fixtures/typegen/`: the typegen output.
- `packages/netjes/template/generated/netjes.ts`: the generated file that `netjes new` ships.
- `packages/netjes/test/fixtures/client-render/shell.html`: the client-render shell, which the .NET and Vitest suites both check.
- `tests/Netjes.Tests/PublicApi/*.txt`: the public API of the Netjes and Netjes.Images.SkiaSharp assemblies. A new public type or member shows up here, so an API change is a decision in the diff.

`packages/netjes/test/fixtures/segments/cases.json` is edited by hand. It states the route and segments the server sends for page and boundary files. `SegmentFixtureTests` checks it against the server and `render-document.test.tsx` against `renderDocument`'s copy of the rules. A new kind of segment file needs a case there.

### `llms.txt` and docs checks

`scripts/llms.mjs` generates `llms.txt` and `llms-full.txt` from the docs, in the reading order of the list at its top. After you change a document, run `npm run docs:llms`. Never edit the two files by hand.

The script reads only the docs git tracks, so `git add` a new document first. A document under `docs/`, or a Markdown file the docs index links, that the list does not name goes under More. Decision records stay out.

`npm run docs:check` also runs `scripts/check-links.mjs`. It fails on a relative link, an anchor or a GitHub link to this repository that points at nothing in the tracked files. It fails on a relative or `blob/main` link to a folder that holds a `README.md`.

Link the README instead: `examples/Blog/README.md`, not `examples/Blog`. A site or tool built from the Markdown maps files to pages, not folders, and `llms-full.txt` turns a folder link into a link to GitHub's folder page. A folder without a README passes, and so does a `tree/main` link, which asks for that page on purpose.

`scripts/test/docs.test.mjs`, which `npm test` runs, fails when:

- a decision index (`docs/decisions/README.md` or `docs/README.md`) lacks a record or lists the records out of order by their own titles;
- the getting-started guide's TypeScript configs differ from the template's;
- a guide is in no `###` group under `## Guides` in `docs/README.md`, or in two;
- a line in a tracked Markdown file outside test fixtures, `CHANGELOG.md` and the decision records included, links four or more guides in another order than the index;
- the Guides entries of `SECTIONS` in `scripts/llms.mjs` list the guides in another order than the index;
- a Mermaid sequence diagram has a `;` or a lone `#`. Either ends the message there. Write `#59;` for a `;` and `#35;` for a `#`, or reword.

## How changes are made

- Test first. Write one failing test for the behaviour, watch it fail for the right reason, then make it pass. A bug fix starts with the test that reproduces it.
- One branch per change, off `main`, with small conventional commits (`feat:`, `fix:`, `docs:`, `test:`, `refactor:`, `chore:`). Structural and behavioural changes go in separate commits.
- Change the docs in the same branch as the behaviour: the guides (`docs/guides/`), the reference pages (`docs/reference/`), `docs/architecture.md` and the package READMEs. For what apps build on, also the app skill (`packages/netjes/skills/netjes/`) and the template's `_AGENTS.md`.
- A decision a newcomer would not guess gets an ADR in `docs/decisions/`. Supersede an accepted ADR with a new one. Never edit it.
- Call out behaviour a running app can notice (a new default, a limit, a header, a removed API) in the docs and the merge. Add it to `CHANGELOG.md` under `## [Unreleased]`, with what an app has to do about it.
- Review every change. Before it merges, the full suites pass, both end-to-end suites included.

## Conventions

- C#: minimal APIs, nullable reference types and warnings as errors, records for DTOs, `ILogger` message templates, async throughout. Keep the public API small: anything apps do not need is `internal`.
- TypeScript: `strict`, no `any`, zod at every boundary (payloads, form input, URL params). Server state goes through TanStack Query.
- Portable code: CI runs on Linux, macOS and Windows.
  - Files are LF in every checkout (`.gitattributes`). Code writes LF too, for a file or a comparison: `\n`, not `Environment.NewLine`, `os.EOL` or the default of indented JSON.
  - Build paths with `Path.Combine` and `path.join`. Route files, manifest keys and paths compared as text use `/`.
  - Import a file by its URL (`pathToFileURL`). Run npm and npx through a shell: on Windows they are `.cmd` files.
- Match the surrounding code's naming, comment density and idioms.
- Security-relevant code needs tests for the bypasses as well as the happy path: other encodings, casing, alternative code paths, both the C# and the JS side. This covers server actions and antiforgery, output-cache keys, the image endpoint, the sidecar token, redirects and export, CSP and security headers.
- A new dependency needs a reason that a few lines of our own code cannot meet. A runtime dependency of a package needs an ADR.

The skills in `.claude/skills/` hold the longer procedures: `netjes-contributing` (making a change from branch to merge) and `netjes-verification` (proving a change works).
