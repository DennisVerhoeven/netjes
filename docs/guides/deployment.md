# Deployment

This guide takes a Netjes app to production: publish, server requirements, Docker and Compose, configuration, several instances behind a load balancer, health checks, telemetry, logs, and proxies and base paths. Review the settings in [security](security.md) before you go live.

## Build and publish

`dotnet publish` builds the ASP.NET Core app and its client build:

```bash
dotnet publish -c Release -o bin/publish
```

Publish leaves `bin/`, `obj/` and `publish/` in the project out of the app's content, so `-o publish` works as well as `-o bin/publish`. Any other output folder inside the project is not left out. The Web SDK takes the JSON and config files under the project folder as content and copies them into the next build's output. The template's `.gitignore` and `.dockerignore` list `publish/`.

The Netjes package's `build/Netjes.targets`, which every referencing project imports, runs `npm run build` during publish and ships `dist/` with the app. The template's build is `vite build && vite build --ssr`.

- `dist/client/`: the browser's JavaScript and CSS (content-hashed, under `assets/`), the files from `public/`, and Vite's manifest in `.vite/`. An app that lists [page packages](page-packages.md) also gets `.vite/netjes.json`, which records their names, versions and files. The app routes their pages from it.
- `dist/server/`: the server bundle the Node processes import, with React and every other dependency bundled in, and the sidecar script (`netjes-sidecar.mjs`).

The published folder runs without `node_modules`. Three MSBuild properties change what publish does:

| Property | Default | What it does |
|---|---|---|
| `NetjesSkipClientBuild` | unset | `true` publishes a `dist/` that is already built. Use it in a CI step or Docker stage that builds the client on its own. |
| `NetjesBuildCommand` | `npm run build` | The command that builds the client. |
| `NetjesRoot` | the project's folder | Where `package.json` and `dist/` are. |

For a pnpm app, set the build command when you publish from the host:

```bash
dotnet publish -c Release -o bin/publish -p:NetjesBuildCommand="pnpm run build"
```

`netjes build` builds the client on its own and writes the generated types first. `netjes start` runs the app in Production from the project or from a published `.dll`; run it from the `.dll`'s folder. See the [CLI reference](../reference/cli.md).

## What the server needs

- The ASP.NET Core runtime, 10.0.16 or newer.
- Node.js `^22.22.2 || ^24.15.0 || >=26.0.0`: 22.22.2 or a later 22, 24.15.0 or a later 24, or 26 or newer. It runs as `node` on the path or at `NetjesOptions.NodeExecutable`. Netjes starts the Node processes itself.
- The published folder, with `dist/`. In Production the app reads `dist/client/.vite/manifest.json` at startup and stops when it is missing. An app that mounts a page package also reads `dist/client/.vite/netjes.json`. It stops when the package is not in that file, or when the package's halves or Netjes range do not fit. See [Page packages](page-packages.md#mounting-a-package).

The app runs in Production mode whenever `ASPNETCORE_ENVIRONMENT` is not Development. `Netjes:Mode` sets the mode outright.

When the app finds no build or cannot start Node.js, it logs one critical entry with the fix as its last log line and exits with code 1:

```text
crit: Netjes.Rendering.ViteManifestProvider[0]
      No production build found at '/app/dist/client/.vite/manifest.json'. To develop, run `npm run dev` or `pnpm dev`, or start the app with ASPNETCORE_ENVIRONMENT=Development. To run in production, run your package manager's build command (`npm run build` or `pnpm run build`) in '/app'.
```

