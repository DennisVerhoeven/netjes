# Deployment

This guide is for app developers taking a Netjes app to production: what `dotnet publish` produces and what the server needs, the template's Docker and Compose setup, configuration, running several instances behind a load balancer, health checks, telemetry and logs, and running behind a proxy or under a base path. Security settings to review before you go live are in [security](security.md).

## Build and publish

A Netjes app is an ASP.NET Core app with a client build next to it. `dotnet publish` makes both:

```bash
dotnet publish -c Release -o bin/publish
```

The build leaves `bin/`, `obj/` and a `publish/` folder in the project out of the app's content, so `-o publish` works as well as `-o bin/publish`. A folder with another name is not left out: the Web SDK takes the JSON and config files under the project folder as content, so it would be copied into the next build's output. The template's `.gitignore` and `.dockerignore` list `publish/`.

The Netjes package's `build/Netjes.targets`, imported into every project that references it, runs `npm run build` during publish (`vite build && vite build --ssr` in the template) and ships `dist/` with the app:

- `dist/client/`: the browser's JavaScript and CSS, content-hashed under `assets/`, and the files from `public/`, with Vite's manifest in `.vite/`, and next to it, for an app that lists [page packages](page-packages.md), the record of their names, versions and files (`netjes.json`), from which the app routes their pages.
- `dist/server/`: the server bundle the Node processes import, with React and every other dependency bundled in, and the sidecar script (`netjes-sidecar.mjs`).

The published folder runs without `node_modules`. Three MSBuild properties change what publish does:

| Property | Default | |
|---|---|---|
| `NetjesSkipClientBuild` | unset | `true` publishes a `dist/` that is already built, for a CI step or Docker stage that builds the client on its own. |
| `NetjesBuildCommand` | `npm run build` | The command that builds the client. |
| `NetjesRoot` | the project's folder | Where `package.json` and `dist/` are. |

For a pnpm app, set the build command when publishing from the host:

```bash
dotnet publish -c Release -o bin/publish -p:NetjesBuildCommand="pnpm run build"
```

