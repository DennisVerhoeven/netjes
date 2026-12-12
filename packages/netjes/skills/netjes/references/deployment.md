# Deployment

A Netjes app is an ASP.NET Core app that needs Node at runtime. The .NET process starts and supervises the Node sidecar that renders pages. `NetjesOptions.NodeExecutable` sets the Node binary (default `node` on the `PATH`). Only `netjes export` output runs without either.

## Build and publish

```bash
npx netjes generate --check   # in CI: the generated types match the C# types
npm test && npm run typecheck && dotnet build
dotnet test tests/MyApp.Tests -c Release   # the C# tests, where the app has them; a plain dotnet test runs none
dotnet publish -c Release -o bin/publish   # runs `npm run build`, ships dist/ (client, server bundle, sidecar)
cd bin/publish && ASPNETCORE_ENVIRONMENT=Production dotnet MyApp.dll
```

`npx netjes start` runs the app in Production from the source tree. `--dll bin/publish/MyApp.dll` runs it from the publish folder. In production the routes come from the built client manifest, so an unbuilt page file does not exist.

These startup failures each log one critical entry saying what is wrong and what to do, then exit with code 1:

- No build in Production: run `npm run build`.
- A `node` the app cannot start: set `Netjes:NodeExecutable`.
- A sidecar script that is not installed or built: run `npm install` in development, `npm run build` in production.
- In development: the Vite dev server's port is taken, `vite.config.ts` has an error (with Vite's code frame), or a package it imports is not installed (`npm install`).

Under `WebApplicationFactory` the start throws that message instead. Other startup exceptions, such as a route conflict, keep their stack.

An exception that nothing catches, at startup or on a thread of the app's own, aborts the app like any .NET crash: exit code 134 on Linux and macOS. ASP.NET Core catches a request's exceptions, and a page renders its `error.tsx`. The host catches an exception from a `BackgroundService` and stops the app with exit code 0.

## Docker

`netjes new` writes a `Dockerfile` and, for an npm app, Compose files. A standalone pnpm app gets them with `--compose`. A pnpm workspace app never does and builds with `docker build -f <app>/Dockerfile .` from the workspace root.

- `docker compose up`: development, with `dotnet watch` and Vite HMR, ports bound to localhost.
- `docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d`: the production image: non-root user, read-only filesystem, health check on `/healthz`, Data Protection keys in a named volume.
- Both publish the app on host port 8080. `APP_PORT` (in the shell or `.env`) moves it.
- Development also publishes Vite on 5173. `VITE_PORT` moves it, the same port inside and out, with `Netjes__ViteDevPort` set to it.

The production image runs `tini -s -- dotnet MyApp.dll`. tini is PID 1, passes `docker stop`'s SIGTERM on and exits with the app's code. A crash ends the container (134), so `restart: always` acts.

When .NET itself is a container's PID 1, its abort does not end the container:

- On arm64 it spins at 100% CPU and never exits. After a crash after startup, the app keeps serving and `/healthz` still passes.
- On x86-64 under emulation it has been seen to exit after a few seconds, with 139 instead of 134.

An image of the app's own, or one from an older template, needs an init too. Copy the template's `tini` stage, `COPY` and `ENTRYPOINT`, or use the host's init (`docker run --init`, Compose `init: true`, ECS `initProcessEnabled`).

The image restores Netjes from NuGet and npm, so the app must reference the packages, as one made with `npx netjes new` does. From a Netjes checkout, pass `--packages`.

For pnpm, run `pnpm dev` on the host and build with `docker build .` from the app folder. `netjes new` picks pnpm when pnpm launches it or a pnpm workspace is above the app. `--package-manager pnpm` forces it. A workspace app builds from the workspace root, as above.

Behind a proxy, streamed responses and event streams already carry `X-Accel-Buffering: no`. An app's own value wins.

## Production settings

- `AllowedHosts`: pin it to the site's host names. `appsettings.Development.json` already limits Development to loopback names.
- HTTPS: outside Development the template calls `UseHsts()` and `UseHttpsRedirection()`. Behind a proxy that terminates TLS, call `UseForwardedHeaders()` first and trust only that proxy's network (`KnownIPNetworks`). The app then sees https and the visitor's address.
- Data Protection keys sign antiforgery tokens and draft-mode cookies. Keep them across restarts (the production compose file mounts a volume) and share them between instances.
- Instances behind a load balancer share the output-cache store and need the same `Netjes:SegmentKeySecret` (32 bytes or more).
- `Netjes:SidecarProcesses`: the number of Node processes rendering in production. The default is 1. For CPU-heavy pages use about one per core.
- Generated social images (`opengraph-image.tsx`, `twitter-image.tsx`): install the optional peers `satori` and `@resvg/resvg-wasm`. Rasterizing PNGs uses sidecar CPU, so output-cache public cards with `CachePage` and cache tags.
- While no sidecar is ready (crashed or unresponsive, restarting), the server sends documents for the browser to render instead of failing (`ClientRenderFallback`, on by default). `/healthz` reports Unhealthy. Register the check with `builder.Services.AddHealthChecks().AddNetjes()` and `app.MapHealthChecks("/healthz")`.
- The app restarts a Node process that exits. In production it also restarts one that answers no health ping within `RenderTimeout` (at least 5 s). The host needs only a restart policy on the container's exit (`restart: always`). A custom `Netjes:SidecarScript` must answer `GET /health` with any status, without reading a request body.
- Output caching: set `SizeLimit`. See [caching-and-streaming.md](caching-and-streaming.md).
- `Netjes:PublicConfig` is sent to the browser as is. Put secrets in other configuration.
- Telemetry: add the `Netjes` ActivitySource and Meter (`NetjesTelemetry.Name`) to OpenTelemetry. They report loader, action and render spans and render durations.

Security headers: every response through `UseNetjes()` gets `X-Content-Type-Options: nosniff`. So every response needs its real `Content-Type`: a script or stylesheet with a wrong one, or none, is refused. A page that an endpoint writes with `Response.WriteAsync` shows as plain text, unless the endpoint first sets `Response.ContentType = "text/html; charset=utf-8"`.

Every document also gets `Referrer-Policy` and a same-origin framing policy. If the app's policy has `frame-ancestors`, the document gets the `X-Frame-Options` that it implies instead. Netjes skips a header the app already sets. `Netjes:SecurityHeaders` configures them (`Enabled: false` turns them off).

A Content-Security-Policy is off until you set `NetjesOptions.ContentSecurityPolicy`:

- With `{nonce}` in the policy, you get a nonce-based policy.
- Without it, put `NetjesContentSecurityPolicy.ScriptHashes` in the policy's `script-src` for a hash-based policy, which output-cached pages need. See [caching-and-streaming.md](caching-and-streaming.md).

## Startup work and CLI commands

`netjes generate` and `netjes routes` run the app once in command mode, without serving or starting Node. Skip startup work they do not need, such as migrations or seeding:

```csharp
if (app.GetNetjesCommand() is null)
{
    await SeedAsync(app.Services);
}
```

## Static hosting

`npx netjes export` writes the site as static HTML to `out/` for any static host. [caching-and-streaming.md](caching-and-streaming.md#static-export) lists what it needs and refuses.

## More

[Deployment](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/deployment.md) and [Security](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/security.md) in the guides, and every option in [Options](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/options.md).
