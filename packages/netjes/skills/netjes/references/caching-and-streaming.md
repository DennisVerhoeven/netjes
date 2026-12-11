# Caching, streaming and static export

## Output-cached pages

```csharp
builder.Services.AddOutputCache();
// ...
app.UseNetjes();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.UseOutputCache();          // after UseNetjes and after UseAuthentication, so signed-in users bypass it

app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) => ...)
    .CachePage(TimeSpan.FromMinutes(5), "posts");
```

- A stored page is served to every visitor, shared props included. Cache only pages that are the same for everyone: their loaders and shared props must not depend on cookies or other per-visitor state (Netjes warns once per page when a cached render reads `Request.Cookies`). Signed-in users and requests with an `Authorization` header bypass the cache.
- Evict from an action with `ServerAction.Ok().Revalidate("posts")` or `.RevalidatePath("/blog/hello")`, and from anywhere else (a webhook, a background job) with `IPageCache.RevalidateTagAsync(tag)` / `RevalidatePathAsync(path)`.
- Loaders can tag a cached response with the records it actually read using `Page.Props(...).WithCacheTags(...)` or by injecting scoped `IPageCacheTags` (also usable from layout loaders, `Page.Defer(sp => ...)` scopes, cacheable redirects and other output-cached endpoints). Tags are case-sensitive, non-blank, at most 256 characters, cannot start with `netjes-`, and are capped at 64 distinct tags per entry (policy tags stay first). Evict after the data change commits: if a final tag is evicted before the store write starts, the stale render is neither stored nor shared with waiting requests ([Tags from loaders](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/caching.md#tags-from-loaders)).
- Each query string as sent is an entry of its own, so `?utm_source=...` and a made-up `?&&` each store another copy of the page, and `SetVaryByQuery` cannot narrow that. `.CacheQueryKeys("page")` names the keys a page reads, and `.CacheQueryKeys()` says it reads none: a request with another key, an empty segment (`?page=2&`) or a segment without a name renders each time and is never stored; the page rendered for it goes out `no-store, private` unless the page sets its own `Cache-Control`, and keeps its URL as sent. Do not leave out a key that a loader or `useSearchParams()` reads: those requests still work but are not cached, and nothing warns. Weigh it on a page with many visits through tagged links, which then renders for each of them. It does nothing on an endpoint that is neither a page nor under `CachePage`, so it can stay on a group that mixes pages and APIs.
- Cached pages carry no antiforgery token: forms on them fetch one first, so they need JavaScript.
- A Content-Security-Policy is off unless the app sets one. A document with a CSP nonce is never stored, so cached pages under a policy need a hash-based one (`ContentSecurityPolicy` without `{nonce}`), and under such a policy a page must not stream. Build it from `NetjesContentSecurityPolicy.ScriptHashes`, the hashes of Netjes's inline scripts, never from a pasted hash, which a Netjes upgrade can make stale: `$"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'; base-uri 'self'"`. Keep `'self'` for the built app's module scripts, and leave out `'strict-dynamic'`, which needs a nonce. In the Development environment the module scripts come from the Vite dev server, so add its origin there, and only there, from a variable:

  ```csharp
  builder.Services.AddNetjes(options =>
  {
      var devServer = builder.Environment.IsDevelopment() ? $" http://localhost:{options.ViteDevPort}" : "";
      options.ContentSecurityPolicy =
          $"script-src 'self'{devServer} {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'; base-uri 'self'";
  });
  ```

  When browsers reach the dev server at another address, the one set in `NETJES_VITE_ORIGIN`, list that origin instead. In Development a policy also needs these, or set it outside Development only:

  - With `connect-src`, or `default-src` without `connect-src`: Vite's HMR socket, `ws://` (`wss://` for an https origin) and the dev server's host and port, such as `ws://localhost:{options.ViteDevPort}`, which neither `'self'` nor a nonce covers.
  - With `style-src-elem` or `style-src`, or `default-src` without them: the document's nonce or `'unsafe-inline'`, for the CSS that Development inlines.
  - With `img-src` or `font-src`, or `default-src` without them: the dev server's origin, for the images and fonts Vite serves.

  Neither the nonce-based nor the hash-based policy needs `'unsafe-eval'`: zod parses without compiled code in the browser, from zod 4.4.0 on. Under a hash-based policy, give forms server actions through `useAction` and `<Form action={formAction}>`: any other function action, and any function on `<SubmitButton formAction>`, makes React add an inline script whose hash follows the React version and is not in `ScriptHashes`. In JavaScript, such as a static host's headers for exported pages, the same value is `CSP_SCRIPT_HASHES` from `netjes`. A nonce-based policy that the app writes itself takes its nonce from `HttpContext.GetCspNonce()`, the one Netjes puts on the document. Netjes logs a warning, once per policy, when the policy on a document refuses Netjes's bootstrap or module scripts or, in Development, the dev server. It does not check the inline code of a `<Script>`, so list that hash yourself ([routing.md](routing.md)).
- Keys include the host and the full URL, case included. In production pin `AllowedHosts` and set the output cache's `SizeLimit`.
- Pages the output cache does not store go out `Cache-Control: no-store, private`, for visitors and signed-in users alike, unless the page sets its own header.
- In the Development environment pages are never output-cached: each request renders the page, nothing is stored, and an output-cached page goes out `no-store, private` unless it sets its own `Cache-Control`, so `UseOutputCache()` can stay in every environment, with no Development guard. Cache slow or billed upstream data in the service that loads it (`IMemoryCache`, `HybridCache`). Try caching on the built app (`npx netjes build && npx netjes start`); a `WebApplicationFactory` test of it runs in the `Testing` environment with `Netjes:Mode=Development`.
- Draft pages and draft redirects (a loader's `Page.Redirect` in draft mode), the client-rendered fallback, the page for a failed form post, action answers and antiforgery tokens always go out `no-store`, and without the headers a CDN reads ahead of `Cache-Control` (`CDN-Cache-Control`, any other `*-Cache-Control`, `Surrogate-Control`, `Edge-Control`, `X-Accel-Expires`), whatever the page set.

## Endpoints that are not pages

JSON APIs, text files and webhooks are not pages, unless `CachePage` is put on them or on their group. The page rules do not apply to their cache entries.

- Netjes adds no `Cache-Control` to their answers, including the 400 that minimal API binding answers, and none under `CachePage` either (the page rules decide entries, not headers): the handler's own goes out as set, and the output cache sends the headers set before the body is written again with every stored answer, with `Age`, and adds none. Netjes's own endpoints: `/_netjes/image` (`public, max-age=` the image `CacheDuration` with an image or a 304, none with an error), `MapSitemap` (`public, max-age=` its `cacheFor`), action answers and `/_netjes/antiforgery` (`no-store`); `MapRobotsTxt` and `MapLocaleRedirect` send none.
- ASP.NET Core's keys apply. The path in any case shares one entry, route values included (`/codes/Ab` and `/codes/aB`): `AddOutputCache(o => o.UseCaseSensitivePaths = true)` gives each spelling its own entry, app-wide, and `.CacheOutput(p => p.With(c => c.HttpContext.Request.Path.Value == "/llms.txt"))` stores that one spelling only. Every query key varies the entry: `SetVaryByQuery([])` keeps one entry whatever the query (there is no call without arguments), `SetVaryByQuery("page")` varies on the keys it lists. Both are safe only when the answer does not depend on the keys they leave out and its body does not repeat the URL.
- Only the answer to a `GET` or `HEAD` without an `Authorization` header or a signed-in user is stored, when it is a 200 that sets no cookie. `RevalidatePath` never evicts these entries: give the policy a tag (`.CacheOutput(p => p.Tag("docs"))`) and use `.Revalidate("docs")` or `IPageCache.RevalidateTagAsync("docs")`.
- They stay output-cached in the Development environment, where only pages are not. Draft mode bypasses them, the image endpoint apart.

## TanStack Query

Netjes creates one `QueryClient` per server render and per page load. `.WithQuery(key, data)` on a loader result seeds it, so `useQuery` with that key has data on the first render and fetches nothing until the data is stale (default `staleTime` one minute). Data the browser fetched more recently is kept. After an action, `.Invalidate(key)` refetches and `.WithQuery(key, data)` sets the new value. A fresh query is not fetched again on a mount or a window focus, whatever `Cache-Control` its endpoint sent; the `fetch` of a refetch can be answered by the browser's HTTP cache, and `staleTime: 0` leaves a query to HTTP caching. Configure the client with `netjes({ query: { defaultOptions } })` in `vite.config.ts`.

## Streaming slow data

```csharp
public sealed record TaskPageProps(TaskDetail Task, Deferred<IReadOnlyList<ActivityItem>> Activity);

app.MapPageLoader("/tasks/[id]", (string id, IDbContextFactory<AppDb> contexts, HttpContext http) =>
    Page.Props(new TaskPageProps(LoadTask(id), Page.Defer(ActivityAsync(contexts, id, http.RequestAborted)))));
```

```tsx
// The generated schema types `activity` as a promise, validated when it arrives (deferred() from netjes/zod).
<Suspense fallback={<p>Loading activity…</p>}>
  <ActivityFeed activity={activity} />
</Suspense>

function ActivityFeed({ activity }: { activity: PromiseLike<ActivityItem[]> }) {
  const items = use(activity);
  return <ol>{items.map((item) => <li key={item.id}>{item.summary}</li>)}</ol>;
}
```

- The shell goes out first, with `loading.tsx` or the Suspense fallback where a value is pending, and each value streams in when its task completes. Client navigations stream the same way.
- A deferred task runs alongside the rest of the request: give it its own `DbContext`, never the request's, and pass `http.RequestAborted`. Either create one from `IDbContextFactory<T>`, as above, or use the overload that runs the work in its own DI scope, started once the page's payload is written: `Page.Defer(services => services.GetRequiredService<AppDb>().ActivityAsync(id, http.RequestAborted))`.
- Without JavaScript, a fallback that is still pending stays. Crawlers (`CrawlerUserAgents`), apps with `StreamDocuments = false` and `netjes export` get the complete document.
- A boundary that is ready when the shell goes out is written in place, so it shows without JavaScript too.
- A value that fails rejects, so `use()` throws to the nearest `error.tsx`: with error details off its message is a stand-in marked `withheld`, and a cancelled task fails with "The value was cancelled".

## Offline pages

A few opted-in pages can open without a network through the app's own service worker, built on `offlinePages()` from `netjes/service-worker`:

```ts
// sw.ts, type-checked with "lib": ["ES2023", "WebWorker"]
import { offlinePages } from 'netjes/service-worker';
declare const self: ServiceWorkerGlobalScope;
const offline = offlinePages({ fallback: '/offline', basePath: '' });
self.addEventListener('install', (e) => offline.install(e));
self.addEventListener('activate', (e) => offline.activate(e));
self.addEventListener('fetch', (e) => { if (offline.handle(e)) return; /* the app's own rules */ });
self.addEventListener('message', (e) => offline.message(e));
```

- The worker stores only what the server marked with `X-Netjes-Offline: 1` (the page endpoints opted in with `.AvailableOffline()`), in one cache per visitor and registration, and serves a stored copy when the network fails or is slower than `networkTimeout` (3000 ms). A page load it has no copy of gets the `fallback` page, a payload a network error, so the router keeps the page on screen.
- Stored pages belong to the visitor in `X-Netjes-Offline-Scope`: a page for another visitor (sign-in, sign-out, another account, `unknown`) deletes every stored page, and an answer whose request began before that is never stored. A marked page whose visitor had no cache as its request began, and has one once its answer arrives (the first opted-in page after a change, or one on its way when another page opened the cache), is fetched once more in the background, never a third time. That second request is an ordinary one: stored only when its visitor's cache existed, alone, as it began and was not deleted on its way; after a sign-out its answer is the next visitor's. A visitor whose cache existed as the original request began (even one a clear deleted on the way) gets no second request. After `await clearOffline()` resolves, nothing whose request began before it was called is stored, that second request included. On a shared device, sign out, then `await clearOffline()`: it deletes the page caches by name and needs no worker. Without Web Locks in the browser it stores and serves no pages (the fallback page is still stored).
- The fallback page is fetched without cookies and survives every change of visitor: it must show nothing personal.
- It takes only same-origin `GET`s below the base path: page loads, payload requests and files under `/assets/` named as Vite names its built files (it goes by the name alone, and fetches them without cookies). JSON endpoints, event streams and other origins are left to the app's own rules.
- `keep(urls)` (the client's `netjes:keep` message, answered on the message's port once done) stores pages ahead; `clear()` deletes every stored page.

## Static export

`npx netjes export [dir]` builds, runs the app once in Production and writes every page as static HTML (default `out/`). `dir` must be inside the app: `netjes export` refuses any other folder before it builds. Dynamic pages need `.StaticParams(...)` (`.StaticParams<PostStore>(s => s.All.Select(p => new { slug = p.Slug }))`, arrays for catch-all parameters); pages that need a server take `.ExcludeFromExport()`. The export fails before writing anything for a dynamic page without static params, a page with a page action, or a page that requires authorization. Exported pages navigate with full page loads and carry no antiforgery token.

It also writes `sitemap.xml` and `robots.txt` when the app maps `MapSitemap` and `MapRobotsTxt`, the sitemap listing only exported pages (none marked `.ExcludeFromExport()`), and any other `GET` endpoint marked `.IncludeInExport()` as a file at its URL: `app.MapGet("/llms.txt", ...).IncludeInExport()` writes `out/llms.txt`, the body only. The export requests it with no query string, and any status but 200, a redirect included, fails the export; one that reads the query string is warned about in `Netjes.Export.QueryString`, and one that requires a value there fails the export. Such an endpoint needs a URL with a file extension and no route parameters, and must allow anonymous requests; a file in `public/` with its path (a `public/robots.txt` next to `MapRobotsTxt`) fails the export. `.ExcludeFromExport()` on the Map call leaves a file out, and wins over `.IncludeInExport()`; when you leave `MapSitemap` out, leave `MapRobotsTxt` out too, since `robots.txt` always names the sitemap. Both files use the `siteUrl` of the environment the export runs in, Production unless `ASPNETCORE_ENVIRONMENT` is set, so set the static host's URL for the export (`SiteUrl=https://www.example.com npx netjes export` when the app reads `app.Configuration["SiteUrl"]`); a loopback one, such as a `http://localhost:5080` fallback, is written and warned about.

The export requests every URL without a query string, and a static host serves each file for every query string. A page whose loader, or a layout loader above it, reads the query string is still exported, as the page without one, and the export logs a warning in `Netjes.Export.QueryString`. To export a page for each value, make it a route parameter with `.StaticParams(...)` (`/blog/tags/[tag]`, not `/blog?tag=`); to keep the page on a server, exclude it. A loader parameter with no default value and a type that is not nullable (`int page`, `string q`) requires the value: without one the page answers 400 and the export fails, so give it a default value or a nullable type (`int page = 1`, `string? q`) to export the page without one. On an exported page `useSearchParams()` sees no query string either, whatever the address bar shows: read `window.location.search` in an effect there, and parse it with the same schema.

## Sitemap and robots

`app.MapSitemap(siteUrl)` serves `/sitemap.xml` from the route table (dynamic pages through `.StaticParams`, pages that need authorization or call `.ExcludeFromSitemap()` left out) and `app.MapRobotsTxt(siteUrl, disallow)` serves `/robots.txt`. `netjes export` writes both ([Static export](#static-export)).

Leave `/_netjes/` out of `disallow`: `<Image>` serves every image through `/_netjes/image`, so a crawler that may not fetch it cannot index your images. The other endpoints there take posts or hand out an antiforgery token, which a crawler has no use for. Under a base path, `disallow` paths are written as given, so include the base path in them. See [Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md).

## More

[Rendering and streaming](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/rendering-and-streaming.md), [Caching](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/caching.md), [Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md) and [Static export](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/static-export.md) in the guides.