`netjes build` does the client build on its own (it also writes the generated types first), and `netjes start` runs the app in Production from the project or a published `.dll` (run from the `.dll`'s folder). See the [CLI reference](../reference/cli.md).

## What the server needs

- The ASP.NET Core runtime, 10.0.16 or newer.
- Node.js `^22.22.2 || ^24.15.0 || >=26.0.0` (Node.js 22.22.2 or a later 22, 24.15.0 or a later 24, or 26 or newer), as `node` on the path (or `NetjesOptions.NodeExecutable`). Netjes starts the Node processes itself; you do not run them.
- The published folder, with `dist/`. In Production the app reads `dist/client/.vite/manifest.json` at startup and stops when it is missing. An app that mounts a page package reads `dist/client/.vite/netjes.json` too, and stops when the package is not in it, or when its halves or its Netjes range do not fit ([Page packages](page-packages.md#mounting-a-package)).

The app runs in Production mode whenever the environment is not Development (`ASPNETCORE_ENVIRONMENT`); `Netjes:Mode` sets the mode outright.

When the app finds no build, or cannot start Node.js, it says so in one line and exits with code 1. It logs the reason as a critical entry, the last thing it logs, with what to do:

```text
crit: Netjes.Rendering.ViteManifestProvider[0]
      No production build found at '/app/dist/client/.vite/manifest.json'. To develop, run `npm run dev` or `pnpm dev`, or start the app with ASPNETCORE_ENVIRONMENT=Development. To run in production, run your package manager's build command (`npm run build` or `pnpm run build`) in '/app'.
```

For Node.js the line is `Could not start 'node'. Is Node.js installed and on the PATH? Set Netjes:NodeExecutable to use another executable.` For a build without the sidecar script, the message gives the missing path and the npm and pnpm build commands. A container runtime or process manager sees exit code 1 for these failures. In a test host such as `WebApplicationFactory`, the start fails with that message instead ([testing](testing.md#the-app-over-http)).

Exit code 1 is for these failures only, and in Development for a Vite dev server that does not start ([the sidecar pool](rendering-and-streaming.md#the-sidecar-pool)). An exception that nothing catches, such as one thrown from `Program.cs` or on a thread the app starts itself, ends the app as .NET ends any process that crashes: it prints the exception with its stack and aborts, which is exit code 134 (SIGABRT) on Linux and macOS. That includes Netjes's other startup checks, such as page files in a `pages/` folder or two pages that match the same URLs: `UseNetjes()` and `MapPages()` throw their exception into `Program.cs`. `Environment.FailFast` and a stack overflow end it the same way. A request's exceptions do not end it: ASP.NET Core catches them, and Netjes renders a page's as its [error page](rendering-and-streaming.md#error-pages). The host catches one from a `BackgroundService`, logs it and stops the app with exit code 0. In a container, the abort ends the process only under an init; see [a crash in a container](#a-crash-in-a-container).

## Docker

An app scaffolded from a Netjes checkout references the checkout. Pass `--packages` when scaffolding an app to build with the generated Dockerfile so Docker can restore the published packages.

### npm and Compose

An npm app made with `netjes new` has a `Dockerfile` and three Compose files.

```bash
docker compose up                                                     # development: dotnet watch + Vite HMR on http://localhost:8080
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d  # the production image, on port 8080
```

Both stacks publish the app on port 8080 of the host. To use another port, set `APP_PORT`, in the shell or in a `.env` file next to the Compose files: `APP_PORT=8090 docker compose up` serves development on http://localhost:8090, and the same variable moves the production stack. The app listens on 8080 inside the container either way. Development also publishes Vite's port, 5173, which `VITE_PORT` moves, the same way: `VITE_PORT=5190 docker compose up` serves the app's modules from http://localhost:5190. Vite listens on that port inside the container too, because the browser loads the page's modules from it (Compose sets `Netjes__ViteDevPort` to the same number), so set `VITE_PORT` instead of mapping the port by hand. Two apps in development at once need a different `APP_PORT` and `VITE_PORT` each.

The `Dockerfile` has these stages:

| Stage | What it does |
|---|---|
| `deps` | `npm ci`, cached until `package.json` or the lockfile changes. |
| `dev` | The .NET SDK with Node, running `dotnet watch run`; the source is bind-mounted. The app listens on the image's `ASPNETCORE_HTTP_PORTS`, 8080. |
| `client` | `npm run build`: `dist/client` and `dist/server`. |
| `build` | `dotnet publish` with `-p:NetjesSkipClientBuild=true`, taking `dist/` from `client`. |
| `tini` | Ubuntu's `tini` package, installed in the SDK image, for the static binary that `production` copies. |
| `production` | The ASP.NET Core runtime image plus the `node` and `tini` binaries and the published app. tini starts the app (`tini -s -- dotnet MyApp.dll`, see [below](#a-crash-in-a-container)) as the non-root `app` user, and a `HEALTHCHECK` checks `/healthz`. |

The Compose files:

- `docker-compose.yml` defines the `app` service from the `production` stage, with `pull_policy: build`, so `up -d` always builds and never reuses a stale or development image.
- `docker-compose.override.yml`, which Compose loads by default, switches to the `dev` stage, bind-mounts the source, publishes the app's port (8080, or `APP_PORT`) and Vite's (5173, or `VITE_PORT`) on `127.0.0.1` only, since development error pages show stack traces and Vite serves the source, and keeps ASP.NET Core's Data Protection keys for the container's root user on a named volume, so rebuilding the image does not fail the antiforgery tokens of pages that are open. `docker compose down -v` removes the volume.
- `docker-compose.prod.yml` publishes the app on port 8080, or `APP_PORT`, and runs the container read-only, with a `tmpfs` at `/tmp`, `no-new-privileges`, every capability dropped, limits of one CPU and 512 MB, `restart: always`, and a named volume for ASP.NET Core's Data Protection keys, which sign antiforgery tokens and the draft mode cookie, so they survive restarts and new images.

ASP.NET Core logs a warning at startup that those keys are not encrypted at rest. Encrypt them with one of the `ProtectKeysWith...` methods (a certificate, Azure Key Vault) if that matters where you run.

### pnpm images

Develop on the host with `pnpm dev`. Both pnpm scaffolds include a production Dockerfile. Run `pnpm install` and commit the lockfile before building.

- For a standalone app, run `docker build .` from the app folder. The `deps` stage reads `package.json` and `pnpm-lock.yaml` and runs `pnpm install --frozen-lockfile`.
- For an app in a workspace, include the app in the `packages` globs in `pnpm-workspace.yaml` and build from the workspace root with `docker build -f apps/my-app/Dockerfile .`. Use the actual app path for `-f`. The frozen install uses a directory filter such as `--filter "{./apps/my-app}..."` to include the app and its transitive workspace dependencies. The generated `Dockerfile.dockerignore` excludes `bin`, `obj` and `dist` in the app folder, leaving sibling packages' inputs available. At scaffold time, `netjes new` appends the workspace root's `.dockerignore` rules to that file. Keep the copied rules up to date when the root file changes, since Docker uses the app's `Dockerfile.dockerignore` for the build context.

Both images run the published app as a non-root user under tini and check `/healthz` on port 8080. The client stage uses `pnpm run build` and the .NET stage publishes its output with `NetjesSkipClientBuild=true`. Mount persistent storage writable by the `app` user at `/home/app/.aspnet/DataProtection-Keys` to retain ASP.NET Core Data Protection keys across container replacements.

Pass `--compose` to `netjes new` for a standalone pnpm app to include the three Compose files and a `dev` stage. Use the same Compose commands and `APP_PORT` and `VITE_PORT` settings as above. The `dev` stage runs `pnpm dev` with frozen dependencies from the image and the source bind-mounted from the host. The production Compose file uses the `production` stage and mounts the Data Protection volume. In a pnpm workspace, use `pnpm dev` on the host and build the production image from the workspace root.

Why the scaffold follows the package manager, and builds a workspace app's image from the workspace root: [ADR 0078](../decisions/0078-netjes-new-follows-the-package-manager.md).

### A crash in a container

The production image starts the app with `tini -s -- dotnet MyApp.dll`. tini is the container's first process, PID 1, and the app runs as its child. tini passes the signals it gets on to the app, so `docker stop` stops the app at once; it reaps processes left without a parent; and it exits with the app's exit code, or 128 plus the number of the signal that ended the app. A crash then ends the container with code 134, and `restart: always` starts it again.

Without an init, .NET is the container's PID 1, and the kernel ignores a signal that a container's PID 1 has no handler for. A crash, from an exception that nothing catches, `Environment.FailFast` or a stack overflow, makes .NET abort the process with SIGABRT, which then does not end it. On arm64 the thread that crashed spins at 100% of a CPU and the process never exits, so the container stays up and no restart policy acts. After a crash at startup the container is unhealthy, but after a later one, such as on a thread of the app's own, the rest of the app keeps serving and its health check still passes. On x86-64 under emulation, the process has been seen to end after a few seconds, with code 139 instead of 134. The startup failures that exit with code 1 ([What the server needs](#what-the-server-needs)) end the process with or without an init; Netjes's other startup checks end it as any crash does, so they need the init too.

So any image that runs a Netjes app needs an init as PID 1. In an image of your own, or one made from an earlier template, copy the `tini` stage, its `COPY` into the production stage and the `ENTRYPOINT` from the template's `Dockerfile`. Or have the host start an init: `docker run --init`, `init: true` on a Compose service, or `initProcessEnabled` in the `linuxParameters` of an Amazon ECS container definition. A host's init covers only the containers it starts that way; `docker run` without `--init`, Kubernetes and most other hosts run the image's entry point as PID 1. tini in the image also runs under a host's init: `-s` makes it reap the app's orphaned processes there too, without warning that it is not PID 1.

## Configuration

`NetjesOptions` binds from the `Netjes` configuration section, so any ASP.NET Core configuration source sets it: `appsettings.json`, `appsettings.Production.json`, environment variables (`Netjes__SidecarProcesses=4`, `Netjes__Images__RemoteHosts__0=images.example.com`), the command line. Code in `AddNetjes(options => ...)` runs after the binding and wins.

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

`Netjes:PublicConfig` is sent to the browser as it is and read with `usePublicConfig()`, so the same build runs in every environment (see [data loading](data-loading.md)). Every option and key is in the [options reference](../reference/options.md).

Startup work the CLI's `generate` and `routes` commands do not need, such as migrating a database, can be skipped with `app.GetNetjesCommand()`:

```csharp
if (app.Environment.IsDevelopment() && app.GetNetjesCommand() is null)
{
    await Database.MigrateAndSeedAsync(app.Services);
}
```

## Sizing

- `SidecarProcesses` (default 1) sets how many Node processes render pages. A process renders one document at a time on one core, so an app whose pages take real CPU time to render wants about one per core. Client navigations do not use them. See [rendering](rendering-and-streaming.md#the-sidecar-pool).
- The image endpoint's memory is bounded by its settings, roughly `MaxConcurrency` × (2 × `MaxSourceBytes` + 4 bytes × the processor's `MaxPixels`) + `MaxRemoteFetches` × `MaxSourceBytes`. Lower them in small containers; see [images](images.md).
- The output cache's `SizeLimit` (100 MB by default) bounds the memory of the in-memory store.

### Generated social images

An app with [generated social images](metadata.md#generated-social-images) installs `satori` and `@resvg/resvg-wasm` before the server build. Missing peers stop development startup or the SSR build and name the file that needs them. An app with only static social images needs neither peer. The server build includes the generator code, the WebAssembly rasterizer and the default font in `dist/server/`. Publish that whole directory. Production does not need a separate npm install. The client build has none of the image renderer.

Image generation uses CPU and memory in the same Node processes that render pages. One process can generate one image at a time. The app allows eight requests to wait on its render slots. When there is no room, it responds with 503 and `Retry-After: 1`. A render that has not finished by `RenderTimeout` causes the sidecar to exit so the supervisor can replace it. The client-render fallback uses only image descriptions it already has. A payload missing a description after a failed lookup is not cached. Measure page latency and resident memory under your crawler traffic before increasing `SidecarProcesses`. For public cards, prefer output caching and reuse the post's cache tag so an edit invalidates both the page and its image.

## Several instances

Behind a load balancer, any instance may answer any request, including each client navigation of one visitor. The instances need to share three things, and a rolling deploy runs two builds side by side for a while.

### The Data Protection key ring

Authentication cookies, antiforgery tokens and the draft mode cookie are protected with ASP.NET Core Data Protection. Give every instance the same application name and a key ring they all read, as for any ASP.NET Core app behind a load balancer:

```csharp
builder.Services.AddDataProtection()
    .SetApplicationName("MyApp")
    .PersistKeysToFileSystem(new DirectoryInfo("/keys")); // or a database, Redis, Azure Blob Storage
```

### The output-cache store

Cached pages use ASP.NET Core output caching, whose default store is in memory, per instance. Each instance then renders and stores its own copy of a page, and `Revalidate`, `RevalidatePath` and `IPageCache` evict only on the instance that ran them. Register a store the instances share, such as Redis (`Microsoft.AspNetCore.OutputCaching.StackExchangeRedis`):

```csharp
builder.Services.AddStackExchangeRedisOutputCache(options => options.Configuration = "redis:6379");
builder.Services.AddOutputCache();
```

Then an entry stored by one instance is served by the others on the same build (for payloads that reuse a layout, only with the same secret, below), and revalidating on one evicts for all. Signed-in visitors are never served or stored either way.

### The segment key secret

On client navigations the router sends the keys of the layouts it holds (`X-Netjes-Segments`), and the server skips the layout loaders whose key is unchanged. Keys are signed with `NetjesOptions.SegmentKeySecret`, which is random per process by default, so a key one instance issued means nothing to another: that instance loads the layout in full.

The output cache keys a client payload by which layouts the visitor holds a valid key for. A payload that reuses a layout is also keyed by a fingerprint of the secret (never the secret itself), because it names the visitor's key, and only instances with the same secret accept it. Documents and full payloads reuse nothing, so every instance on the store shares them, whatever its secret.

With the default secret, then, a layout is reused only when the instance that signed the visitor's key answers, and each instance stores its own payloads that reuse a layout. To reuse layouts on every instance and share those entries, set the same secret everywhere, at least 32 bytes, kept out of source control like any secret:

```bash
openssl rand -base64 32                  # once
Netjes__SegmentKeySecret=<that value>    # in every instance's environment
```

Changing the secret makes the keys that clients hold unknown, so their next navigation loads its layouts in full, and leaves the entries stored under the old one to expire.

### Rolling deploys

While a deploy replaces instances one by one, instances on the old and the new build answer side by side and share the store. Every cached page is keyed by the client build, the version of the Vite build the instance serves, so neither serves the other's entries: a document names its own build's assets, which instances on the other build may not have, and a payload from another build makes the client load the page again. Each build renders and stores its own copies, so the new build starts with an empty cache, and the old build's entries expire on their own.

A visitor whose browser runs the old build and whose navigation reaches a new instance gets the new build's payload, so the browser loads that page as a new document; there is nothing to configure for that. Until the deploy completes, a load balancer that spreads one visitor's requests over both builds can send that document, or a later navigation, to the other build again, and each switch loads the page anew. Sticky sessions avoid that.

### Size and hosts

A cached page's entry is keyed on the host, the path and query string as sent, and the client build, and the cache's size limit counts bodies, not keys. Pin `AllowedHosts`, name the query keys each cached page reads with `.CacheQueryKeys(...)`, so other query strings add no entries ([caching](caching.md#query-strings-a-page-does-not-read)), and bound the store's size (`SizeLimit` for the in-memory store, the server's memory limit for Redis).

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

The app restarts its own Node processes: one that exits, and in production one that stops answering without exiting. Netjes pings a process that has answered no render for 5 seconds, and kills and restarts one that gives no answer within `RenderTimeout` (15 seconds by default, never less than 5); the check reports it as restarting from the moment it is taken out ([rendering](rendering-and-streaming.md#restarts)). So a restart policy that acts when the app's own process exits, as the template's `restart: always` does, is all the host needs; a probe of `/healthz` tells a load balancer which instances render on the server right now.

## Telemetry

Netjes reports traces and metrics through an `ActivitySource` and a `Meter`, both named `Netjes` (`NetjesTelemetry.Name`). With OpenTelemetry:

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

A span that an exception ends has the status `Error` and the exception as an event. A server action has no route of its own: ASP.NET Core's request span for the call names the action's own path, such as `/_netjes/actions/posts.save`, as its `http.route`.

The call to the Node process carries `traceparent`, and the process logs it with render errors, so its logs can be matched to the trace.

| Metric | Unit | Tags |
|---|---|---|
| `netjes.render.duration` | s | `netjes.route`, `http.route`, `netjes.response`, `http.response.status_code` |
| `netjes.sidecar.render.duration` | s | |
| `netjes.sidecar.fallbacks` | documents | `netjes.route`, `http.route` |
| `netjes.web_vitals.lcp`, `.inp`, `.fcp`, `.ttfb` | ms | `netjes.route`, `http.route`, `netjes.web_vitals.rating` |
| `netjes.web_vitals.cls` | | `netjes.route`, `http.route`, `netjes.web_vitals.rating` |

### Routes in two notations

`netjes.route` is the route pattern in page-file syntax (`/blog/[slug]`, `/docs/[...path]`, `/shop/[[...rest]]`), and never a URL. `http.route` is the same route as the route template ASP.NET Core reports for its own request span and `http.server.request.duration` (`/blog/{slug}`, `/docs/{**path:minlength(1)}`, `/shop/{**rest}`), as [OpenTelemetry's semantic conventions](https://opentelemetry.io/docs/specs/semconv/http/http-spans/) name it. Both are on every span and metric that has a route, so a render time can be put next to the request that waited for it, and a trace is found by either. A route group's folder adds nothing to either, and a page package's page has the URL where the package is mounted. A pattern that is not a page of the app has no `http.route`: a web vitals report with a route the app lacks is still recorded, under `netjes.route` of `unknown`, without one.

### Bucket boundaries

The histograms advise explicit bucket boundaries (`InstrumentAdvice<T>.HistogramBucketBoundaries`), which the OpenTelemetry SDK uses unless a view of the app says otherwise; OpenTelemetry's defaults (0, 5, 10, 25 ... 10000) are made for milliseconds, and put nearly every render in seconds in the first bucket.

| Histogram | Boundaries |
|---|---|
| `netjes.render.duration`, `netjes.sidecar.render.duration` | 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10 seconds, those ASP.NET Core advises for `http.server.request.duration` |
| `netjes.web_vitals.lcp`, `.inp`, `.fcp`, `.ttfb` | 50, 100, 200, 300, 500, 800, 1000, 1500, 1800, 2500, 3000, 4000, 6000, 10000 ms, with the vitals' own limits among them (INP 200 and 500, TTFB 800 and 1800, FCP 1800 and 3000, LCP 2500 and 4000) |
| `netjes.web_vitals.cls` | 0.01, 0.025, 0.05, 0.1, 0.15, 0.25, 0.5, 1, 2.5, with 0.1 and 0.25 the limits of good and poor |

An app that registers a view for one of them (`AddView("netjes.render.duration", new ExplicitBucketHistogramConfiguration { ... })`) keeps its own boundaries, and exporters that do not read advice are not affected.

Tags carry route patterns and templates, never URLs. `netjes.package`, the npm name of a mounted page package, is on spans only, and `netjes.page` names a package's file by its id (`@acme/help-center/app/contact/page.tsx`). On `netjes.render` it names the package whose file renders, so a page the app replaces with `.Override` has none there, while the spans of the package's loader and page action, which still serve that page, carry it.

### Web vitals

To collect Core Web Vitals from real visitors, turn on `NetjesOptions.CollectWebVitals`, install `web-vitals`, and render `<WebVitals />` from `netjes/vitals` in the root layout. Each page load then posts its vitals to `/_netjes/vitals`, which records them as the `netjes.web_vitals.*` histograms. The endpoint accepts anyone's reports, so it checks each one and tags it only with route patterns the app has (`unknown` otherwise). `useReportWebVitals(callback)` from the same module hands you the measurements to send elsewhere.

## Logs

Netjes logs through `ILogger`, under these categories:

| Category | What it logs |
|---|---|
| `Netjes.Sidecar.NodeSidecar` | The Node processes: their output (stdout as information, stderr as warnings, without terminal colour codes), exits with their last lines, restarts, processes taken out and back, and processes killed because they stopped answering (errors). In production also a warning when a sidecar script of the app's own (`Netjes:SidecarScript`) exits while a health ping waits for its answer, and an error when watching a process for answers fails, after which that process is no longer pinged. |
| `Netjes.Sidecar.NodeSidecarHostedService` | Why the app could not start its Node processes, or in development the Vite dev server: one critical entry, after which the app exits with code 1. |
| `Netjes.Rendering.ViteManifestProvider` | That the app started in Production without a build: one critical entry, after which it exits with code 1. |
| `Netjes.Rendering.PageRenderer` | Documents sent for the browser to render, deferred values that could not be delivered, output-cached pages that cannot be stored (a nonce, an endpoint that is not keyed, the middleware order), Content-Security-Policies that refuse what documents need (once per policy; see [security](security.md#what-netjes-checks)). |
| `Netjes.Rendering.PageErrorMiddleware` | Exceptions while serving a page (errors) and bad requests (warnings). |
| `Netjes.Rendering.CachePaths` | Output-cached renders that read a request cookie. |
| `Netjes.Rendering.PageCachePolicy` | Development: once, at Information, that pages are not output-cached there. |
| `Netjes.Deferred` | `Page.Defer` values that failed or could not be serialized. |
| `Netjes.ServerActions` | Server action calls that failed (errors) or were refused (warnings). |
| `Netjes.Sitemap` | At debug level, that `/sitemap.xml` answered 404 because the base path is longer than its URLs may carry ([sitemap and robots](metadata.md#sitemap-and-robots)). |
| `Netjes.Routing.RouteDiagnostics` | [Route warnings](routing.md) at startup. |
| `Netjes.Routing.FileSystemRouteTableProvider` | Development: route table rescans and the conflicts they find. |
| `Netjes.TypeGen.TypeGenHostedService` | Writing `generated/netjes.ts` in development mode, and the `generate` and `routes` commands. |
| `Netjes.Export.StaticExportService` | `netjes export`: what it wrote, why a page or an endpoint marked `.IncludeInExport()` could not be exported, and warnings about a `sitemap.xml` or `robots.txt` written for a loopback site URL ([static export](static-export.md#sitemap-and-robotstxt)). |
| `Netjes.Export.QueryString` | `netjes export`: warnings about page loaders and layout loaders of exported pages, and endpoints marked `.IncludeInExport()`, that read the query string, which the export never sends ([static export](static-export.md#loaders-that-read-the-query-string)). |

Set their levels as for any category:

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

Behind a reverse proxy or a TLS-terminating load balancer, tell the app what the visitor sent, trusting only the proxy's network. The examples do it like this:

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

A proxy in front of a Netjes app must pass these headers through unchanged:

| Header | Direction | Why |
|---|---|---|
| `X-Netjes-Data`, `X-Netjes-Segments` | request | Client navigations ask for the page payload, and name the layouts they hold. |
| `X-Netjes-Redirected` | request | The client router asks for the URL a redirect sent it to; where no page answers it, the server tells the router to load it as a document, so its endpoint runs once. Without it, such a URL is requested twice. |
| `X-Netjes-Cookies` | response | Tells the client router that an action signed someone in or out, so it forgets the pages it keeps for Back and Forward and clears the query cache. |
| `X-Netjes-Antiforgery` | response | Marks a 400 for a refused antiforgery token, the only one the client sends again. |
| `X-Netjes-Now` | response | The server's clock, which the client uses to judge how fresh seeded data is. |
| `X-Netjes-Offline`, `X-Netjes-Offline-Scope` | response | With a page marked `AvailableOffline()`: which page responses the app's service worker may store, and whose they are, so it drops what it stored when the visitor changes. Without them, the worker stores nothing. |

A proxy that also caches must keep responses apart by `X-Netjes-Data` and `X-Netjes-Segments` (they carry `Vary` for both), or not cache pages; see [caching](caching.md#cdns-and-proxies). `X-Netjes-Offline-Scope` names the visitor. If the app lets a CDN or proxy keep a page (its own `Cache-Control` on a `CachePage` page), that cache replays one visitor's scope to others. Every rendered page carries the header while any endpoint opts in, so have the cache drop it from every page it keeps, or not keep pages; leaving a page out of `AvailableOffline()` does not remove it. Netjes's own pages stay `no-store, private`.

A proxy that rewrites `Host` makes every action fail the same-origin check until the app sees its public host. Forward the host as well (`ForwardedHeaders.XForwardedHost`, with `ForwardedHeadersOptions.AllowedHosts` set to your host names), or list the public origin in `AllowedActionOrigins`; see [security](security.md#server-actions-and-page-actions).

To serve the app under a path, like Next.js's `basePath`, set it on both sides:

```csharp
app.UsePathBase("/docs"); // before UseNetjes()
app.UseNetjes();
```

```ts
// vite.config.ts
export default defineConfig({ plugins: [netjes({ basePath: '/docs' })] });
```

Links, forms, redirects and `router.push` take paths as if the app were at the root, and Netjes adds the base; see [routing](routing.md).

## Streamed responses through proxies

A streamed document sends its shell before its slow parts, a client navigation's payload sends each `Page.Defer` value as it completes, and a server-sent event stream sends each event as it happens. A proxy that holds a response until it has ended undoes all three. Netjes tells proxies not to ([ADR 0080](../decisions/0080-streamed-responses-tell-proxies-not-to-buffer-them-and-an-event-stream-is-never-output-cached.md)):

- A streamed document, an NDJSON payload with deferred values and the document .NET writes when no sidecar is ready, with deferred values, carry `X-Accel-Buffering: no`. A complete document (for a crawler, the export or with `StreamDocuments` off) does not.
- Every `text/event-stream` response that passes through `UseNetjes`, `TypedResults.ServerSentEvents` and a hand-written one alike, gets `X-Accel-Buffering: no` and `no-transform` added to its `Cache-Control` (`no-cache, no-transform` when it has none).
- A value the app sets wins: `X-Accel-Buffering: yes` lets a proxy buffer again.

What proxies do with them:

| Proxy | Without the headers | With them |
|---|---|---|
| nginx with `gzip on` (the type in `gzip_types`, `text/html` always) | Holds the response, headers included, until it ends | Passes each part on, still gzip-encoded |
| nginx without gzip | Passes each part on | Passes each part on |
| Caddy (`encode gzip zstd`) | Compresses and passes each part on | The same, but leaves an event stream uncompressed (`no-transform`) |
| Traefik (`compress`) | Compresses and passes each part on | The same |

Those were measured. For CDNs and tunnels in front of the app, check their documentation: most honour `no-transform`, and some buffer or compress whatever the origin says.

- **Idle timeouts.** Proxies close a connection that sends nothing for a while: nginx after 60 seconds (`proxy_read_timeout`), many CDNs and tunnels after about 100. An event stream that can go quiet sends a comment line (`: keep-alive`, followed by a blank line) every 15 to 30 seconds.
- **Request timeouts.** An app that uses ASP.NET Core's request timeouts (`AddRequestTimeouts`) takes them off its event streams with `.DisableRequestTimeout()`.
- **Compression in the app.** ASP.NET Core's response compression leaves `text/event-stream` out of its default `MimeTypes`: keep it out of `ResponseCompressionOptions.MimeTypes`. `TypedResults.ServerSentEvents` sends `Content-Encoding: identity`, which keeps its stream uncompressed in the app and in nginx either way.
- **Output caching.** An event stream is never output-cached, not even under a base policy that caches every GET: the output cache holds back the requests for one URL while the first runs, so a second subscriber would wait for the first stream to end. Netjes decides that before the endpoint runs, from the endpoint's metadata: `TypedResults.ServerSentEvents` declares its type, and a hand-written stream declares it with `.Produces(200, contentType: "text/event-stream")` (a handler that takes more than the `HttpContext`, so it maps as a route handler). A request whose `Accept` asks for `text/event-stream`, as `EventSource` sends, is treated the same, also for a page that only a base policy caches: the page is rendered, neither served from the cache nor stored. A policy on the endpoint itself (`CacheOutput`, `[OutputCache]`) still applies: don't put one on a stream.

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
