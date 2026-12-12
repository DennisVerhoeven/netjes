# TaskBoard

A small multi-tenant project tracker built on the Netjes app router: React pages, with ASP.NET Core and Postgres behind them. It shows authentication, tenancy, forms that work without JavaScript, live data and streaming.

The [Blog](../Blog/README.md) is the smaller example; the [Netjes docs](../../docs/README.md) explain each feature TaskBoard uses.

## Run it

```bash
cp .env.example .env
docker compose up                      # dev: dotnet watch + Vite HMR on http://localhost:8081, with Postgres
```

To run outside Docker:

1. From the repository root, build the packages once, and again after changing `packages/netjes`:

   ```bash
   npm ci && npm run build
   ```

2. In `examples/TaskBoard`, with `.env` copied, start Postgres on 127.0.0.1:5433 (it matches `appsettings.Development.json`) with `docker compose up -d db`.
3. Run `dotnet run`. The app listens on http://localhost:5081.

Development migrates and seeds a demo account: **demo@taskboard.test / taskboard-demo**.

- `appsettings.Development.json` limits `AllowedHosts` to `localhost`, `127.0.0.1` and `[::1]`.
- The dev compose image is named `taskboard-app-dev`, so the production stack never reuses it.
- Production services use `pull_policy: build`, so `up -d` rebuilds after a `git pull`.

Production:

```bash
docker compose -f compose.yaml -f compose.prod.yaml up -d   # db, then migrate (one-off), then the app behind Caddy on :443
```

