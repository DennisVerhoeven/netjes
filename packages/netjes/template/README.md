# __TITLE__

A React app on ASP.NET Core, built with Netjes: Vite, Tailwind CSS, TanStack Query, zod, Vitest, xUnit and Playwright are set up.

```bash
npm run dev        # dotnet watch + Vite HMR, http://localhost:5080
npm test           # Vitest: component tests and the home page's document
dotnet test tests/__NAME__.Tests   # C# tests of the loader and the server action, in memory
npm run test:e2e   # Playwright, on a development and a production server (npx playwright install chromium once first)
npm run typecheck  # every .ts and .tsx file
npm run routes     # the route table, from C#
npx netjes build   # types, client and server bundles
npx netjes info    # check Node.js, the .NET SDK, the packages and this setup
dotnet publish -c Release
```

- `app/` holds the pages, as in the Next.js App Router: `page.tsx` is `/`, `about/page.tsx` is `/about`, `layout.tsx` wraps them all, `not-found.tsx` and `error.tsx` handle the rest. `app/document.test.ts` renders the home page's whole document, as the server sends it, with `renderDocument` from `netjes/testing`.
- `app/icon.svg` is the app's icon, the Netjes mark until you replace it: Netjes serves it at `/icon.svg` and links it from every page. `favicon.ico`, `apple-icon.png` and `manifest.webmanifest` next to it work the same way. Put other static files in `public/` (create it), which is served at the site root.
- `Features/` holds the C# side, one folder per feature: `Features/Home/HomePage.cs` maps the home page's loader and the `home.greet` server action the form calls.
- `tests/__NAME__.Tests/` holds the C# tests: `AppFactory.cs` runs the real app in memory, with no Node and no client build, and `HomePageTests.cs` tests the home page's loader and form. `e2e/` holds the Playwright tests, which `playwright.config.ts` runs against the app in Development and in Production. `__NAME__.csproj` leaves these two root folders out of the app's build, so keep the app's own C# out of them.
- `tsconfig.json` points to two configs: `tsconfig.app.json` checks the app's code without Node's types, `tsconfig.node.json` checks `vite.config.ts`, `playwright.config.ts`, `e2e/` and `scripts/` with them.
- `AGENTS.md` tells coding agents how the app is laid out and what the rules are; `CLAUDE.md` imports it for Claude Code.
- `Properties/launchSettings.json` holds the `http` launch profile that `dotnet run` and IDEs (F5) use: the app in Development on http://localhost:5080, as `npm run dev` runs it but without `dotnet watch`.
- `generated/netjes.ts` holds zod schemas for what the loaders and actions return, typed server action references, typed routes and typed endpoint URLs. The app rewrites it when it starts in Development; commit it, and run `npx netjes generate --check` in CI.

Outside Development, `Program.cs` sends HSTS on https responses and redirects http to https once the app knows its https port (`ASPNETCORE_HTTPS_PORT` or `ASPNETCORE_HTTPS_PORTS`). Behind a proxy that terminates TLS, add `UseForwardedHeaders()` (trusting only that proxy) so proxied requests count as https and get HSTS, and let the proxy redirect plain http. Netjes adds `X-Content-Type-Options: nosniff` to every response that passes through `UseNetjes()`, static files and API endpoints included, and `Referrer-Policy` and `X-Frame-Options` (`SAMEORIGIN`, or what a Content-Security-Policy's `frame-ancestors` implies) to every document it renders; see `NetjesOptions.SecurityHeaders` to change that.

<!--netjes:if pnpm-->
Develop on the host with `pnpm dev`. __COMPOSE_SETUP__ Run `pnpm install` and commit `pnpm-lock.yaml`. To build the production image, run `__DOCKER_BUILD__` from the __DOCKER_CONTEXT__. The image runs as the non-root app user under tini and checks `/healthz` on port 8080. Mount a persistent volume writable by the `app` user at `/home/app/.aspnet/DataProtection-Keys` to keep ASP.NET Core Data Protection keys across container replacements. When scaffolding from a Netjes checkout for use with Docker, pass `netjes new --packages` so Docker can restore the published packages.
<!--netjes:else-->
With Docker: `docker compose up` for development, `docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d` for production. Both publish the app on port 8080 of the host, development on 127.0.0.1 only; set `APP_PORT`, in the shell or a `.env` file, to use another port (`APP_PORT=8090 docker compose up`). Development also publishes Vite on 5173; `VITE_PORT` moves it (`VITE_PORT=5190 docker compose up`). The production image runs the app under tini, which passes the signal of `docker stop` on to the app and ends the container when the app crashes, with exit code 134, so `restart: always` starts it again. In Development `appsettings.Development.json` limits `AllowedHosts` to loopback names (a DNS-rebinding guard); add a name there if you reach the dev app by another host. The Docker build restores Netjes from NuGet and npm, which is how any app made by `npx netjes new` references it. Only an app scaffolded from a Netjes checkout references the checkout instead; scaffold it with `netjes new --packages` to build it in Docker.
<!--netjes:end-->
