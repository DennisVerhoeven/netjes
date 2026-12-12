# Blog

A small blog built with Netjes: posts, tags, likes, docs, a guestbook and a streaming demo. It shows C# loaders, a layout loader, a catch-all route, a form that works without JavaScript, TanStack Query seeded from C#, streaming, images, metadata and a static export.

It mounts the [help center](../HelpCenter/README.md) page package at `/help` and is the app that package is developed in. It builds against `src/Netjes` and `packages/netjes` in this repository. [TaskBoard](../TaskBoard/README.md) is the larger example, with authentication and a database.

## Run it

From the repository root, once, and again after changing `packages/netjes`:

```bash
npm ci && npm run build
```

Then:

```bash
cd examples/Blog
dotnet run            # http://localhost:5080, with the Vite dev server on 5173
```

`dotnet run` starts the app in Development with the Vite dev server, so pages update as you edit them. To serve the build instead, run Production:

```bash
npm run build
ASPNETCORE_ENVIRONMENT=Production dotnet run --no-launch-profile   # http://localhost:5000
```

With Docker, from the repository root:

```bash
docker compose up                                                     # development: dotnet watch and Vite, http://localhost:8080
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d # the production image, on port 8080
```

The development container binds its ports to localhost only. `appsettings.Development.json` limits `AllowedHosts` to `localhost`, `127.0.0.1` and `[::1]`. Add a name there to reach the dev app by another host.

The production container runs as a non-root user on a read-only filesystem. A named volume holds the Data Protection keys, which sign antiforgery tokens.

## What is where