Only Caddy is reachable; the app publishes no port of its own; [Behind the proxy](#behind-the-proxy) says why.

- Caddy terminates TLS for `TASKBOARD_SITE` in `.env` and redirects plain http to https.
- A domain whose DNS points at the server gets a Let's Encrypt certificate. Ports 80 and 443 must be open.
- The default `localhost` gets a certificate from Caddy's own CA, which browsers warn about.
- Caddy binds ports 80 and 443 on the host, which needs rootful Docker. With rootless Docker or Podman, lower `net.ipv4.ip_unprivileged_port_start` to 80 first, and read the note on client addresses under [Rate limits](#rate-limits).

Production does not migrate on app start: the `migrate` service runs `dotnet TaskBoard.dll migrate` once and the app waits for it (`service_completed_successfully`). To migrate by hand, run `docker compose run --rm migrate`. Set a real `POSTGRES_PASSWORD` in `.env` (gitignored).

## What is where

| Feature | Files |
|---|---|
| Sign up, sign in, sign out: server actions with DataAnnotations validation, hashed passwords (`PasswordHasher<T>`), a local-only `returnUrl`, a no-JS fallback and rate limits. The landing page has a sign-in that stays there (`stay`), and the router refreshes the page for the user. | `Features/Auth/AuthEndpoints.cs`, `Features/Auth/AuthLimits.cs`, `app/(marketing)/login`, `register`, `app/(marketing)/page.tsx` |
| The signed-in shell: a layout loader for the sidebar's projects, and `.RequireAuthorization()` for every page below it. | `Features/Shell/AppShell.cs`, `app/(app)/layout.tsx` |
| Signed-out visitors: a 401 renders `unauthorized.tsx`, which sends them to the login page and back. | `Program.cs` (cookie events), `app/unauthorized.tsx` |
| Projects: a list, and create with `useOptimistic` and `.Revalidate()`. | `Features/Projects/ProjectsEndpoints.cs`, `app/(app)/projects/page.tsx` |
| Tenancy: the project layout's loader returns `Page.Forbidden()` for non-members and `Page.NotFound()` for unknown projects. They render `projects/forbidden.tsx` and `projects/not-found.tsx`, a level up, outside the project layout. | `Features/Board/ProjectLayout.cs`, `app/(app)/projects/[id]/layout.tsx`, `app/(app)/projects/forbidden.tsx` |
| Live stats: a JSON API polled by TanStack Query. The layout loader seeds it with `.WithQuery`, and task actions invalidate it with `.Invalidate`. | `ProjectLayout.cs`, `lib/project.ts` |
| The board: tasks by state, filters in search params (`useSearchParams(schema)`), the Done column paged, and add and move as server actions with `.RevalidatePath`. | `Features/Board/BoardEndpoints.cs`, `app/(app)/projects/[id]/page.tsx`, `components/board.tsx` |
| A task: one edit form (assignees must be members), comments with `useOptimistic`, and an activity feed streamed with `Page.Defer` and read with `deferred()` from `netjes/zod`. | `Features/Tasks/TaskEndpoints.cs`, `app/(app)/projects/[id]/tasks/[taskId]/page.tsx`, `components/task-page.tsx` |
| Leaving a task with unsaved changes: while a field differs from the stored task, the edit form guards every way of leaving (`useNavigationGuard`). It asks "Leave without saving?" for links, Back and Forward. A reload or a closed tab gets the browser's own question (`e2e/guard.spec.ts`). | `components/task-page.tsx` |
| History state: a task card's link carries the board's address, filters included, into the task's history entry (`historyState`). The task's "← Board" link goes back to it after Back, Forward and a reload (`useHistoryState` with a schema). The board loads itself again when Back shows it from memory (`useHistoryRestore`), so a task changed on its page shows in its new column (`e2e/history.spec.ts`). | `components/board.tsx`, `app/(app)/projects/[id]/page.tsx`, `app/(app)/projects/[id]/tasks/[taskId]/page.tsx` |
| A failed navigation or refresh: a link or an action's refresh gets no answer, or a server error that is no page. The page stays as it was, and the app shell says so (`useNavigation().error`). A failed refresh offers Try again (`e2e/failed-navigation.spec.ts`). | `components/navigation-failed.tsx`, `app/(app)/layout.tsx` |
| Members: owners add people by email. | `Features/Members/MembersEndpoints.cs`, `app/(app)/projects/[id]/settings/page.tsx` |
| Titles: `export const metadata` with a template in the root layout, and `.WithMetadata` from C#. | `app/layout.tsx`, every loader |
| Loading and error states inside their layouts. | `app/(app)/projects/[id]/loading.tsx`, `app/(app)/error.tsx`, `app/error.tsx` |
| Data: EF Core, snake_case names, an `IEntityTypeConfiguration` per entity, and the `InitialSchema` migration. | `Data/` |
| A page package: the help center from `examples/HelpCenter`, mounted in the marketing group with `app.MapHelpCenter("/(marketing)/help")`. Its pages are at `/help`, inside the marketing chrome. `.Override("/help/contact")` replaces the package's contact page with TaskBoard's own. The package's loader still serves that page, and TaskBoard's page reads the package's props schema. TaskBoard's shortcuts page sits in the package's `(center)` group, inside its layout. `styles/global.css` sets the package's `--help-*` tokens to TaskBoard's colours. | `Program.cs`, `vite.config.ts`, `app/(marketing)/help/`, `styles/global.css`, `../HelpCenter/` |
| Types from C#, all generated from the C# records: page and layout props (`pages[...]`, `layouts[...]`), shared props, the stats API (`api[...]`) and its URL (`endpointUrl()`), server actions (`serverActions[...]`) and typed routes (`route()`, `<Link href>`). | `generated/netjes.ts`, `Program.cs` (`UseSharedProps`, the enum converter), `lib/project.ts` |

## Design notes

- **Page loaders run before layout loaders.** The project layout refuses non-members. Each page loader under it checks access too (`db.AccessAsync`), so no data is read for them. Each server action is a separate endpoint and checks membership itself.
- **Form inputs are records with `init` properties.** ASP.NET Core's form binding answers 400 for a positional record when the post lacks any constructor field. `init` properties keep their defaults, so `[Required]` answers with a field error.
- **`Page.Defer` work gets its own `DbContext`.** It runs while the request's context still serves the layout loaders, and a `DbContext` must not be used concurrently. `AddDbContextFactory` registers both the factory and the per-request context.
- **One set of types.** The pages use the zod schemas Netjes generates from the C# records, so nothing is written twice.
  - Enums are C# enums (`TaskState`, `TaskPriority`, `MemberRole`). One `JsonStringEnumConverter` writes them as camelCase strings, so they arrive as `z.enum([...])`.
  - Only client input, such as the board's search-param filters, has hand-written schemas.
  - The app rewrites `generated/netjes.ts` when it starts in development mode.
  - CI runs `npx netjes generate --check`. It needs no database: `Program.cs` skips the development migration and seed when `app.GetNetjesCommand()` names a command.
- **Task numbers** come from `Project.NextTaskNumber`. One atomic `UPDATE ... RETURNING` bumps it in the same transaction as the task insert. People adding a task at once queue on the project row and get consecutive numbers.

## Security

### Behind the proxy

Outside Development the auth cookie is always `Secure`, so it never travels over plain http. That is why production runs behind Caddy: over plain http, browsers keep a `Secure` cookie only for `localhost`.

The app sends HSTS on https responses. It redirects http to https when it knows its https port (`ASPNETCORE_HTTPS_PORT`). Leave that variable unset in the compose stack. Caddy redirects first, and with the variable set the app would redirect its own healthcheck too. The healthcheck is plain http from 127.0.0.1, which is not the proxy, so the app would never report healthy and Caddy, which waits for it, would not start.

Caddy talks to the app over plain http on the `edge` network and passes the visitor's scheme and address in `X-Forwarded-Proto` and `X-Forwarded-For`. The app believes those headers only from the addresses in `ForwardedHeaders:KnownNetworks`.

- In compose, that is Caddy's fixed address on `edge` (`TASKBOARD_PROXY_ADDRESS`, in `TASKBOARD_EDGE_SUBNET`). Change both if the subnet overlaps one of your networks.
- From any other sender the headers are ignored, loopback included.
- With no networks configured, the middleware is left out altogether.
- Behind another proxy, put its address (or network, in CIDR) in `ForwardedHeaders__KnownNetworks__0`.

Do not set `ASPNETCORE_FORWARDEDHEADERS_ENABLED` instead. It makes ASP.NET Core believe every sender, so anyone who reaches the app directly could claim to be on https or to come from any address.

### Rate limits

Sign-in and sign-up answer 429, with `Retry-After`, past these limits. They live in the `AuthLimits` configuration section, for example `AuthLimits__SignInsPerAccount`. Each must be at least 1, or the app does not start.

| Limit | Default |
|---|---|
| `SignInsPerAddress` | 20 sign-in attempts a minute per client address |
| `SignInsPerAccount` | 10 sign-in attempts in 15 minutes per email, right password or wrong |
| `SignUpsPerAddress` | 10 sign-ups an hour per client address |

The sign-in and sign-up forms show a 429 under the password and keep what was typed (`withTooManyAttempts` in `components/forms.tsx`). A post without JavaScript gets the error page.

- The client address is the visitor's, from Caddy. An IPv6 `/64` counts as one address.
- The account limit counts every attempt before the password is checked, so parallel guesses cannot get past it.
- It counts unknown emails the same way, so a 429 does not tell anyone whether an account exists.
- The cost: anyone can use up an account's attempts, so the owner waits up to 15 minutes.
- The limits live in memory, per process, so each instance counts on its own.

The per-address limits depend on the address the app sees. When every visitor shows the same address, the limits apply to everyone together, and one client can block all sign-ins with 20 posts a minute. This happens with:

- Another proxy that is not in `ForwardedHeaders:KnownNetworks`: the app sees the proxy's address.
- Rootless Docker or Podman, whose port forwarding can give Caddy the gateway's address, not the visitor's.

List the proxy in front of the app in `ForwardedHeaders:KnownNetworks`, and make sure it sees the visitors' real addresses.

### Sign-up says when an email is taken

Sign-up creates the account and signs in at once, with no email confirmation. So it must say when an email already has an account ("There is already an account with this email"). Anyone can use that to learn whether an address is registered.

A generic answer needs a confirmation email: accept every sign-up, send a link, and tell an existing account holder by email. TaskBoard sends no email, so it keeps the plain message and limits sign-ups per address to slow harvesting down. Adding a member tells a signed-in project owner, in the same way, whether an email has an account.

### Signing out does not revoke a copied cookie

The auth cookie is a self-contained, encrypted ticket. It is valid for 14 days and renewed while in use. Signing out deletes the browser's copy, but a copy taken earlier keeps working until it expires. Taking a copy needs a separate compromise: the cookie is `HttpOnly`, so page scripts cannot read it.

To close the gap:

- Add a security stamp: a random value per user in the database, set as a claim at sign-in and checked in `CookieAuthenticationEvents.OnValidatePrincipal`, which rejects the principal on a mismatch. Change the stamp on sign-out, password change or role change, and every older cookie stops working. ASP.NET Core Identity's `SecurityStampValidator` does this, checking every `ValidationInterval` (30 minutes by default).
- Keep tickets on the server with `CookieAuthenticationOptions.SessionStore`, an `ITicketStore` backed by Postgres or Redis. The cookie then holds only a key, and sign-out removes the ticket.

With either option, shorten `ExpireTimeSpan`.

## Tests

```bash
dotnet test --project ../../tests/TaskBoard.Tests   # the real app against Postgres in Testcontainers (needs Docker)
npm test                                            # Vitest component tests with createTestApp, and the help center's documents with renderDocument
npm run typecheck                                   # TypeScript against the generated types
npx netjes generate --check                         # fails when generated/netjes.ts is out of date (no database needed)
npm run test:e2e                                    # Playwright, dev and production, on ports 8090/8091/8190
```

The integration tests talk to the app over https, because the auth cookie is `Secure` outside Development. They set the client address with a test header and raise the per-address limits for the shared app, since every in-process request has the same (missing) address. `AuthLimitTests` runs apps of its own with low limits. `ProxyTests` covers which senders the forwarded headers are believed from. The e2e servers lift the per-address limits too, because every test signs up from 127.0.0.1.

Some suites check what production depends on:

- `TenantIsolationTests` lists every loader and action of the app. It tries each one that takes a project or a task with another user's project, task and member ids: documents, client navigations (also with the owner's layout keys), HEAD, action calls and forms without JavaScript. Every try gets 401, 403 or 404, none of the project's data, and no change in the database. The class header names the classes that cover the sign-in, sign-up and projects loaders and actions, which take no project.
- `UserChangeTests` and `e2e/user-change.spec.ts` (in a real tab) sign out and in as someone else while the layouts stay mounted. The first user's layout keys reuse nothing. The spec also signs in from the landing page's form, which stays on the page and shows the user at once.
- `OutputCacheInstancesTests` runs two instances on one output-cache store and key ring, with a cached page (TaskBoard caches none). Entries are shared, and revalidation evicts for both. Signed-in visitors are never served or stored. A payload that reuses a layout is shared only under the same `SegmentKeySecret`, so no instance serves one under a key the visitor never sent.
- `SidecarCrashTests` runs the built app in a process of its own (`npm run build` first). It kills the sidecar while a page streams and expects the response cut and the next render whole. It also stops the sidecar (`kill -STOP`) and expects `/healthz` to report Unhealthy until Netjes has killed and restarted it, then a whole render from the new process. It listens on a free port or on `TASKBOARD_TEST_PORT`.
- `e2e/navigation.spec.ts` overtakes a slow navigation with a newer click or the back button.
- `e2e/failed-navigation.spec.ts` cuts the connection for the router's requests of one page. The refresh after adding a task, and a link, keep the board on screen with the app shell's notice and load no document. When the connection is back, Try again and the link bring the page.
- `e2e/guard.spec.ts` leaves a task with unsaved changes by a link, Back, Forward and closing the tab. Each asks first. For Back and Forward the address bar shows the task again while the question is open. Browsers differ in when they fire `popstate`, so it also runs in Firefox against the production server, and in WebKit against the development server. WebKit keeps no `Secure` cookie over plain http, and the production sign-in cookie is one. Install them once with `npx playwright install chromium firefox webkit`.
- `HelpCenterTests` and `e2e/help.spec.ts` check the help center inside the marketing chrome: the override, TaskBoard's page in the package's group, and the package's 404. The server tests need no database, so they are not Docker tests.
- `e2e/no-js.spec.ts` posts every form of the app without JavaScript, in development and production:
  - signing up, and signing in from a page that needs it and landing back on it;
  - starting a project, and signing out (and Back after it);
  - adding and moving a task, editing a task, commenting and adding a member.

  Each post gets a redirect, or the page again with the errors and what was typed. The project pages render inside a loading boundary, and the board is larger than React's 12.8 kB streaming chunk. So the tests also show that a boundary ready with the shell is written in place.

The end-to-end suite starts a throwaway Postgres container on 127.0.0.1:8432 (`e2e/db.mjs`) with a database per mode, and removes it afterwards (`e2e/global-teardown.mjs`).

- `E2E_DB_PORT` moves the container. It is named `taskboard-e2e-db`, or `taskboard-e2e-db-<port>` on another port, so runs on different ports do not collide.
- `E2E_DEV_PORT`, `E2E_PROD_PORT` and `E2E_VITE_PORT` move the app servers.
- The production run migrates with the `migrate` command first, like the compose stack.