When Node.js does not start, the line is `Could not start 'node'. Is Node.js installed and on the PATH? Set Netjes:NodeExecutable to use another executable.` For a build without the sidecar script, the message gives the missing path and the npm and pnpm build commands. A container runtime or process manager sees exit code 1. A test host such as `WebApplicationFactory` fails the start with that message instead; see [testing](testing.md#the-app-over-http).

Exit code 1 is for these failures, and in Development for a Vite dev server that does not start; see [the sidecar pool](rendering-and-streaming.md#the-sidecar-pool). Every other crash ends the app as .NET ends any crashing process. It prints the exception with its stack and aborts with exit code 134 (SIGABRT) on Linux and macOS. That covers:

- an exception that nothing catches, from `Program.cs` or from a thread the app starts;
- `Environment.FailFast`;
- a stack overflow;
- Netjes's other startup checks, such as page files in a `pages/` folder or two pages that match the same URLs. `UseNetjes()` and `MapPages()` throw into `Program.cs`.

A request's exceptions do not end the app. ASP.NET Core catches them, and Netjes renders a page's as its [error page](rendering-and-streaming.md#error-pages). The host catches an exception from a `BackgroundService`, logs it and stops the app with exit code 0. In a container, the abort ends the process only under an init; see [a crash in a container](#a-crash-in-a-container).

## Docker

An app scaffolded from a Netjes checkout references the checkout. Pass `--packages` to `netjes new` so the generated Dockerfile restores the published packages.

### npm and Compose

An npm app made with `netjes new` has a `Dockerfile` and three Compose files.

```bash
docker compose up                                                     # development: dotnet watch + Vite HMR on http://localhost:8080
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d  # the production image, on port 8080
```

Both stacks publish the app on port 8080 of the host, and the app listens on 8080 inside the container either way. Set `APP_PORT`, in the shell or in a `.env` file next to the Compose files, to move the host port of either stack. `VITE_PORT` moves Vite's port in development:

```bash
APP_PORT=8090 docker compose up   # app on http://localhost:8090
VITE_PORT=5190 docker compose up  # modules from http://localhost:5190
```

Development also publishes Vite's port, 5173. Vite listens on `VITE_PORT` inside the container too, because the browser loads the page's modules from it. Compose sets `Netjes__ViteDevPort` to the same number, so set `VITE_PORT` instead of mapping the port by hand. Two apps in development at once need a different `APP_PORT` and `VITE_PORT` each.

The `Dockerfile` has these stages:

| Stage | What it does |
|---|---|
| `deps` | `npm ci`, cached until `package.json` or the lockfile changes. |
| `dev` | The .NET SDK with Node, running `dotnet watch run`; the source is bind-mounted. The app listens on the image's `ASPNETCORE_HTTP_PORTS`, 8080. |
| `client` | `npm run build`: `dist/client` and `dist/server`. |
| `build` | `dotnet publish` with `-p:NetjesSkipClientBuild=true`, taking `dist/` from `client`. |
| `tini` | Ubuntu's `tini` package, installed in the SDK image, for the static binary that `production` copies. |
| `production` | The ASP.NET Core runtime image plus the `node` and `tini` binaries and the published app. tini starts the app as the non-root `app` user (`tini -s -- dotnet MyApp.dll`, see [below](#a-crash-in-a-container)), and a `HEALTHCHECK` checks `/healthz`. |

The Compose files:

- `docker-compose.yml` defines the `app` service from the `production` stage. `pull_policy: build` makes `up -d` always build, so it never reuses a stale or development image.
- `docker-compose.override.yml`, which Compose loads by default, switches to the `dev` stage and bind-mounts the source. It publishes the app's port (8080, or `APP_PORT`) and Vite's (5173, or `VITE_PORT`) on `127.0.0.1` only, because development error pages show stack traces and Vite serves the source. It keeps ASP.NET Core's Data Protection keys for the container's root user on a named volume. Rebuilding the image then does not fail the antiforgery tokens of open pages. `docker compose down -v` removes the volume.
- `docker-compose.prod.yml` publishes the app on port 8080, or `APP_PORT`. It runs the container read-only, with a `tmpfs` at `/tmp`, `no-new-privileges`, every capability dropped, limits of one CPU and 512 MB, and `restart: always`. A named volume holds ASP.NET Core's Data Protection keys, which sign antiforgery tokens and the draft mode cookie, so the keys survive restarts and new images.

ASP.NET Core logs a warning at startup that those keys are not encrypted at rest. To encrypt them, call one of the `ProtectKeysWith...` methods (a certificate, Azure Key Vault).

### pnpm images

Develop on the host with `pnpm dev`. Both pnpm scaffolds include a production Dockerfile. Run `pnpm install` and commit the lockfile before building.

For a standalone app, run `docker build .` from the app folder. The `deps` stage reads `package.json` and `pnpm-lock.yaml` and runs `pnpm install --frozen-lockfile`.

For an app in a workspace, list the app in the `packages` globs of `pnpm-workspace.yaml`. Build from the workspace root and pass the app's own path to `-f`:

```bash
docker build -f apps/my-app/Dockerfile .
```

The frozen install filters by directory, such as `--filter "{./apps/my-app}..."`, to include the app and its transitive workspace dependencies. The generated `Dockerfile.dockerignore` excludes `bin`, `obj` and `dist` in the app folder and leaves sibling packages' inputs available. `netjes new` appends the workspace root's `.dockerignore` rules to that file when it scaffolds. Docker uses the app's `Dockerfile.dockerignore` for the build context, so copy later changes of the root file there by hand.

Both images run the published app as a non-root user under tini and check `/healthz` on port 8080. The client stage runs `pnpm run build`, and the .NET stage publishes with `NetjesSkipClientBuild=true`. To keep Data Protection keys across container replacements, mount storage that the `app` user can write at `/home/app/.aspnet/DataProtection-Keys`.

Pass `--compose` to `netjes new` for a standalone pnpm app to add the three Compose files and a `dev` stage. The Compose commands, `APP_PORT` and `VITE_PORT` work as above. The `dev` stage runs `pnpm dev` with frozen dependencies from the image and the source bind-mounted from the host. The production Compose file uses the `production` stage and mounts the Data Protection volume. In a pnpm workspace, run `pnpm dev` on the host and build the production image from the workspace root.

Why the scaffold follows the package manager, and builds a workspace app's image from the workspace root: [ADR 0078](../decisions/0078-netjes-new-follows-the-package-manager.md).

### A crash in a container

The production image runs the app under tini: `tini -s -- dotnet MyApp.dll`. tini is the container's first process (PID 1), and the app is its child. It passes signals on, so `docker stop` stops the app at once. It also reaps processes left without a parent. It exits with the app's exit code, or 128 plus the number of the signal that ended the app. A crash ends the container with code 134, and `restart: always` starts it again.

Without an init, .NET is the container's PID 1, and the kernel ignores a signal that PID 1 has no handler for. A crash (an uncaught exception, `Environment.FailFast` or a stack overflow) makes .NET abort with SIGABRT, which then does not end the process. On arm64 the thread that crashed spins at 100% of a CPU and the process never exits. The container stays up and no restart policy acts.

- After a crash at startup the container is unhealthy.
- After a later crash, such as on a thread of the app's own, the rest of the app keeps serving and its health check still passes.
- On x86-64 under emulation the process has ended after a few seconds with code 139 instead of 134.

The startup failures that exit with code 1, listed in [What the server needs](#what-the-server-needs), end the process with or without an init. Netjes's other startup checks end it as any crash does, so they need the init too.

Any image that runs a Netjes app needs an init as PID 1. In an image of your own, or one made from an earlier template, copy the `tini` stage, its `COPY` into the production stage and the `ENTRYPOINT` from the template's `Dockerfile`. Or have the host start an init:

- `docker run --init`
- `init: true` on a Compose service
- `initProcessEnabled` in the `linuxParameters` of an Amazon ECS container definition

A host's init covers only containers it starts that way. `docker run` without `--init`, Kubernetes and most other hosts run the image's entry point as PID 1. tini in the image also runs under a host's init: `-s` makes it reap the app's orphaned processes there too, without warning that it is not PID 1.

## Configuration

`NetjesOptions` binds from the `Netjes` configuration section, so any ASP.NET Core configuration source sets it: `appsettings.json`, `appsettings.Production.json`, environment variables, the command line. Environment variables use `__` between levels, as in `Netjes__SidecarProcesses=4` and `Netjes__Images__RemoteHosts__0=images.example.com`. Code in `AddNetjes(options => ...)` runs after the binding and wins.

```json
{
  "AllowedHosts": "shop.example",
  "Netjes": {
    "SidecarProcesses": 4,
    "Images": { "RemoteHosts": ["images.example.com"] },
    "PublicConfig": { "ApiBase": "https://api.shop.example" }
  }
}
```

`Netjes:PublicConfig` is sent to the browser as it is and read with `usePublicConfig()`, so the same build runs in every environment. See [data loading](data-loading.md). Every option and key is in the [options reference](../reference/options.md).

Skip startup work that the CLI's `generate` and `routes` commands do not need, such as migrating a database, with `app.GetNetjesCommand()`:

```csharp
if (app.Environment.IsDevelopment() && app.GetNetjesCommand() is null)
{
    await Database.MigrateAndSeedAsync(app.Services);
}
```

## Sizing

- `SidecarProcesses` (default 1) sets how many Node processes render pages. A process renders one document at a time on one core, so give an app with CPU-heavy pages about one per core. Client navigations do not use them. See [rendering](rendering-and-streaming.md#the-sidecar-pool).
- The image endpoint's memory is about `MaxConcurrency` × (2 × `MaxSourceBytes` + 4 bytes × the processor's `MaxPixels`) + `MaxRemoteFetches` × `MaxSourceBytes`. Lower these settings in small containers. See [images](images.md).
- The output cache's `SizeLimit` (100 MB by default) bounds the memory of the in-memory store.

### Generated social images

An app with [generated social images](metadata.md#generated-social-images) installs `satori` and `@resvg/resvg-wasm` before the server build. Missing peers stop development startup or the SSR build and name the file that needs them. An app with only static social images needs neither peer. The server build puts the generator code, the WebAssembly rasterizer and the default font in `dist/server/`. Publish that whole directory. Production needs no separate npm install, and the client build has none of the image renderer.

Image generation uses CPU and memory in the same Node processes that render pages.

- One process generates one image at a time.
- Eight requests can wait on the render slots. When there is no room, the app answers 503 with `Retry-After: 1`.
- A render that has not finished by `RenderTimeout` makes the sidecar exit, and the supervisor replaces it.
- The client-render fallback uses only image descriptions it already has. A payload missing a description after a failed lookup is not cached.
- Cache public cards in the output cache and reuse the post's cache tag, so an edit invalidates both the page and its image.

Measure page latency and memory under crawler traffic before you raise `SidecarProcesses`.

## Several instances

Behind a load balancer, any instance answers any request, including each client navigation of one visitor. The instances share three things: the Data Protection key ring, the output-cache store and the segment key secret. A rolling deploy also runs two builds side by side.

### The Data Protection key ring

ASP.NET Core Data Protection protects authentication cookies, antiforgery tokens and the draft mode cookie. Give every instance the same application name and a key ring they all read:

```csharp
builder.Services.AddDataProtection()
    .SetApplicationName("MyApp")
    .PersistKeysToFileSystem(new DirectoryInfo("/keys")); // or a database, Redis, Azure Blob Storage
```

### The output-cache store

Cached pages use ASP.NET Core output caching, whose default store is in memory, per instance. Each instance then renders and stores its own copy of a page. `Revalidate`, `RevalidatePath` and `IPageCache` evict only on the instance that ran them. Register a store the instances share, such as Redis (`Microsoft.AspNetCore.OutputCaching.StackExchangeRedis`):

```csharp
builder.Services.AddStackExchangeRedisOutputCache(options => options.Configuration = "redis:6379");
builder.Services.AddOutputCache();
```

An entry stored by one instance is then served by the others on the same build, and revalidating on one evicts for all. Payloads that reuse a layout are shared only between instances with the same secret (see below). Signed-in visitors are never served from the cache or stored in it, either way.

### The segment key secret

On client navigations the router sends the keys of the layouts it holds (`X-Netjes-Segments`). The server skips the layout loaders whose key is unchanged. `NetjesOptions.SegmentKeySecret` signs the keys. It is random per process by default, so a key one instance issued means nothing to another, and that instance loads the layout in full.

The output cache keys a client payload by which layouts the visitor holds a valid key for. A payload that reuses a layout is also keyed by a fingerprint of the secret, never the secret itself. It names the visitor's key, and only instances with the same secret accept it. Documents and full payloads reuse nothing, so every instance on the store shares them, whatever its secret.

With the default secret, a layout is reused only when the instance that signed the visitor's key answers. Each instance stores its own payloads that reuse a layout. To reuse layouts on every instance and share those entries, set the same secret of at least 32 bytes everywhere. Keep it out of source control:

```bash
openssl rand -base64 32                  # once
# Copy the generated value into each instance's environment using your secret manager.
```

Changing the secret makes the keys that clients hold unknown. Their next navigation loads its layouts in full, and the entries stored under the old secret expire.

### Rolling deploys

While a deploy replaces instances one by one, instances on the old and the new build answer side by side and share the store. Every cached page is keyed by the client build, the version of the Vite build the instance serves. Neither build serves the other's entries. A document names its own build's assets, which the other build's instances may lack, and a payload from another build makes the client load the page again. Each build renders and stores its own copies. The new build starts with an empty cache, and the old build's entries expire on their own.

A visitor whose browser runs the old build and whose navigation reaches a new instance gets the new build's payload, so the browser loads that page as a new document. Until the deploy completes, a load balancer can send a visitor's next request to the other build. Each switch loads the page anew. Sticky sessions prevent that.

### Size and hosts

A cached page's entry is keyed on the host, the path and query string as sent, and the client build. The cache's size limit counts bodies, not keys. To keep the store small:

- Pin `AllowedHosts`.
- Name the query keys each cached page reads with `.CacheQueryKeys(...)`, so other query strings add no entries. See [caching](caching.md#query-strings-a-page-does-not-read).
- Bound the store's size: `SizeLimit` for the in-memory store, the server's memory limit for Redis.

For visitors with a tab open during a deploy, see [Upgrading](upgrading.md#visitors-during-a-deploy).

## Health checks

`AddNetjes()` on the health checks builder adds a check of the Node processes:

```csharp
builder.Services.AddHealthChecks().AddNetjes();
// ...
app.MapHealthChecks("/healthz");
```

| Status | When | `/healthz` answers |
|---|---|---|
| Healthy | Every process is ready. | 200 |
| Degraded | Some processes are restarting, after they exited or stopped answering; the others take the renders. | 200 |
| Unhealthy | None is ready: starting, or all restarting. Documents are then [rendered in the browser](rendering-and-streaming.md#when-no-sidecar-is-ready). | 503 |

The status codes are ASP.NET Core's defaults for `MapHealthChecks`. The template's `Dockerfile` and `docker-compose.yml` use `/healthz` for Docker's health check.

The app restarts its own Node processes: one that exits and, in production, one that stops answering without exiting. Netjes pings a process that has answered no render for 5 seconds. It kills and restarts one that gives no answer within `RenderTimeout` (15 seconds by default, never less than 5). The check reports the process as restarting from the moment it is taken out; see [rendering](rendering-and-streaming.md#restarts). The host needs only a restart policy for the app's own process, such as the template's `restart: always`. A probe of `/healthz` tells a load balancer which instances render on the server right now.

## Telemetry

Netjes reports traces and metrics through an `ActivitySource` and a `Meter`, both named `Netjes` (`NetjesTelemetry.Name`). Register them with OpenTelemetry:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource(NetjesTelemetry.Name).AddAspNetCoreInstrumentation())
    .WithMetrics(metrics => metrics.AddMeter(NetjesTelemetry.Name).AddAspNetCoreInstrumentation());
```

| Span | Covers | Tags |
|---|---|---|
| `netjes.loader` | A page loader | `netjes.route`, `http.route`, and `netjes.package` for a page package's page |
| `netjes.action` | A page action | `netjes.route`, `http.route`, and `netjes.package` for a page package's page |
| `netjes.layout_loader` | A layout's loader, once for each render that runs it (not for a client navigation that reuses its props) | `netjes.route` and `http.route` (the layout's URL), `netjes.layout` (the layout file's id), and `netjes.package` for a page package's layout |
| `netjes.server_action` | A server action (`MapAction`), the call's checks included | `netjes.server_action.name`, and `netjes.package` for a page package's action |
| `netjes.render` | Building the payload and, for documents, rendering | `netjes.route`, `http.route`, `netjes.page` (the file's id), `netjes.package` for a page package's file, `netjes.response` (`document` or `data`), `http.response.status_code` |
| `netjes.sidecar.render` | The call to a Node process (a client span) | |

A span that an exception ends has the status `Error` and the exception as an event. A server action has no route of its own. ASP.NET Core's request span for the call names the action's own path, such as `/_netjes/actions/posts.save`, as its `http.route`.

The call to the Node process carries `traceparent`, and the process logs it with render errors, so you can match its logs to the trace.

| Metric | Unit | Tags |
|---|---|---|
| `netjes.render.duration` | s | `netjes.route`, `http.route`, `netjes.response`, `http.response.status_code` |
| `netjes.sidecar.render.duration` | s | |
| `netjes.sidecar.fallbacks` | documents | `netjes.route`, `http.route` |
| `netjes.web_vitals.lcp`, `.inp`, `.fcp`, `.ttfb` | ms | `netjes.route`, `http.route`, `netjes.web_vitals.rating` |
| `netjes.web_vitals.cls` | | `netjes.route`, `http.route`, `netjes.web_vitals.rating` |

### Routes in two notations

Every span and metric that has a route carries it twice, so a render time sits next to the request that waited for it. Find a trace by either tag.

| Tag | What it holds | Examples |
|---|---|---|
| `netjes.route` | The route pattern in page-file syntax. Never a URL. | `/blog/[slug]`, `/docs/[...path]`, `/shop/[[...rest]]` |
| `http.route` | The route template ASP.NET Core reports for its own request span and `http.server.request.duration`, as [OpenTelemetry's semantic conventions](https://opentelemetry.io/docs/specs/semconv/http/http-spans/) name it. | `/blog/{slug}`, `/docs/{**path:minlength(1)}`, `/shop/{**rest}` |

A route group's folder adds nothing to either tag. A page package's page has its mount's URL. A pattern that is not a page of the app has no `http.route`: a web vitals report with a route the app lacks is recorded under `netjes.route` of `unknown`, without one.

### Bucket boundaries

The histograms advise explicit bucket boundaries (`InstrumentAdvice<T>.HistogramBucketBoundaries`). The OpenTelemetry SDK uses them unless the app registers a view. OpenTelemetry's defaults (0, 5, 10, 25 ... 10000) are for milliseconds and put nearly every render, measured in seconds, in the first bucket.

| Histogram | Boundaries |
|---|---|
| `netjes.render.duration`, `netjes.sidecar.render.duration` | 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10 seconds, as ASP.NET Core advises for `http.server.request.duration`. |
| `netjes.web_vitals.lcp`, `.inp`, `.fcp`, `.ttfb` | 50, 100, 200, 300, 500, 800, 1000, 1500, 1800, 2500, 3000, 4000, 6000, 10000 ms, including the vitals' own limits: INP 200 and 500, TTFB 800 and 1800, FCP 1800 and 3000, LCP 2500 and 4000. |
| `netjes.web_vitals.cls` | 0.01, 0.025, 0.05, 0.1, 0.15, 0.25, 0.5, 1, 2.5, including the limits of good and poor, 0.1 and 0.25. |

An app that registers a view for one of these histograms, such as `AddView("netjes.render.duration", new ExplicitBucketHistogramConfiguration { ... })`, keeps its own boundaries. Exporters that ignore advice are unaffected.

Tags carry route patterns and templates, never URLs. Two tags name a page package:

- `netjes.package` is a mounted page package's npm name, on spans only.
- `netjes.page` names a package's file by its id, such as `@acme/help-center/app/contact/page.tsx`.

On `netjes.render`, `netjes.package` names the package whose file renders, so a page the app replaces with `.Override` has none there. The spans of the package's loader and page action, which still serve that page, carry it.

### Web vitals

To collect Core Web Vitals from real visitors, set `CollectWebVitals`, install `web-vitals`, and render `<WebVitals />` from `netjes/vitals` in the root layout. The option:

```csharp
builder.Services.AddNetjes(options => options.CollectWebVitals = true);
```

Each page load posts its vitals to `/_netjes/vitals`, which records them as the `netjes.web_vitals.*` histograms. The endpoint accepts anyone's reports, so it checks each one and tags it only with route patterns the app has (`unknown` otherwise).

`useReportWebVitals(callback)` from the same module passes you the measurements to send elsewhere.

## Logs

Netjes logs through `ILogger`, under these categories:

| Category | What it logs |
|---|---|
| `Netjes.Sidecar.NodeSidecar` | The Node processes: their output (stdout as information, stderr as warnings, colour codes removed), exits with their last lines, restarts, processes taken out and put back, and processes killed because they stopped answering (errors). In production also a warning when an app's own sidecar script (`Netjes:SidecarScript`) exits while a health ping waits for its answer, and an error when watching a process fails, after which it is no longer pinged. |
| `Netjes.Sidecar.NodeSidecarHostedService` | Why the app could not start its Node processes, or in development the Vite dev server. One critical entry, then the app exits with code 1. |
| `Netjes.Rendering.ViteManifestProvider` | That the app started in Production without a build. One critical entry, then the app exits with code 1. |
| `Netjes.Rendering.PageRenderer` | Documents sent for the browser to render, deferred values that could not be delivered, output-cached pages that cannot be stored (a nonce, an endpoint that is not keyed, the middleware order), and Content-Security-Policies that refuse what documents need, once per policy ([security](security.md#what-netjes-checks)). |
| `Netjes.Rendering.PageErrorMiddleware` | Exceptions while serving a page (errors) and bad requests (warnings). |
| `Netjes.Rendering.CachePaths` | Output-cached renders that read a request cookie. |
| `Netjes.Rendering.PageCachePolicy` | In development, once at Information: pages are not output-cached there. |
| `Netjes.Rendering.PageCacheTags`, `Netjes.Rendering.GeneratedSocialImages` | Warnings for skipped render-time cache tags, and for a generated social image that cannot be read or rendered. |
| `Netjes.Deferred` | `Page.Defer` values that failed or could not be serialized. |
| `Netjes.ServerActions` | Server action calls that failed (errors) or were refused (warnings). |
| `Netjes.Sitemap` | At debug level, that `/sitemap.xml` answered 404 because the base path is longer than its URLs may carry ([sitemap and robots](metadata.md#sitemap-and-robots)). |
| `Netjes.Routing.RouteDiagnostics` | [Route warnings](routing.md) at startup. |
| `Netjes.Routing.FileSystemRouteTableProvider` | In development, route table rescans and the conflicts they find. |
| `Netjes.TypeGen.TypeGenHostedService` | Writing `generated/netjes.ts` in development mode, and the `generate` and `routes` commands. |
| `Netjes.Export.StaticExportService` | `netjes export`: what it wrote, why a page or an endpoint marked `.IncludeInExport()` could not be exported, and warnings about a `sitemap.xml` or `robots.txt` written for a loopback site URL ([static export](static-export.md#sitemap-and-robotstxt)). |
| `Netjes.Export.QueryString` | `netjes export`: warnings about page loaders, layout loaders and `.IncludeInExport()` endpoints that read the query string, which the export never sends ([static export](static-export.md#loaders-that-read-the-query-string)). |

Set their levels like any other category:

```json
{
  "Logging": {
    "LogLevel": {
      "Netjes.Routing.RouteDiagnostics": "Error"
    }
  }
}
```

## Proxies and base paths

Behind a reverse proxy or a TLS-terminating load balancer, the app reads what the visitor sent and trusts only the proxy's network. The examples do it like this:

```csharp
if (app.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() is { Length: > 0 } proxyNetworks)
{
    var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    foreach (var network in proxyNetworks)
    {
        forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }

    app.UseForwardedHeaders(forwarded);
}

app.UseNetjes();
```

A proxy passes these headers through unchanged:

| Header | Direction | What it does |
|---|---|---|
| `X-Netjes-Data`, `X-Netjes-Segments` | request | Client navigations ask for the page payload and name the layouts they hold. |
| `X-Netjes-Redirected` | request | The client router asks for the URL a redirect sent it to. Where no page answers, the server tells it to load the URL as a document, so the endpoint runs once. Without the header it runs twice. |
| `X-Netjes-Cookies` | response | Tells the client router that an action signed someone in or out. The router then forgets the pages it keeps for Back and Forward and clears the query cache. |
| `X-Netjes-Antiforgery` | response | Marks a 400 for a refused antiforgery token. The client sends only that call again. |
| `X-Netjes-Now` | response | The server's clock. The client uses it to judge how fresh seeded data is. |
| `X-Netjes-Offline`, `X-Netjes-Offline-Scope` | response | With `AvailableOffline()` pages: which responses the service worker may store, and whose they are. The worker drops what it stored when the visitor changes. Without them it stores nothing. |

A proxy that caches keys responses by `X-Netjes-Data` and `X-Netjes-Segments` (responses carry `Vary` for both) or caches no pages. See [caching](caching.md#cdns-and-proxies).

`X-Netjes-Offline-Scope` names the visitor. If the app lets a CDN or proxy keep a page, through its own `Cache-Control` on a `CachePage` page, that cache replays one visitor's scope to others.

While any endpoint opts in, every rendered page carries the header. Make the cache drop it from every page it keeps, or keep no pages. Leaving a page out of `AvailableOffline()` does not remove it. Netjes's own pages stay `no-store, private`.

A proxy that rewrites `Host` makes every action fail the same-origin check until the app sees its public host. Forward the host (`ForwardedHeaders.XForwardedHost`, with `ForwardedHeadersOptions.AllowedHosts` set to your host names) or list the public origin in `AllowedActionOrigins`. See [security](security.md#server-actions-and-page-actions).

To serve the app under a path, like Next.js's `basePath`, set it on both sides:

```csharp
app.UsePathBase("/docs"); // before UseNetjes()
app.UseNetjes();
```

```ts
// vite.config.ts
export default defineConfig({ plugins: [netjes({ basePath: '/docs' })] });
```

Links, forms, redirects and `router.push` take paths as if the app were at the root, and Netjes adds the base. See [routing](routing.md).

## Navigation response status

Forward `X-Netjes-Parts` and honor `Cache-Control: no-store` on [navigation streams](rendering-and-streaming.md#navigations-in-parts). Once the first layout has gone out, access logs show HTTP 200 even if the final payload reports a 404 or a server error. Use application logs to investigate those failures.

## Streamed responses through proxies

A streamed document sends its shell before its slow parts. A client navigation's payload sends each `Page.Defer` value as it completes. A server-sent event stream sends each event as it happens. A proxy that holds a response until it ends undoes all three, so Netjes tells proxies not to buffer them. See [ADR 0080](../decisions/0080-streamed-responses-tell-proxies-not-to-buffer-them-and-an-event-stream-is-never-output-cached.md):

- These carry `X-Accel-Buffering: no`: a streamed document, an NDJSON payload with deferred values, and the document .NET writes when no sidecar is ready, if it has deferred values. A complete document does not: a crawler's, the export's, or any with `StreamDocuments` off.
- Every `text/event-stream` response that passes through `UseNetjes`, `TypedResults.ServerSentEvents` and a hand-written one alike, gets `X-Accel-Buffering: no` and `no-transform` in its `Cache-Control` (`no-cache, no-transform` when it has none).
- A value the app sets wins: `X-Accel-Buffering: yes` lets a proxy buffer again.

What proxies do with these headers:

| Proxy | Without the headers | With them |
|---|---|---|
| nginx with `gzip on` (the type in `gzip_types`, `text/html` always) | Holds the response, headers included, until it ends | Passes each part on, still gzip-encoded |
| nginx without gzip | Passes each part on | Passes each part on |
| Caddy (`encode gzip zstd`) | Compresses and passes each part on | The same, but leaves an event stream uncompressed (`no-transform`) |
| Traefik (`compress`) | Compresses and passes each part on | The same |

These behaviours were measured. For a CDN or tunnel, read its documentation: most honour `no-transform`, some buffer or compress whatever the origin says.

**Idle timeouts.** Proxies close a connection that sends nothing: nginx after 60 seconds (`proxy_read_timeout`), many CDNs and tunnels after about 100. An event stream that can go quiet sends a comment line (`: keep-alive`, then a blank line) every 15 to 30 seconds.

**Request timeouts.** An app that uses ASP.NET Core's request timeouts (`AddRequestTimeouts`) takes its event streams off them with `.DisableRequestTimeout()`.

**Compression in the app.** ASP.NET Core's response compression leaves `text/event-stream` out of its default `MimeTypes`. Keep it out of `ResponseCompressionOptions.MimeTypes`. `TypedResults.ServerSentEvents` sends `Content-Encoding: identity`, which keeps its stream uncompressed in the app and in nginx either way.

**Output caching.** An event stream is never output-cached, not even under a base policy that caches every GET. The output cache holds back requests for one URL while the first runs, so a second subscriber would wait for the first stream to end.

Netjes decides this before the endpoint runs, from its metadata. `TypedResults.ServerSentEvents` declares its type. A hand-written stream declares it with `.Produces(200, contentType: "text/event-stream")`, on a handler that takes more than the `HttpContext`, so it maps as a route handler.

A request whose `Accept` asks for `text/event-stream`, as `EventSource` sends, gets the same treatment, even for a page that only a base policy caches. The page is rendered, not cached. A policy on the endpoint itself (`CacheOutput`, `[OutputCache]`) still applies, so put none on a stream.

```csharp
app.MapGet("/api/build-log", async (HttpContext http, CancellationToken cancellation) =>
{
    http.Response.ContentType = "text/event-stream";
    await foreach (var line in BuildLog.FollowAsync(cancellation))
    {
        await http.Response.WriteAsync($"data: {line}\n\n", cancellation);
        await http.Response.Body.FlushAsync(cancellation);
    }
}).Produces(StatusCodes.Status200OK, contentType: "text/event-stream");
```
