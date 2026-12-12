# Vite plugin

`netjes()` from `netjes/vite` is the Vite plugin every Netjes app uses.

```ts
// vite.config.ts
import netjes from 'netjes/vite';
import { defineConfig } from 'vite';

export default defineConfig({
  plugins: [netjes()],
});
```

`netjes()` returns the Netjes plugin, `@vitejs/plugin-react`, `@tailwindcss/vite` (unless `tailwind` is `false`) and a stylesheet hook for listed page packages. Put your own plugins next to it in `plugins`.

## Options

```ts
netjes({
  appDir: 'app',
  basePath: '/docs',
  serviceWorker: 'sw.ts',
  tailwind: true,
  query: { defaultOptions: { queries: { staleTime: 5 * 60_000 } } },
  test: true,
  packages: ['@netjes-examples/help-center'],
});
```

| Option | Type | Default | What it does |
|---|---|---|---|
| `appDir` | `string` | `'app'` | The folder of page files, relative to the Vite root. It must match `Netjes:AppDirectory` in the .NET app. |
| `basePath` | `string` | none | The path the app is mounted under with `app.UsePathBase(...)`, such as `'/docs'`. It must match the base path in `Program.cs`. |
| `serviceWorker` | `string` | none | The entry for the app's [service worker](#service-worker), relative to the Vite root. |
| `tailwind` | `boolean` | `true` | Adds `@tailwindcss/vite`. Import Tailwind with `@import "tailwindcss";` in a stylesheet that a layout imports. With `false`, `tailwindcss` and `@tailwindcss/vite` need not be installed. |
| `query` | `boolean \| { defaultOptions?: DefaultOptions }` | `true` | The built-in TanStack Query client, which loaders seed with `.WithQuery(key, data)`. `false` removes it from the bundle, TanStack Query included. An object sets the client's `defaultOptions`. |
| `test` | `boolean` | `true` | Adds the [Vitest defaults](#vitest-defaults). `false` adds none. |
| `packages` | `readonly string[]` | `[]` | The [page packages](#page-packages) the app mounts, by npm name. Each must be installed, and needs Tailwind on. |
| `react` | `Options` of `@vitejs/plugin-react` | none | Passed to `@vitejs/plugin-react`. |

With `basePath`, built asset URLs get the base path (Vite's `base`), and links, forms, redirects and router calls get it from the server at runtime. The build records it for [`netjes export`](../guides/static-export.md#under-a-base-path), which requests the pages under it.

`query.defaultOptions` merge over the Netjes defaults, which set `staleTime` to one minute so that seeded data is not fetched again at once. Under Vitest, `createTestApp()` starts from the same `defaultOptions`; see [Vitest defaults](#vitest-defaults).

The plugin writes `query` options into the browser bundle as literals, so they take plain values only: numbers (`Infinity` too), strings, booleans, `null`, arrays and plain objects. A function fails when the config loads, naming the option:

```ts
// fails: netjes: query.defaultOptions.queries.retry is a function.
query: { defaultOptions: { queries: { retry: (count) => count < 3 } } }
```

Set functions per query: `useQuery({ retry })`.

With Tailwind on, the plugin resolves `@tailwindcss/vite` from the app's Vite root with Node's ESM import conditions, so versions that export only an `import` entry work. When the app lacks it, the plugin resolves it from `netjes`. If loading fails, run `npm install -D tailwindcss @tailwindcss/vite` or set `tailwind: false`. Page packages need Tailwind, so `packages` with `tailwind: false` fails the config.

## What it adds

### The page module map

The plugin provides `virtual:netjes/pages`, a map of every convention file under `appDir` and of every convention file of the listed [page packages](#page-packages).

The convention files are `page`, `layout`, `template`, `loading`, `error`, `not-found`, `forbidden`, `unauthorized`, `global-error` and `default`, as `.tsx` or `.jsx`. Other files in `appDir` are colocated code, not routes. A route handler stops the build; see [Builds](#builds).

The client and server entries load a page by the file id the server names in each payload. The map key is `/` plus that id:

- `/app/blog/page.tsx`
- `/@netjes-examples/help-center/app/page.tsx`

The module also exports:

- `appDir`, as the plugin has it. `renderDocument` in `netjes/testing` builds a page's route and segments from it; see [the document](../guides/testing.md#the-document).
- `packages`, each listed package's name and folder of pages (`[]` when there are none).

In development the plugin rebuilds the map when Vite's watcher reports a page file added or removed. If the server routes a page file the map lacks, the Node process that renders pages asks the plugin to rebuild the map from disk and renders again. A new page works on its first request.

### Page packages

A page package brings pages, layouts and boundaries that an app mounts at a prefix. It has two halves: an npm package with the page files, and a NuGet package with their C# side, which the .NET app mounts. The npm half's `package.json` has a `netjes` field and lists the Netjes versions it supports in `peerDependencies`:

```json
{
  "name": "@netjes-examples/help-center",
  "version": "0.0.6",
  "peerDependencies": { "netjes": "^0.0.6" },
  "netjes": { "pages": "app", "sources": ["app", "src"], "css": "styles/help-center.css", "nuget": "Netjes.Examples.HelpCenter" }
}
```

| Field | Default | What it is |
|---|---|---|
| `pages` | `'app'` | The folder of its convention files. |
| `sources` | `pages`, and `src` when the package has it | The folders that hold its Tailwind classes. |
| `css` | none | A stylesheet the app's Tailwind build imports, such as the package's `@theme` tokens. |
| `nuget` | none | The NuGet package of its C# half. |

Every path is relative and stays inside the package: no `..` or `.`, no leading `/`, no `\`, no drive letter.

A package ships its pages as TypeScript, which the app's build compiles. The app's `tsc` does not see them, so the package type-checks them itself.

For each package in `packages`, the plugin:

- Finds it in the nearest `node_modules` by its real path, so a package linked by a workspace or `npm link` is read where it lies.
- Checks the `tsconfig.json` of a linked package at build start. It follows each `extends` from the config that declares it, including shared JSON configs exposed through conditional package exports. When a base does not resolve, the error names the package, the config, the reference and the fix.
- Adds its convention files to the page module map. Each file is imported by its real path under its file id: the package's name, its folder of pages and the file's path there, as in `@netjes-examples/help-center/app/(center)/articles/[slug]/page.tsx`. The id is the same wherever the package is installed.
- Adds an `@import` of its `css` and an `@source` for each of its `sources` to the app's stylesheet. They go after the `@import "tailwindcss"`, on the same line. The `@import` is skipped when the stylesheet already imports that file, by `<name>/<css>` or by a relative path.
- Writes it into the client build's record, and stops both builds on a route handler in it, named by its file id. See [Builds](#builds).
- Sets up the dev server for it. See [Resolution and dependencies](#resolution-and-dependencies) and [The dev server](#the-dev-server).

Tailwind's own detection skips `node_modules` and every folder outside the app, so the plugin adds the `@source` lines. Both paths are relative to the stylesheet and use `/`, so the package need not export its CSS. The `@import "tailwindcss"` may have options, as in `@import "tailwindcss" source(none)`.

The config fails with one line that names the package and the fix when:

- the package is not installed (`npm install <name>`);
- its `package.json` has no `netjes` field or no `peerDependencies.netjes`;
- a path in the field leaves the package;
- the package lacks its folder of pages, a `css` file or a `sources` folder (its `files` may leave the pages out of what it publishes);
- a name is listed twice;
- a name equals the app's folder of pages or its first folder (`app`, or `src` for `src/app`): its ids would look like the app's.

The config also fails when a package's `peerDependencies.netjes` does not include the installed `netjes`:

```text
netjes: @netjes-examples/help-center 0.0.5 supports Netjes ^0.0.5; this app runs Netjes 0.0.6
```

The plugin reads the range as npm does:

- `^0.0.5` holds 0.0.5 alone.
- A prerelease such as `0.0.5-rc.1` is in a range only when the range names a prerelease of 0.0.5.
- A value that is not a range, such as `latest`, holds no version.

`vite build` stops on this error. In development the sidecar reports the Vite dev server as failing to start: `NETJES_FAILED {"reason":"vite-failed",...}`. The .NET app checks the same range against the Netjes it runs; see the [C# API](csharp-api.md#mappagepackage).

In development, a page of an installed page package that `packages` leaves out fails to render. The message names the app's Vite config:

```text
netjes: no module for <id> in this build: add '<name>' to netjes({ packages }) in vite.config.ts
```

### The query client

`virtual:netjes/query` holds the TanStack Query shell: a `QueryClient` per render on the server and per page load in the browser, hydrated from each payload's seeded queries. With `query: false` the module exports `QueryShell` as `undefined`, and pages render without it.

### Builds

`vite build` builds the client from the Netjes client entry into `dist/client/`, which it empties first. It writes:

- `dist/client/.vite/manifest.json`. The .NET app learns the routes and the assets of each page in production from it. The app never serves the `.vite/` folder: a request for it answers 404.
- With `packages`, the build record `dist/client/.vite/netjes.json`. Production has no `node_modules` to read the page packages from, so the .NET app finds them here. Without packages there is no record. The record lists each package's name, version, `peerDependencies.netjes`, folder of pages and `nuget` package, if its `netjes` field names one. It maps each convention file's id to the file's key in the manifest.
- The [metadata files](../guides/metadata.md#icons-and-the-manifest) at the root of `appDir` (`favicon.ico`, `icon*`, `apple-icon*`, `manifest.webmanifest` or `manifest.json`), copied into `dist/client/`. `dist/client/.vite/metadata-files.json` lists them, as in `{ "files": ["icon.svg", "manifest.webmanifest"] }`. In production the .NET app links only the listed files, never one that only `public/` put there. A file of the same name in `public/` fails the build, naming both.
- [Social images](../guides/metadata.md#social-image-files) and optional `.alt.txt` files from the app's page folders and their ancestors. They are copied into the client build at their source-relative paths and added to the metadata inventory. The build refuses:
  - an Open Graph image over 8 MiB;
  - a Twitter image over 5 MiB;
  - a file copied from `public/` that conflicts with the source path or the route URL, including files under linked directories.
- With `basePath`, `dist/client/.vite/base-path.json`, as in `{ "basePath": "/docs" }`. [`netjes export`](../guides/static-export.md#under-a-base-path) requests the pages under that path. Without `basePath` there is no file.

Vite does not know the routes that only a mounted page package contributes. For these, the build stages the readable, in-limit candidate images under the private `.vite/social-images/` directory and lists them as `mountedSocialImages`. That directory is not for public files. The inventory records failures separately:

- `unreadableMountedSocialImages`: a candidate link that does not resolve, or a candidate that cannot be read.
- `unreadableMountedSocialFolders`: a candidate folder that cannot be listed.
- `oversizedMountedSocialImages`: a candidate over its size limit.

The production server rejects these failures. It checks for public collisions only in folders that contribute to mounted routes, and serves images at their route URLs, never at their backing paths.

`vite build --ssr` builds the server bundle:

- The input is the Netjes server entry. The output is `dist/server/server-entry.js`, an ES module with every dependency bundled in, so production needs no `node_modules`.
- The script of the Node process that renders pages is copied to `dist/server/netjes-sidecar.mjs`.
- `public/` is not copied.

Both builds stop on a route handler in `appDir` or in a page package's folder of pages. A route handler is a file named `route` plus one extension, such as `route.ts`. `route.test.ts` is not one, nor is a file in a private folder (`_lib/`) or a slot (`@modal/`). The error names the first handler in ordinal order, with the message the app stops with in development:

```text
'app/api/ping/route.ts': route handlers are C# in Netjes. Map a minimal API endpoint instead (app.MapGet, app.MapPost, ...).
```

For an API, see [What is not there](../guides/routing.md#what-is-not-there).

`netjes build` runs both builds after regenerating `generated/netjes.ts`. `dotnet publish` runs `npm run build`, which the template defines as `vite build && vite build --ssr`.

### Service worker

`netjes({ serviceWorker: 'sw.ts' })` compiles the app's worker after the client build. Vite bundles the entry and its imports into one classic script at `dist/client/sw.js`. The filename is fixed, so browsers check the same URL for updates across deploys.

The worker reads `__NETJES_BUILD__`, the first 12 hexadecimal digits of the client manifest's SHA-256 hash. In TypeScript, declare it in the worker source:

```ts
declare const __NETJES_BUILD__: string;
```

Register the worker from browser code with [`registerServiceWorker()`](react-api.md#registerserviceworker). For an app under `/docs`, the script URL is `/docs/sw.js` and its scope is `/docs/`. The dev server skips the worker build.

### Resolution and dependencies

- `react`, `react-dom` and `@tanstack/react-query` (with the query client) are deduplicated. The app and `netjes` share one copy, even when `netjes` is linked from elsewhere with a `file:` dependency or `npm link`. Under Vitest, `@testing-library/react` is too. With page packages, so are `netjes` and `zod` (when the app resolves it), which a linked package would otherwise resolve from its own folder.
- Dependencies are pre-bundled from the page files, since there is no `index.html` to scan: `react`, `react-dom/client`, TanStack Query and, when installed, `web-vitals`.
- `netjes` itself is not pre-bundled. It imports the plugin's virtual modules, the page module map and the query shell, and the app's pages and the plugin's entries must share one copy of each of its modules. For the same reasons Vite processes it for server rendering in development (`ssr.noExternal`).
- Page packages are left out of pre-bundling and processed for server rendering in development, as `netjes` is. A page that imports a package by name and the package's own pages then share one instance of each of its modules. Their convention files are pre-bundling entries, and each of their CommonJS dependencies is pre-bundled through the package (`'<package> > <dependency>'`), as Vite asks for a package it does not pre-bundle.
- `appType` is `'custom'`: the .NET app serves the documents, and Vite serves modules.

### TypeScript setup

`netjes` ships JavaScript with declaration files (`.d.ts`). The app's `tsc` checks the app's code against the declarations, not the sources.

The declarations pass under stricter compiler options such as `exactOptionalPropertyTypes` and `noPropertyAccessFromIndexSignature`, with `skipLibCheck` on or off. They resolve under `moduleResolution` `bundler` (the template's), `node16` and `nodenext`, which read the package's `exports`.

The TypeScript sources ship in the package, and the declaration maps and source maps point at them. Go to definition and stack traces lead there.

An app or a page package can extend `netjes/tsconfig.strict-app.json` for the strict React and TypeScript compiler options, and set its own `include` and `compilerOptions.types`. See [pnpm workspaces](../guides/page-packages.md#pnpm-workspaces) for a page package's config.

A new app has three configs:

- `tsconfig.json` lists no files and points to the other two, as in create-vite's React-TS template.
- `tsconfig.node.json` checks `vite.config.ts`, `playwright.config.ts`, `e2e/` and `scripts/` with Node's types.
- `tsconfig.app.json` checks every other `.ts` and `.tsx` file in the app, the Vitest tests included, without Node's types. A component that reads `process` fails the check.

`npm run typecheck` runs `tsc -p` on the app and node configs, since `tsc -b` would write `.tsbuildinfo` files. `tsc -p tsconfig.json` and a bare `tsc` check nothing and exit 0: that config lists no files. [Add Netjes to an existing app](../getting-started.md#add-netjes-to-an-existing-app) shows all three. See [ADR 0048](../decisions/0048-a-new-app-has-a-csharp-test-project-and-a-playwright-suite.md).

### Vitest defaults

Under Vitest, the plugin sets the defaults below unless `test` is `false`. Each applies only when the app's own `test` config leaves it unset. Two are added to what the app sets instead: Netjes's setup file in `setupFiles`, and `provide['netjes:query']`.

| Setting | Value |
|---|---|
| `environment` | `'jsdom'`, when `jsdom` is installed. |
| `exclude` | The `node_modules`, `dist`, `bin`, `obj`, `e2e` (for Playwright) and `.git` folders. |
| `setupFiles` | Always `netjes/testing/vitest`, which lets Testing Library work with Vitest's fake timers ([Fake timers](../guides/testing.md#fake-timers)) and hands `createTestApp()` the app's query defaults. Vite puts it after the app's own setup files. When `@testing-library/react` is installed and the app sets no `setupFiles`, `netjes/testing/setup` comes before it: Testing Library's `cleanup`, which unmounts what each test rendered. An app that sets `setupFiles` lists `netjes/testing/setup` itself. |
| `provide` | `'netjes:query'`: the `defaultOptions` of the `query` option, `{}` when there are none. Netjes's setup file reads it with `inject()`. `createTestApp()` merges it over the Netjes defaults, then applies its own `retryDelay: 0` and, for queries, `gcTime: Infinity` ([Queries that fail](../guides/testing.md#queries-that-fail)). Not set with `query: false`. The app's own `provide` keys are kept. In Vitest's browser mode the value travels as JSON, so an `Infinity` in it arrives as `null`. |

The plugin sets no `include`, so Vitest's own pattern (`*.test.*` and `*.spec.*` files) applies outside the excluded folders. Tests render with `createTestApp()` from `netjes/testing`; see [Testing](../guides/testing.md).

Under Vitest 5, an inline project in `test.projects` that changes no Vite options shares the Vite server of the config that declares it (`sharedViteServer`, on by default). Vitest builds its `test` options from that config as written, before any plugin adds to them. The project gets none of the plugin's `environment`, `exclude` and setup files, so its tests lack the [fake-timer bridge](../guides/testing.md#fake-timers) and the app's query defaults in `createTestApp()`. Turn sharing off in the root's `test` options, and Vitest resolves the config for each project with the plugin's settings:

```ts
test: { sharedViteServer: false },
```

## The dev server

In development the .NET app starts a Node process that runs the Vite dev server with this config and renders pages through it. The browser loads modules and hot updates from that server, on its own port.

- The process resolves Vite from the app root, so the dev server uses the app's Vite even when `netjes` is linked from elsewhere. Without an app Vite, or with a version outside the `vite` peer range (`>=7`), it uses the Vite resolved from `netjes`. In the second case it logs one warning at startup.
- It listens on port 5173, which `Netjes:ViteDevPort` changes, with `strictPort`. The browser loads modules from that port, so the dev server never moves to another one.
- It waits up to five seconds for the port and says so in the log, since the app that `dotnet watch` restarted may still be letting go of it. When the app begins to stop, its dev server lets go of the port at once, while the app finishes its requests.
- If the port is still taken after the wait, the app logs one line that says so and how to move Vite (`Netjes__ViteDevPort=5174`), and stops with exit code 1. `netjes dev` checks the port before it starts the app.
- Other start failures, such as an error in `vite.config.ts` or an uninstalled package the config imports, stop the app with exit code 1. The app logs one entry with what Vite reported, its code frame included, and what to do (`npm install` for a package it cannot find).
- It binds to `localhost`. `NETJES_VITE_HOST=0.0.0.0` in the environment of `npm run dev` exposes it to the network, as the template's development container does. `NETJES_VITE_ORIGIN` sets the origin the browser uses when it reaches the server by another address.
- It reads files from the workspace root (unless your config sets `server.fs.allow`), from the `netjes` package, and from each page package by its real path.
- It watches the pages and sources of each page package that lies outside `node_modules` (linked by a workspace or `npm link`). A page that comes or goes rebuilds the page module map.

The dev server's root is the app's folder, which also holds the .NET side. On top of Vite's own defaults (`.env`, `.env.*`, `*.crt`, `*.pem` and `.git`), the plugin denies:

- `appsettings*.json`, `launchSettings.json`, `secrets.json`, `nuget.config` and `*.user` files;
- `*.cs`, `*.csproj`, `*.pdb` and `*.dll` files, `Directory.Build.*` and `global.json`;
- dev certificates and keys (`*.pfx`, `*.p12`, `*.key`) and SQLite databases (`*.db`, `*.sqlite`, `*.sqlite3`);
- Compose files (`compose*.yml`, `docker-compose*.yml`, and the `.yaml` spellings);
- the `opengraph-image` and `twitter-image` generators (`.tsx` and `.jsx`);
- the `bin/`, `obj/` and `dist/server/` folders below the workspace root, and below each page package wherever it lies. A package linked from outside the workspace holds its C# half's build output there.

A `server.fs.deny` of your own is added to that list. Everything else under the allowed folders is readable by anyone who can reach the port, so the server binds to localhost. Expose it only on a network you trust.