| Feature | Files |
|---|---|
| The home page: the latest posts, and a hero `<Image>` resized by SkiaSharp | `Features/Posts/PostPages.cs`, `app/page.tsx`, `public/hero.png` |
| The post index: a `?tag=` filter that reaches the C# loader, and a title from C# (`.WithMetadata`) | `Features/Posts/PostPages.cs`, `app/blog/page.tsx` |
| A post: `.CachePage` for 30 seconds, likes seeded into TanStack Query (`.WithQuery`), related posts streamed with `Page.Defer` and read with `deferred()`, `.CacheQueryKeys()`, and `.StaticParams` for the export. See [the cache section](#the-post-pages-cache) | `Features/Posts/PostPages.cs`, `app/blog/[slug]/page.tsx`, `components/RelatedPosts.tsx` |
| Likes: a JSON API read through TanStack Query, with its URL from `endpointUrl()`, put under the base path with `useHref`, and the `posts.like` server action with `useOptimistic`, whose result goes into the query cache | `Features/Posts/PostLikesApi.cs`, `components/LikeButton.tsx` |
| The docs: a layout loader for the table of contents, which runs once per visit to the section; a catch-all route; `loading`, `error` and `not-found` files inside the docs layout; a title template of its own | `Features/Docs/DocsPages.cs`, `app/docs/` |
| The guestbook: a page action (`MapPageAction`) with validation that works without JavaScript, a rate limit, and `.ExcludeFromExport()` | `Features/Guestbook/`, `app/guestbook/page.tsx` |
| Streaming: a page that is interactive before its slow part arrives | `Features/Streaming/StreamingDemo.cs`, `app/streaming/page.tsx` |
| Shared props: the site name and the navigation, typed as `sharedProps`. Their links are `Href` in C# and are checked where the pages parse the props | `Program.cs`, `SiteProps.cs`, `components/SiteHeader.tsx` |
| Offline pages and an installable app. Details in [the offline section](#offline-pages-in-the-blog) | `sw.ts`, `vite.config.ts`, `Program.cs`, `Features/Docs/DocsPages.cs`, `Features/Posts/PostPages.cs`, `app/offline/page.tsx`, `components/OfflineWorker.tsx`, `components/ClearSavedPages.tsx`, `components/DocsEdition.tsx`, `components/NavigationNotice.tsx` |
| A nonce-based Content-Security-Policy, web vitals reported to .NET metrics, the sitemap and `robots.txt`, output caching and a health check | `Program.cs`, `app/layout.tsx` |
| The icon, the home screen icon and the web app manifest, as files at the root of `app/`. Netjes serves them at the site root and links them from every page, under the base path too. The layout needs no `<link>` tags. `assets/render.mjs` at the repository root renders `apple-icon.png` from `icon.svg` | `app/icon.svg`, `app/apple-icon.png`, `app/manifest.webmanifest` |
| A `beforeInteractive` script in the root layout. It puts the class `js` on `<html>` before the first paint, under the nonce policy. `app/document.test.ts` lists its hash for a policy without a nonce | `app/layout.tsx`, `app/document.test.ts` |
| A base path (`PathBase=/base`, like Next.js's `basePath`) and forwarded headers from known proxies only | `Program.cs` |
| Not-found and error pages | `app/not-found.tsx`, `app/error.tsx` |
| The help center page package, mounted at `/help`. Details in [the help center section](#the-help-center-page-package) | `Program.cs`, `vite.config.ts`, `app/layout.tsx`, `../HelpCenter/` |

## The post page's cache

`/blog/[slug]` uses `.CachePage` for 30 seconds. In the Development environment every page renders for each request.

Outside Development, the output cache keeps only client-navigation payloads. The Content-Security-Policy uses nonces, so each document renders on every request, and the app logs a warning. See [what is stored](../../docs/guides/caching.md#what-is-stored).

`.CacheQueryKeys()` says the post reads nothing from the query string. A request with one, such as `?utm_source=...`, renders each time and is not stored either. See [query strings a page does not read](../../docs/guides/caching.md#query-strings-a-page-does-not-read).

## Offline pages in the Blog

The home page and the docs are `.AvailableOffline()`. The service worker keeps them and shows them offline.

- `sw.ts` is built to `/sw.js` by `netjes({ serviceWorker })` and registered from the root layout, under the base path too.
- `/offline` is the fallback for a page the worker never kept.
- The footer's "Remove saved pages" calls `clearOffline()`.
- A doc seeds the edition into TanStack Query (`.WithQuery`). A kept copy shows its saved edition and asks again once the connection is back.
- The layout tells the visitor when a navigation got no answer, and keeps the page (ADR 0071).
- The policy has `worker-src 'self'`, because `'strict-dynamic'` gives a worker no other way.
- The manifest above makes the app installable.

See [Offline pages](../../docs/guides/offline.md).

## The help center page package

- `app.MapHelpCenter("/help")` mounts it inside the root layout, and `netjes({ packages })` lists it. The Blog's build then includes its pages and Tailwind tokens.
- `.WriteTypes("../HelpCenter/generated/netjes.ts")` writes the package's own generated file, so `npx netjes generate --check` checks it too.
- `.ExcludeFromExport()` leaves its pages out of the static export, because its article page posts to a page action.
- The footer links it. Its links, forms and 404 stay below `/help`, under the base path too.

## The guestbook's limits

The guestbook keeps the newest 200 entries in memory. Signing is anonymous, so it is limited to 10 signatures a minute per client address, then 429. An IPv6 visitor's whole `/64` counts as one address.

- Behind a reverse proxy, list the proxy's network in `ForwardedHeaders:KnownNetworks`. The limit then applies to the visitor's address and not the proxy's. With no networks listed, the app ignores `X-Forwarded-For`.
- `Guestbook:SignsPerMinute` sets another limit. A value that is not a positive whole number is ignored.
- The end-to-end servers raise the limit, because every test signs from 127.0.0.1.

## Tests

```bash
npm test                                     # Vitest: components, the post index and the guestbook page with createTestApp, the about page's and a help page's documents with renderDocument
npm run typecheck                            # TypeScript against the generated types
npx netjes generate --check                  # fails when generated/netjes.ts, or the help center's, is out of date
dotnet test --project ../../tests/Blog.Tests # the guestbook store's cap, the rate limit, the help center below /help, and the pages the app keeps offline
npm run test:e2e                             # Playwright, below
npm run export                               # netjes export, into out/
```

`npm run export` logs four warnings:

- The `/blog` loader reads `tag` from the query string, which the export never sends. The exported `/blog` lists every post whatever the tag. See [loaders that read the query string](../../docs/guides/static-export.md#loaders-that-read-the-query-string).
- `sitemap.xml` and `robots.txt` are written with the `http://localhost:5080` fallback, so their links point at localhost. `SiteUrl=https://www.example.com npm run export` gives them the site's URL and removes both warnings. See [sitemap and robots.txt](../../docs/guides/static-export.md#sitemap-and-robotstxt).
- `/blog/[slug]` is output-cached under a nonce-based policy, so it renders on every request.

`npm run test:e2e` builds the app and runs Playwright against these servers:

| Project | What it runs | Port |
|---|---|---|
| `development` | `dotnet run` in Development, with the Vite dev server on 5190 | 5090 |
| `production` | `npm run build`, then the app in Production | 5091 |
| `basepath` | Development under the base path `/base`, Vite on 5192 | 5092 |
| `fallback` | Production with a Node process that exits after startup and never comes back, so documents render in the browser | 5093 |
| `offline` | `offline.spec.ts` against the production server, with service workers allowed. The other projects block the app's worker, so no other spec sees a request a worker answers | 5091 |
| `export` | `netjes export` of the production build, served from its files | any free port |

The variables `E2E_DEV_PORT`, `E2E_PROD_PORT`, `E2E_VITE_PORT`, `E2E_BASE_PORT`, `E2E_BASE_VITE_PORT`, `E2E_FALLBACK_PORT` and `E2E_EXPORT_PORT` move the ports. Outside CI, Playwright reuses a server that already listens on a port. `CI=1` always starts fresh ones. Install Chromium once: `npx playwright install chromium`.
