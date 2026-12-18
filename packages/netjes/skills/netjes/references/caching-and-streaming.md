# Caching, streaming and static export

## Output-cached pages

`CachePage` stores a page's render.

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

- A stored page goes to every visitor, shared props included. Cache only pages that are the same for everyone: loaders and shared props must not depend on cookies or other per-visitor state.
- Netjes warns once per page when a cached render reads `Request.Cookies`.
- Signed-in users and requests with an `Authorization` header bypass the cache.
- Cached pages carry no antiforgery token. Forms on them fetch one first, so they need JavaScript.

**Evicting.** Evict from an action with `ServerAction.Ok().Revalidate("posts")` or `.RevalidatePath("/blog/hello")`. Evict from anywhere else, such as a webhook or a background job, with `IPageCache.RevalidateTagAsync(tag)` or `RevalidatePathAsync(path)`.

**Tags.** Tag a cached response with the records the loader read. Use `Page.Props(...).WithCacheTags(...)`, or inject the scoped `IPageCacheTags`. `IPageCacheTags` also works in layout loaders, `Page.Defer(sp => ...)` scopes, cacheable redirects and other output-cached endpoints.

- A tag is case-sensitive, non-blank, at most 256 characters, free of control characters and cannot start with `netjes-` in any case.
- An entry holds at most 64 distinct tags, and policy tags stay first.
- Evict after the data change commits. A final tag evicted before the store write starts means the stale render is neither stored nor shared with waiting requests. See [Tags from loaders](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/caching.md#tags-from-loaders).

**Query strings.** Each query string as sent is an entry of its own. `?utm_source=...` and a made-up `?&&` each store another copy of the page, and `SetVaryByQuery` cannot narrow that. `.CacheQueryKeys("page")` names the keys a page reads, and `.CacheQueryKeys()` says it reads none.

- A request with another key, an empty segment (`?page=2&`) or a segment without a name renders each time and is never stored.
- The page rendered for it goes out `no-store, private` unless the page sets its own `Cache-Control`, and keeps its URL as sent.
- List every key that a loader or `useSearchParams()` reads. A request with an unlisted key still works but is not cached, and nothing warns.
- A page visited through many tagged links renders for each visit.
- `.CacheQueryKeys` does nothing on an endpoint that is neither a page nor under `CachePage`. It is safe on a group that mixes pages and APIs.

**Content-Security-Policy.** A Content-Security-Policy is off unless the app sets `options.ContentSecurityPolicy`. A document with a CSP nonce is never stored, so a cached page under a policy needs a hash-based one: a `ContentSecurityPolicy` without `{nonce}`. Under that policy a page must not stream.

- Build the policy from `NetjesContentSecurityPolicy.ScriptHashes`, the hashes of Netjes's inline scripts. Never paste a hash, because a Netjes upgrade can make it stale.
- Keep `'self'` for the built app's module scripts. Leave out `'strict-dynamic'`, which needs a nonce.
- In Development the module scripts come from the Vite dev server. Add its origin there and only there:

  ```csharp
  builder.Services.AddNetjes(options =>
  {
      var devServer = builder.Environment.IsDevelopment() ? $" http://localhost:{options.ViteDevPort}" : "";
      options.ContentSecurityPolicy =
          $"script-src 'self'{devServer} {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'; base-uri 'self'";
  });
  ```

- When browsers reach the dev server at another address, set in `NETJES_VITE_ORIGIN`, list that origin.
- In Development a policy also needs the entries below, or set the policy outside Development only.
  - With `connect-src`, or `default-src` without `connect-src`: Vite's HMR socket, `ws://` (`wss://` for an https origin) and the dev server's host and port, such as `ws://localhost:{options.ViteDevPort}`. Neither `'self'` nor a nonce covers it.
  - With `style-src-elem` or `style-src`, or `default-src` without them: the document's nonce or `'unsafe-inline'`, for the CSS that Development inlines.
  - With `img-src` or `font-src`, or `default-src` without them: the dev server's origin, for the images and fonts Vite serves.
- Neither policy needs `'unsafe-eval'`. From zod 4.4.0 on, zod parses without compiled code in the browser.
- Under a hash-based policy, give forms server actions through `useAction` and `<Form action={formAction}>`. Any other function action, and any function on `<SubmitButton formAction>`, makes React add an inline script. Its hash follows the React version and is not in `ScriptHashes`.
- In JavaScript, for example a static host's headers for exported pages, the same value is `CSP_SCRIPT_HASHES` from `netjes`.
- A nonce-based policy that the app writes itself takes its nonce from `HttpContext.GetCspNonce()`, the one Netjes puts on the document.
- Netjes logs a warning, once per policy, when the policy on a document refuses Netjes's bootstrap or module scripts or, in Development, the dev server. It does not check the inline code of a `<Script>`: list that hash yourself, see [routing.md](routing.md).

**Keys and headers**

- Keys include the host and the full URL, case included. In production pin `AllowedHosts` and set the output cache's `SizeLimit`.
- Pages the output cache does not store go out `Cache-Control: no-store, private`, for visitors and signed-in users alike, unless the page sets its own header.
- These responses always send `no-store`, whatever header the page set:
  - Draft pages, and the redirects a loader returns in draft mode (`no-store, private`).
  - The client-rendered fallback.
  - The page shown again after a failed form post, because it holds what the visitor typed.
  - Action answers and antiforgery tokens.
- They also lose the headers a CDN reads ahead of `Cache-Control`: `CDN-Cache-Control`, any other `*-Cache-Control`, `Surrogate-Control`, `Edge-Control` and `X-Accel-Expires`.

**Development.** In the Development environment pages are never output-cached. Each request renders the page, nothing is stored, and an output-cached page goes out `no-store, private` unless it sets its own `Cache-Control`.

- Call `UseOutputCache()` in every environment, without a Development guard.
- Cache slow or billed upstream data in the service that loads it (`IMemoryCache`, `HybridCache`).
- Try page caching on the built app: `npx netjes build && npx netjes start`.
- A `WebApplicationFactory` test of it runs in the `Testing` environment with `Netjes:Mode=Development`.

## Endpoints that are not pages

JSON APIs, text files and webhooks are not pages unless `CachePage` is on them or on their group. The page rules do not apply to their entries.

**Headers**

- Netjes adds no `Cache-Control` to their answers, including the 400 that minimal API binding answers. This holds under `CachePage` too: the page rules decide entries, not headers.
- The handler's own header goes out as set. The output cache sends the headers set before the body is written again with every stored answer, with `Age`, and adds none.
- Netjes's own endpoints send:

  | Endpoint | `Cache-Control` |
  |---|---|
  | `/_netjes/image` | `public, max-age=` the image `CacheDuration` with an image or a 304, none with an error |
  | `MapSitemap` | `public, max-age=` its `cacheFor` |
  | Action answers and `/_netjes/antiforgery` | `no-store` |
  | `MapRobotsTxt`, `MapLocaleRedirect` | none |

**Entries**

- ASP.NET Core's keys apply. The path in any case shares one entry, route values included: `/codes/Ab` and `/codes/aB` are one entry.
- `AddOutputCache(o => o.UseCaseSensitivePaths = true)` gives each spelling its own entry, app-wide. `.CacheOutput(p => p.With(c => c.HttpContext.Request.Path.Value == "/llms.txt"))` stores that one spelling only.
- Every query key varies the entry. `SetVaryByQuery([])` keeps one entry whatever the query, because there is no call without arguments. `SetVaryByQuery("page")` varies on the keys it lists.
- Use either only when the answer does not depend on the keys it leaves out and the body does not repeat the URL.
- Only the answer to a `GET` or `HEAD` without an `Authorization` header or a signed-in user is stored, and only a 200 that sets no cookie.
- `RevalidatePath` never evicts these entries. Give the policy a tag (`.CacheOutput(p => p.Tag("docs"))`), then use `.Revalidate("docs")` or `IPageCache.RevalidateTagAsync("docs")`.
- They stay output-cached in the Development environment, where only pages are not. Draft mode bypasses them, the image endpoint apart.

## TanStack Query

Netjes creates one `QueryClient` per server render and per page load. `.WithQuery(key, data)` on a loader result seeds it.

- `useQuery` with that key has data on the first render and fetches nothing until the data is stale (default `staleTime`: one minute). Data the browser fetched more recently is kept.
- After an action, `.Invalidate(key)` refetches and `.WithQuery(key, data)` sets the new value.
- A fresh query is not fetched again on a mount or a window focus, whatever `Cache-Control` its endpoint sent.
- The browser's HTTP cache can answer the `fetch` of a refetch. `staleTime: 0` leaves a query to HTTP caching.
- Configure the client with `netjes({ query: { defaultOptions } })` in `vite.config.ts`.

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

- The shell goes out first, with `loading.tsx` or the Suspense fallback where a value is pending. Each value streams in when its task completes, in client navigations too.
- A deferred task runs alongside the rest of the request. Give it its own `DbContext`, never the request's, and pass `http.RequestAborted`.
- Create the `DbContext` from `IDbContextFactory<T>`, as above, or use the overload that runs the work in its own DI scope once the page's payload is written: `Page.Defer(services => services.GetRequiredService<AppDb>().ActivityAsync(id, http.RequestAborted))`.
- Without JavaScript, a fallback that is still pending stays. A boundary that is ready when the shell goes out is written in place, so it shows without JavaScript too.
- Crawlers (`CrawlerUserAgents`), apps with `StreamDocuments = false` and `netjes export` get the complete document.
- A value that fails rejects, so `use()` throws to the nearest `error.tsx`. With error details off, its message is a stand-in marked `withheld`. A cancelled task fails with "The value was cancelled".

## Offline pages

Opted-in pages open without a network through the app's own service worker, built on `offlinePages()` from `netjes/service-worker`:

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

**What the worker stores**

- It stores only what the server marked with `X-Netjes-Offline: 1`, which pages opted in with `.AvailableOffline()` send.
- It keeps one cache per visitor and registration. It serves a stored copy when the network fails or is slower than `networkTimeout` (3000 ms).
- A page load it has no copy of gets the `fallback` page. A payload gets a network error, so the router keeps the page on screen.
- The fallback page is fetched without cookies and survives every change of visitor. It must show nothing personal.
- It takes only same-origin `GET`s below the base path: page loads, payload requests and files under `/assets/` named as Vite names its built files. It goes by the name alone and fetches those files without cookies. JSON endpoints, event streams and other origins are left to the app's own rules.
- `keep(urls)` stores pages ahead. It is the client's `netjes:keep` message, answered on the message's port once done. `clear()` deletes every stored page.

**Visitors**

- Stored pages belong to the visitor in `X-Netjes-Offline-Scope`.
- A page for another visitor (a sign-in, a sign-out, another account or `unknown`) deletes every stored page.
- An answer whose request began before that deletion is never stored.
- A marked page whose visitor had no cache as its request began, and has one once its answer arrives, is fetched once more in the background, never a third time. This covers the first opted-in page after a change and a page in flight when another page opened the cache.
- That second request is an ordinary one, judged alone. It is stored only when its visitor's cache existed as it began and was not deleted on its way. After a sign-out its answer is the next visitor's.
- A visitor whose cache existed as the original request began gets no second request, even when a clear deleted that cache on the way.
- After `await clearOffline()` resolves, nothing whose request began before the call is stored, the second request included.
- On a shared device, sign out, then `await clearOffline()`. It deletes the page caches by name and needs no worker.
- Without Web Locks in the browser, the worker stores and serves no pages. The fallback page is still stored.

## Static export

`npx netjes export [dir]` builds, runs the app once in Production and writes every page as static HTML (default `out/`). `dir` must be inside the app: `netjes export` refuses any other folder before it builds.

- Dynamic pages need `.StaticParams(...)`, for example `.StaticParams<PostStore>(s => s.All.Select(p => new { slug = p.Slug }))`. Use arrays for catch-all parameters. Pages that need a server take `.ExcludeFromExport()`.
- The export fails before writing anything for a dynamic page without static params, a page with a page action, or a page that requires authorization.
- Exported pages navigate with full page loads and carry no antiforgery token.

**Other files.** The export also writes:

- `sitemap.xml` and `robots.txt`, when the app maps `MapSitemap` and `MapRobotsTxt`. The sitemap lists only exported pages, none marked `.ExcludeFromExport()`.
- Any other `GET` endpoint marked `.IncludeInExport()`, as a file at its URL. `app.MapGet("/llms.txt", ...).IncludeInExport()` writes `out/llms.txt`, the body only.

**Rules for these endpoints**

- The export requests the endpoint with no query string. Any status but 200, a redirect included, fails the export.
- An endpoint that reads the query string is warned about in `Netjes.Export.QueryString`. One that requires a value there fails the export.
- The endpoint needs a URL with a file extension and no route parameters, and must allow anonymous requests.
- A file in `public/` with the same path fails the export, for example a `public/robots.txt` next to `MapRobotsTxt`.
- `.ExcludeFromExport()` on the Map call leaves a file out and wins over `.IncludeInExport()`.
- When you leave `MapSitemap` out, leave `MapRobotsTxt` out too, since `robots.txt` always names the sitemap.
- Both files use the `siteUrl` of the environment the export runs in, Production unless `ASPNETCORE_ENVIRONMENT` is set. Set the static host's URL for the export: `SiteUrl=https://www.example.com npx netjes export`, when the app reads `app.Configuration["SiteUrl"]`. A loopback URL, such as a `http://localhost:5080` fallback, is written and warned about.

**Query strings.** The export requests every URL without a query string, and a static host serves each file for every query string. A page whose loader, or a layout loader above it, reads the query string is still exported as the page without one, with a warning in `Netjes.Export.QueryString`.

- To export a page for each value, make it a route parameter with `.StaticParams(...)`: `/blog/tags/[tag]`, not `/blog?tag=`. To keep the page on a server, exclude it.
- A loader parameter with no default value and a type that is not nullable (`int page`, `string q`) requires the value. Without one the page answers 400 and the export fails. Give it a default value or a nullable type to export the page without one: `int page = 1`, `string? q`.
- On an exported page `useSearchParams()` sees no query string either, whatever the address bar shows. Read `window.location.search` in an effect there, and parse it with the same schema.

## Sitemap and robots

`app.MapSitemap(siteUrl)` serves `/sitemap.xml` from the route table, and `app.MapRobotsTxt(siteUrl, disallow)` serves `/robots.txt`. `netjes export` writes both ([Static export](#static-export)). See [Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md).

- The sitemap lists dynamic pages through `.StaticParams` and leaves out pages that need authorization or call `.ExcludeFromSitemap()`.
- Leave `/_netjes/` out of `disallow`. `<Image>` serves every image through `/_netjes/image`, so a crawler barred from it cannot index the app's images. The other endpoints there take posts or hand out an antiforgery token, which crawlers do not use.
- Under a base path, `disallow` paths are written as given. Include the base path in them.

## More

[Rendering and streaming](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/rendering-and-streaming.md), [Caching](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/caching.md), [Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md) and [Static export](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/static-export.md) in the guides.

## Sending layouts first

Loading feedback works with whole responses. Chain `.AnswerInParts()` on a page's `MapPageLoader(...)` only when it can send layouts before the page. With `X-Netjes-Parts: 1` on an eligible GET, uncached layouts run sequentially from the outside in, then the page loader. Authorize each layout's data independently. A refusal stops the chain. Cached pages stay whole. A layout with deferred props and all layouts below it wait for the page payload, which owns the deferred values.

Finish all header work before the first layout line, including in middleware, inner layouts and the page. A cookie guarded by `!Response.HasStarted` can silently disappear. An `OnStarting` callback can run before the loader supplies its value. Middleware that kept a response collection before the endpoint started can catch and suppress a rejected write through that collection. The endpoint cannot detect this either. Leave those pages on whole responses. A detected late write causes a single whole retry and whole responses for that pattern on this server thereafter. A loader can run twice, so keep reads safe to repeat.
