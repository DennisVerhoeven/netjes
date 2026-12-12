# Caching

By default pages go out with `Cache-Control: no-store, private`, so no browser, proxy or CDN keeps them. `CachePage` stores a page in ASP.NET Core's output cache, and `AvailableOffline()` lets a service worker keep it. The client's cache of server state (TanStack Query) is in [data loading](data-loading.md#server-state-with-tanstack-query).

## What browsers keep by default

Page responses go out with `Cache-Control: no-store, private`. A document is the HTML a full page load gets. A client payload is the JSON the client router fetches on a navigation. Both get the header.

Two cases are the exception. A page that sets the header itself keeps its own. Outside the Development environment, a response the output cache stores gets none from Netjes.

The default exists because a page carries per-user data, such as shared props and an antiforgery token. Browsers show a page they kept on Back and Forward without asking the server. A kept page would show a signed-in user's page on Back after they sign out. Next.js sends the same header for its dynamic pages.

Back past a full page load therefore fetches the page again, unless the browser's back/forward cache restores it. Chrome restores `no-store` pages while the site's cookies are unchanged.

To keep a page in the browser's cache, set its own `Cache-Control` in its loader or in an endpoint filter:

```csharp
app.MapPageLoader("/about", (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "public, max-age=300";
    return Page.Props();
});
```

Back then shows that page from the browser's cache, even after a sign-out.

The first page a visitor loads sets the antiforgery cookie. That response goes out with ASP.NET Core's own `Cache-Control: no-cache, no-store` and `Pragma: no-cache` instead, so no browser or proxy keeps it either. Later pages reuse the cookie and get the default.

Netjes forces `no-store` on these responses, whatever header the page set:

- Draft pages, and the redirects a loader returns in draft mode (`no-store, private`).
- The [client-rendered fallback](rendering-and-streaming.md#when-no-sidecar-is-ready) (`no-store`).
- The page shown again after a failed form post, because it holds what the visitor typed (`no-store`). This covers a server action's post without JavaScript and a page action's post with or without it.
- Server action answers and `/_netjes/antiforgery` (`no-store`).

All of them also go out without the headers a CDN reads ahead of `Cache-Control`. See [CDNs and proxies](#cdns-and-proxies).

Static files are ASP.NET Core's. In production, the content-hashed files Vite writes under `/assets` go out with `Cache-Control: public, max-age=31536000, immutable`. The other files in `public/` go out with no `Cache-Control`.

## No-store and a service worker's cache

`no-store` applies to HTTP caches: the browser's cache and the proxies and CDNs in between. A service worker's cache, the Cache API, ignores it.

A page marked [`AvailableOffline()`](../reference/csharp-api.md#availableoffline) keeps its own `Cache-Control`. By default that is `no-store, private`, which HTTP caches do not keep. A `public` header that the app sets, for example under `CachePage`, lets them keep the page. The app's service worker stores the page either way.

The Cache API matches `Vary` only against the headers of the request each response was stored with. A worker that stores by URL does not keep those headers, so the cache cannot tell a page's document from its payload. The worker therefore keeps documents and payloads apart itself, and the server tells it what it may store and whose it is:

- **What is stored.** A 200 response to a `GET` or `HEAD` from an `AvailableOffline()` page carries `X-Netjes-Offline: 1`, whether it is a document or a client payload. Drafts, pages rendered after a failed form post, page action responses, the client-rendered fallback, error pages, not-found pages and redirects do not carry it.
- **Complete payloads.** An `AvailableOffline()` page ignores `X-Netjes-Segments` and sends every layout's props. A stored payload therefore works after any page, not only after one that holds the same layouts. Under `CachePage` the payload is stored once, whatever layouts the client says it holds.
- **Whose it is.** While any endpoint is `AvailableOffline()`, every page the renderer writes carries `X-Netjes-Offline-Scope`. That includes documents, client payloads, and not-found and error pages. The value is one of three:
  - `anon` for a visitor who is not signed in.
  - A hash of the user's identifier for a signed-in visitor. The identifier is the `NameIdentifier` claim, else `sub`. The hash also covers the application's name, so the identifier never appears in the header. The hash is not a secret: whoever knows the application's name and can guess an identifier can compute it.
  - `unknown` when the server cannot tell the user apart, for example when the signed-in user has no `NameIdentifier` or `sub` claim. Such a response also leaves out `X-Netjes-Offline`.

**Scope changes.** The worker drops every stored page when a page arrives for another scope. After a sign-out or an account switch that a page follows, a stored page never shows to the next visitor. The worker does not see a sign-out that no page follows, such as a `fetch` that answers 204 or a redirect to another site. In that case sign the visitor out, then `await clearOffline()`, which the [offline guide](offline.md) describes.

**When the scope is set.** The scope is set as the response starts, from the request's user. A page from the output cache therefore carries the current visitor's scope, not the scope of the visitor it was rendered for. Redirects, static files and other endpoints carry no scope. In an app that registers authentication, a page answered before authentication ran carries neither header. An output cache placed ahead of `UseAuthentication()` does this, for example.

**Shared caches.** `Cache-Control` stays the page's own, a `public` one included. A CDN or proxy that keeps such a page would replay one visitor's scope to others. A shared cache that keeps pages must therefore drop `X-Netjes-Offline-Scope` from every page it keeps, or not keep pages. Leaving a page out of `AvailableOffline()` does not remove the header, because every rendered page carries the scope while any endpoint opts in.

**Other ways to tell visitors apart.** The scope is the request's user. An app that tells visitors apart some other way, such as its own cookie and no `ClaimsPrincipal`, must not mark those pages `AvailableOffline()`. They would all be stored as `anon`.

## Output-cached pages

`CachePage` stores a page in ASP.NET Core output caching, like incremental static regeneration in Next.js. The page renders at most once per `duration` and is served from the cache in between.

```csharp
builder.Services.AddOutputCache();
// ...
app.UseNetjes();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.UseOutputCache(); // after UseNetjes and after authentication

app.MapPageLoader("/blog/[slug]", (string slug, PostStore store) => /* ... */)
    .CachePage(TimeSpan.FromSeconds(30), "posts");
```

`CachePage(duration, params tags)` works on anything that takes endpoint conventions: a page loader, `MapPages()` for every file page, a group, or a minimal API that returns `Page.Render`. Each endpoint it is put on carries the duration and tags as `CachedPageMetadata`. App code and tests read it from the [endpoint metadata](../reference/csharp-api.md#endpoint-metadata).

The order in the pipeline matters:

- `UseOutputCache()` goes after `UseNetjes()`. Before it, the output cache runs before routing, so no endpoint's policy applies, `CachePage` included. Netjes logs a warning that names the order.
- `UseOutputCache()` goes after `UseAuthentication()`, so the output cache sees who is signed in. ASP.NET Core's default policy neither serves nor stores a response for a signed-in user or a request with an `Authorization` header.

### In the Development environment

In the Development environment no page is output-cached, under `CachePage` or any other policy. Every request renders the page and nothing is stored. An output-cached page goes out `Cache-Control: no-store, private` unless it set its own header.

Code changes between any two requests there. Vite serves the sources, the sidecar imports them again, and hot reload swaps loaders. A stored page would keep serving markup and styles from before an edit, and React would fail to hydrate it with the new modules.

Everything else is as in production: the keys, the antiforgery token left out of a page the cache could store, and the warnings below. The app logs once, at Information, that pages are not output-cached there.

Endpoints that are not pages, images included, are cached as anywhere. The exception is an endpoint `CachePage` marks, such as the JSON endpoints of a group it is put on. The page rules apply to those, so they run on each request too. [ADR 0023](../decisions/0023-pages-are-not-output-cached-in-development.md) records the decision.

So `UseOutputCache()` stays in every environment. Cache data that is slow or costly to load, such as a remote API that bills per call, in the service that loads it with `IMemoryCache` or `HybridCache`. That also helps in production.

To see what the output cache stores, run the built app with `npx netjes build`, then `npx netjes start`. Or test it in a host in another environment with Netjes in development mode, as the [testing guide](testing.md#the-app-over-http) shows. The environment decides, not `Netjes:Mode`.

### What is stored

Outside the Development environment, the output cache stores a page's response when all of these hold:

- The request is a `GET` or `HEAD` without a signed-in user or an `Authorization` header.
- The status is 200 and the response sets no cookie.
- The document carries no CSP nonce. A stored nonce would be every visitor's, so Netjes logs a warning once per page. See [security](security.md#content-security-policy).
- The request is not in draft mode, not the page rendered for a failed form post, and not the client-rendered fallback.
- The query string is not one that the page's `CacheQueryKeys` leaves out, as [Query strings a page does not read](#query-strings-a-page-does-not-read) describes.
- The visitor did not leave before the response was sent.

Identical requests that arrive while a page renders wait for that render. They share the result only if the render stays eligible for caching.

If a visitor leaves while the loader runs or while the page streams a `Page.Defer` value, only their request ends. It ends without an error and nothing is stored. The waiting requests render for themselves. A loader and its deferred work stop early by watching `RequestAborted`.

A render that is not stored is one visitor's page. It gets the default `no-store, private`, as does every output-cached page in the Development environment. Netjes decides that when the response starts. A refusal the output cache makes later, such as for a body over its `MaximumBodySize`, leaves the response without `Cache-Control`. Stored responses carry no `Cache-Control` of their own.

### How entries are keyed

Each entry is keyed on these:

- The scheme, the host, and the path and query string exactly as sent, case included. Loaders get route and query values as sent, so `/s/Ab` and `/s/aB` are different pages when a loader compares the value exactly. Each query string is a page of its own: `?tag=a&tag=b` and `?tag=b&tag=a` are two entries.
- Whether the request is for a document or a client payload. For a payload, also which of the page's layouts the client already holds, because the payload then leaves their props out.
- The client build, the static social images with their alt text, and the generated social images. A deployment that changes only a share image or its caption gets fresh entries even when the JavaScript chunks are identical.

A request that Netjes redirects never reaches the output cache. For the page `app/about/page.tsx`, `/About` is redirected to `/about` while `RedirectLiteralCase` is on, which is the default. Under `TrailingSlash.Never`, a trailing slash is redirected too. A browser that sends those spellings gets no entry of its own.

Two request targets that browsers do not send are not redirected: one with `.` or `..` segments (`/./About`) and one in absolute form (`GET http://example.com/About`). They are answered, and the output cache stores their page under `/About`, as before. See [One URL per page](routing.md#one-url-per-page).

The cache's size limit counts response bodies, not keys. Every host and query string makes a new entry, unless the page's `CacheQueryKeys` leaves the query string out. In production, pin `AllowedHosts` to your host names and size the cache:

```csharp
builder.Services.AddOutputCache(options => options.SizeLimit = 200 * 1024 * 1024); // bytes; ASP.NET Core's default is 100 MB
```

#### Query strings a page does not read

Name the query keys a page reads with `.CacheQueryKeys(...)`. Requests with any other query string stay out of the output cache. Without `CacheQueryKeys`, every query string is an entry of its own. A link tagged `?utm_source=feed` stores another copy of the page, and so does a made-up `?a=1` or `?&&`.

```csharp
app.MapPageLoader("/blog", (int? page, PostStore posts) => Page.Props(posts.List(page ?? 1)))
    .CachePage(TimeSpan.FromMinutes(5))
    .CacheQueryKeys("page");

app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) => Page.Props(posts.Find(slug)))
    .CachePage(TimeSpan.FromMinutes(5))
    .CacheQueryKeys(); // reads no query key, so only the URL without a query string is cached
```

A request is cached when it has no query string, or when every segment of its query string has a name in the list. A segment is a part between `&`. Names are decoded as `Request.Query` decodes them, with `+` as a space and then percent-escapes. They are compared without regard to case. With `.CacheQueryKeys("page")`:

| Request | What happens |
|---|---|
| `/blog`, `/blog?page=2` | Cached, each as an entry of its own |
| `/blog?PAGE=2`, `/blog?p%61ge=2` | Cached, each as an entry of its own, apart from `?page=2`: the key is still the query string as sent |
| `/blog?page=2&page=3` | Passes the list, because every segment names `page`. The `int? page` above cannot take two values, so ASP.NET Core answers 400, which is not stored. With a loader that binds `page` as a string or an array, or not at all, the page renders and is cached as an entry of its own |
| `/blog?utm_source=feed`, `/blog?page=2&utm_source=feed` | Not cached: another key |
| `/blog?`, `/blog?&`, `/blog?page=2&`, `/blog?&page=2`, `/blog?page=2&&page=3` | Not cached: an empty segment, which `Request.Query` leaves out but which makes another query string |
| `/blog?=2` | Not cached: a segment without a name |

A request that the list leaves out:

- Runs the loaders and renders the page for itself. No stored entry answers it, the entry for `/blog` included. Nothing is stored for it, and it does not wait for another request's render.
- Goes out `Cache-Control: no-store, private` when the page renders. A `Cache-Control` the page sets itself is kept, as on any page the output cache does not store. A loader's redirect is not stored either and carries no `Cache-Control`, as on any page.
- Keeps its query string. The payload's URL is the URL as sent, so the address bar still shows `?utm_source=feed` and the page's scripts can read it. Nothing is redirected or removed.
- Keeps its antiforgery token under output caching other than `CachePage`, like any response the output cache will not store. On a visitor's first page it then sets the antiforgery cookie and goes out with ASP.NET Core's `no-cache, no-store` instead, as [What browsers keep by default](#what-browsers-keep-by-default) describes. Under `CachePage` it has no token, as always.
- Logs no cookie warning when it reads a cookie in a loader or in shared props, because no other visitor gets that render.

Three consequences:

- A page with many visits through tagged links renders once for each of those visits. Before, it rendered once per tagged URL. Cache data that is slow to load in the service that loads it.
- A key in the list still stores an entry for each value (`?page=1`, `?page=2`). It also stores one for each repetition (`?page=1&page=1`) where the loader takes it. `SizeLimit` bounds this.
- A key the page reads and the list leaves out, as a loader parameter or through `useSearchParams()`, still reaches the page. Those requests are not cached, and nothing warns about it.

`CacheQueryKeys` takes effect wherever the page rules apply:

- On a page under any output caching, conventions on `MapPages()` included.
- On an endpoint `CachePage` is put on, such as a minimal API that returns `Page.Render`. A JSON endpoint under `CachePage` follows the same rule for its entries and gets no `Cache-Control` from Netjes.

Elsewhere it does nothing and does not throw, because a route group can mix pages and APIs. An endpoint outside the page rules narrows its key with `SetVaryByQuery`, as [Keys and the query string](#keys-and-the-query-string) describes. `CacheQueryKeys` does not turn caching on. A page that nothing output-caches is unchanged, and in the Development environment no page is stored anyway.

Two more rules:

- Of two calls on one endpoint, the last decides.
- On a layout loader, it applies to each page below the layout, unless a later call replaces it there. The later call is the page's own or, for a page without a loader, one on `MapPages()`, whose conventions run after the layouts'.

[ADR 0047](../decisions/0047-cached-pages-name-the-query-keys-they-read.md) explains why it works this way.

### What a stored page leaves out

A response the output cache may store carries no antiforgery token, because the stored copy would hand one visitor's token to everyone it is served to. Pages under `CachePage` never carry one.

Before a server action call or a `<Form>` post, the client fetches a token from `/_netjes/antiforgery`. It fetches again after each action or navigation, because signing in or out changes the token. So forms on cached pages need JavaScript: without it the post has no token and is refused.

### Shared props and cookies

A stored entry is every visitor's, shared props included. Shared props and the loaders of cached pages must not depend on cookies or other per-visitor state. Shared props built from the signed-in user are fine, because signed-in users never get a cached page.

This loader is wrong on a cached page. The first visitor's theme reaches everyone:

```csharp
app.MapPageLoader("/pricing", (HttpContext http) => Page.Props(new { Theme = http.Request.Cookies["theme"] }))
    .CachePage(TimeSpan.FromMinutes(5));
```

As a backstop, Netjes logs a warning once per page when a render that the output cache will store reads `Request.Cookies`. The warning says the render was stored and will be served to every visitor. Draft mode's cookie does not count, and neither does a render in draft mode, which is never stored.

The render is still stored. Refusing it would turn caching off behind any middleware that reads a cookie on each request, such as cookie authentication, sessions or a cookie culture provider. Reads of the raw `Cookie` header are not seen. Read per-visitor values on the client, or leave the page uncached.

`UseAuthentication()` placed after `UseOutputCache()` also triggers the warning. In the Development environment, where nothing is stored, the warning says instead that outside Development the render is stored.

### Under any output caching

The keys and rules above hold however a page is output-cached, not only with `CachePage`:

- `.CacheOutput()` with no argument.
- `.CacheOutput("pages")`, a named policy.
- `.CacheOutput(...)` with a policy builder.
- An `[OutputCache]` attribute on the loader.
- Conventions on `MapPages()`.
- A base policy of the app, from `options.AddBasePolicy(...)`.

Two things differ from `CachePage`:

- Under the other forms, a response the output cache will not store keeps its antiforgery token. `CachePage` pages never carry one.
- An endpoint that is no page but renders one, such as a minimal API returning `Page.Render` or `Page.Redirect`, gets these keys only from `CachePage`. Under other output caching its pages are not stored, and Netjes logs a warning once per endpoint.

A policy's own keys still add to these. `SetVaryByQuery("page")` cannot narrow the key, because the query string as sent is part of it already. To keep other query strings from adding entries, name the keys the page reads with [`CacheQueryKeys`](#query-strings-a-page-does-not-read). That keeps those requests out of the cache instead of serving them a stored entry. [ADR 0016](../decisions/0016-page-cache-rules-under-any-output-caching.md) explains why the rules apply under every policy.

Do not combine `CachePage` and `.CacheOutput(...)` on one endpoint. ASP.NET Core applies the last output-cache policy of an endpoint, so a `.CacheOutput(...)` after `CachePage` replaces the policy `CachePage` set. The later policy then decides how long the page is kept and how its entries are tagged. Revalidating one of `CachePage`'s tags no longer evicts the page, but `RevalidatePath` still does. The rest of `CachePage` stays: the page carries no antiforgery token, and its `CachedPageMetadata` still holds the duration and tags `CachePage` was given, not those that apply.

## Endpoints that are not pages

An app maps minimal API endpoints next to its pages to return data or files, such as a JSON API, a text file like `llms.txt` or a webhook. Netjes adds no `Cache-Control` to their answers. Its page rules do not apply to their output-cache entries either: ASP.NET Core's own keys and rules decide. [ADR 0016](../decisions/0016-page-cache-rules-under-any-output-caching.md) says why the page rules stop at pages.

An endpoint that `CachePage` is put on, directly or through its route group, gets the page rules for its entries. An endpoint that renders a page with `Page.Render` is covered above.

| | A page | An endpoint that is not a page |
|---|---|---|
| `Cache-Control` | `no-store, private`, unless the page sets its own or the output cache stores the response | The handler's own; none when the handler sets none |
| The path in an entry's key | As sent | Compared without regard to case: all spellings share one entry |
| The query string in the key | The whole query string, as sent. `CacheQueryKeys` keeps requests with other keys, empty segments or segments without a name out of the cache | Every key varies the entry, unless the policy narrows it with `SetVaryByQuery` |
| `RevalidatePath` | Evicts the page | Does not evict it: evict by tag |
| The Development environment | Rendered on each request, never stored | Output-cached as anywhere |

### Headers

The header the handler sets goes out as set. When the handler sets none, Netjes adds none. That includes the 400 that minimal API binding answers for a value that does not bind, such as `take=x` for an `int?`.

`CachePage` does not change that. A JSON endpoint in a group it is put on gets the page rules for its cache entries, but no `Cache-Control` from Netjes, in the Development environment too. The default `no-store, private` belongs to pages.

Without a `Cache-Control`, a browser or a CDN applies its own defaults. Set one on every answer that may be kept, in the handler or in an endpoint filter:

```csharp
app.MapGet("/api/search", (string q, SearchIndex index, HttpContext http) =>
{
    http.Response.Headers.CacheControl = "public, max-age=300";
    return TypedResults.Ok(index.Search(q));
});
```

Output caching adds no `Cache-Control` either. It stores the response headers that are set before the body is written. It sends them again with every answer it serves, with an `Age` header added. A stored answer therefore goes out with the `Cache-Control` of the response it was stored from, or with none when that response had none.

The endpoints Netjes maps itself send these headers:

- `/_netjes/image` sends `public, max-age=` the image option `CacheDuration`, 7 days by default, and an `ETag`, with an image or a 304. Copies from registered sources send `public, max-age=0, must-revalidate`. Its error answers, such as the 400 for a width it does not allow, send none. See [images](images.md#the-image-endpoint).
- `MapSitemap` sends `public, max-age=` its `cacheFor`, an hour by default. It sends `no-store` on the 404 it answers under a base path that is too long. See [metadata](metadata.md#sitemap-and-robots).
- `MapRobotsTxt` and `MapLocaleRedirect` send none. See [locales](routing.md#locales).
- Server action answers and `/_netjes/antiforgery` send `no-store`, as [What browsers keep by default](#what-browsers-keep-by-default) says.

### Locales without a prefix

With `PrefixDefaultLocale = false` and `MapLocaleRedirect`, a URL without a locale such as `/about` answers each visitor by their locale. The answer is a 307 to another culture's URL, or the default locale's page.

Netjes decides that right after routing, inside `UseNetjes()`. With `UseOutputCache()` after `UseNetjes()`, as everywhere in these guides, a Dutch visitor still gets the 307 after an English visitor's page was stored.

The page rules key the entry for such a URL by the locale negotiated for the request. That is one of the supported cultures, never the raw `Accept-Language`. Both answers carry `Vary: Accept-Language`, and `Cookie` with `LocaleCookie`, for the caches in front of the app.

The entry's path is the visitor's, so `RevalidatePath("/about")` evicts it. `/en/about` only redirects and has no entry of its own. See [The default locale without a prefix](routing.md#the-default-locale-without-a-prefix).

### Keys and the query string

The output cache keys the entry of such an endpoint on the method, the scheme, the host, the path and the query string, by ASP.NET Core's rules. It leaves out the build and the other parts of a page's key. A page's entry is keyed on its path and query string as sent. Two things differ for the endpoint.

**The path is compared without regard to case**, route values included. `/llms.txt` and `/LLMS.TXT` share one entry. So do `/codes/Ab` and `/codes/aB` for `MapGet("/codes/{code}", ...)`. The handler answers whichever spelling arrives first. Every other spelling is served that answer until the entry expires or is evicted. A handler that answers two spellings differently, such as one that compares a route value exactly, runs only for the spelling that arrives first. There are two ways to change that.

A condition on the policy stores one spelling. This stores the answer for the path `/llms.txt` only. A request for `/LLMS.TXT` is neither served from the cache nor stored in it, so the handler answers each one:

```csharp
app.MapGet("/llms.txt", (DocsStore docs) => Results.Text(docs.AsText(), "text/plain; charset=utf-8"))
    .CacheOutput(p => p.With(context => context.HttpContext.Request.Path.Value == "/llms.txt"));
```

Or give each spelling an entry of its own. This applies to every endpoint the output cache handles, not to one:

```csharp
builder.Services.AddOutputCache(options => options.UseCaseSensitivePaths = true);
```

**Every query key varies the entry.** `?page=1`, `?page=2` and `?page=1&utm_source=feed` are three entries, and a visitor, a crawler or a link can make up more. The cache's size limit counts response bodies, not keys, as [How entries are keyed](#how-entries-are-keyed) says. Enough query strings fill it: a 400 KB text file takes about 100 MB, ASP.NET Core's default limit, once 256 query strings have stored it. While the cache is full, no new response is stored, a page's included, until older entries expire or are evicted.

`SetVaryByQuery` narrows the key:

- `p.SetVaryByQuery([])` keeps one entry whatever the query string says. The method needs an argument, so an empty array stands for no keys.
- `p.SetVaryByQuery("page")` varies the entry on the keys it lists and ignores the others, so `?page=1` and `?page=1&utm_source=feed` share one.

That is safe for an endpoint whose answer does not depend on the keys it leaves out and whose body does not repeat the URL. A page's payload repeats its URL, so a page's key cannot be narrowed this way, as [Under any output caching](#under-any-output-caching) says. A page names the keys it reads with [`CacheQueryKeys`](#query-strings-a-page-does-not-read) instead. On an endpoint that is no page, `CacheQueryKeys` does nothing unless `CachePage` is put on the endpoint too.

### What is stored, and how to evict it

ASP.NET Core's default policy decides what is stored. It stores the answer to a `GET` or `HEAD` request when all of these hold:

- The request has no `Authorization` header and no signed-in user. This is why `UseOutputCache()` goes after `UseAuthentication()`.
- The status is 200.
- The response sets no cookie.

Any other answer reaches the handler again on the next request.

`RevalidatePath` and `IPageCache.RevalidatePathAsync` evict by a tag that the page rules add to the entries of pages. They never evict the entry of an endpoint that is not a page. Give the policy a tag instead and evict that: `.Revalidate("docs")` on a server action's result, or `IPageCache.RevalidateTagAsync("docs")` from anywhere else. See [Revalidating](#revalidating).

This text file is stored once whatever the query string, for ten minutes, and evicted when the docs change:

```csharp
app.MapGet("/llms.txt", (DocsStore docs) => Results.Text(docs.AsText(), "text/plain; charset=utf-8"))
    .CacheOutput(p => p.SetVaryByQuery([]).Expire(TimeSpan.FromMinutes(10)).Tag("docs"));
```

### In the Development environment and in draft mode

In the Development environment these endpoints are output-cached as anywhere. Only pages, and the endpoints `CachePage` marks, render on each request there, as [In the Development environment](#in-the-development-environment) describes. A change to what a handler returns shows once its entry has expired or been evicted, or the app has restarted.

Draft mode bypasses them as it bypasses pages. While the draft cookie is on, nothing is served from the cache to that visitor, and nothing that answers the request is stored. The image endpoint is the one exception, as [Draft mode](#draft-mode) describes.

## Tags from loaders

`CachePage(duration, tags)` names tags that every stored response for the endpoint has. When a loader learns what the response depends on only after it reads the data, add tags at render time:

```csharp
app.MapPageLoader("/blog/[slug]", async (string slug, PostStore posts) =>
    await posts.FindAsync(slug) is { } post
        ? Page.Props(new PostProps(post)).WithCacheTags($"post:{post.Id}")
        : Page.NotFound())
    .CachePage(TimeSpan.FromMinutes(5), "posts");
```

Revalidating `post:42` evicts that post's entries and leaves the other entries tagged `posts`. Build the tag from the record you found, not from a raw route or query value.

An app service or a page package takes the scoped [`IPageCacheTags`](../reference/csharp-api.md#ipagecachetags) service and calls `tags.Add(...)` as it reads data. Its callers then do not repeat the tagging.

Page loaders and layout loaders tag the same response. So does code in the separate scopes of `Page.Defer(sp => ...)`. A client payload that reuses a layout has no data from that loader and gets none of its tags. `WithCacheTags` applies only to props results. To tag a redirect that can be cached as a 200 client-navigation payload, call `IPageCacheTags.Add` in the loader before returning the redirect.

An endpoint that is not a page, such as a file endpoint with `.CacheOutput()`, injects the same service. In Development it still adds tags, because it is still output-cached there. Pages and endpoints marked with `CachePage` bypass storage in Development and collect no tags. Without output caching the service exists, but `Add` does nothing.

Tags are case-sensitive. A render-time tag must be non-blank, at most 256 characters, and free of control characters. The `netjes-` prefix is reserved in every casing. Netjes skips a rejected tag with a warning and ignores duplicates.

An entry holds at most 64 tags. The count includes the path tag and all policy tags, also those added after the response runs. Netjes adds render-time tags until the entry reaches 64. Policy tags are kept even when the policy has already reached the limit. Render-time tags do not enable caching and are not sent to browsers or proxies.

A custom output-cache store needs no `IOutputCacheBufferStore`. For a store that implements only `IOutputCacheStore`, Netjes's adapter flushes the cached bytes to the destination pipe before it returns a hit.

## Revalidating

A server action evicts cached pages with `.Revalidate(tags)` or `.RevalidatePath(paths)` on its result. The client then loads the page on screen again:

```csharp
using Microsoft.AspNetCore.Mvc; // [FromForm]

app.MapAction("posts.publish", async ([FromForm] PublishPost input, PostStore posts) =>
{
    await posts.PublishAsync(input.Slug);
    return ServerAction.Ok().Revalidate("posts").RevalidatePath($"/blog/{input.Slug}");
});
```

- `Revalidate(tags)` evicts every entry tagged with one of these tags. It does not matter whether the tag came from the render, from `CachePage(duration, tags)` or from another output-cache policy.
- `RevalidatePath(paths)` evicts the entries of each path, documents and payloads, with any query string. The path is matched without regard to case or a trailing slash, and without the base path: `/blog/hello`, not `/docs/blog/hello` under `UsePathBase("/docs")`.

Outside actions, such as a webhook from your CMS or a background job, inject `IPageCache`:

```csharp
app.MapPost("/webhooks/cms", async (CmsEvent change, IPageCache cache) =>
{
    await cache.RevalidatePathAsync($"/blog/{change.Slug}");
    await cache.RevalidateTagAsync("posts");
    return Results.NoContent();
}).RequireAuthorization("cms");
```

Without output caching both do nothing. Evict after committing the change.

Before the output cache writes a response, Netjes checks the final tags for evictions since the render began. If a tag was evicted, the response still goes to its original caller. It is neither stored nor reused by requests waiting on that render, and those requests render for themselves. If the write has already started, eviction waits for it to finish before removing the entry.

With several instances, eviction reaches the others only through a store they share. See [deployment](deployment.md#several-instances). It never reaches a CDN. The check on renders in progress runs only on the instance that calls `IPageCache`.

## Draft mode

Draft mode lets an editor see unpublished content on pages that are otherwise cached, like Next.js's `draftMode()`. Turn it on from a protected endpoint and read it in loaders with `IDraftMode`:

```csharp
app.MapGet("/preview/on", (IDraftMode draft) =>
    {
        draft.Enable();
        return Results.LocalRedirect("/");
    })
    .RequireAuthorization("editors");

app.MapGet("/preview/off", (IDraftMode draft) =>
{
    draft.Disable();
    return Results.LocalRedirect("/");
});

app.MapPageLoader("/blog/[slug]", (string slug, IDraftMode draft, PostStore posts) =>
        posts.Find(slug, includeDrafts: draft.IsEnabled) is { } post ? Page.Props(new PostProps(post)) : Page.NotFound())
    .CachePage(TimeSpan.FromMinutes(5));
```

- `Enable()` sets a cookie signed with ASP.NET Core Data Protection. It lasts `NetjesOptions.DraftModeDuration`, one hour by default. It is `HttpOnly`, and outside Development `SameSite=None; Secure`, so a CMS on another site can show the preview in a frame. Allow that with `SecurityHeaders.DraftFrameAncestors`, which [security](security.md#security-headers) describes.
- While it is on, output caching is bypassed for that visitor under any policy, for [endpoints that are not pages](#endpoints-that-are-not-pages) as well. Nothing is looked up. Nothing that answers a draft request is stored, a redirect a loader returns included. Each draft request has a cache key of its own, so editors previewing a page at once do not wait for each other.
- Draft pages go out `Cache-Control: no-store, private`, without the headers that [CDNs and proxies](#cdns-and-proxies) read ahead of it. So does a redirect a page or layout loader returns while draft mode is on. Where a draft leads, such as an unpublished slug, is draft content too.
- In React, `useDraftMode()` returns `{ isEnabled }`, for a "Leave preview" banner.
- The image endpoint is the exception: an image is the same for editors and visitors, so editors share its cache.

## CDNs and proxies

Netjes sends no CDN headers. A stored page goes out without `Cache-Control`, so a CDN in front of the app keeps it only under rules you give the CDN. `Revalidate` and `RevalidatePath` evict the app's own output cache only.

Page responses carry `Vary: X-Netjes-Data, X-Netjes-Segments`. The same URL answers with a document or a client payload, and a payload depends on the layouts the client holds. A cache that keeps pages must key on both headers, or pass every request with `X-Netjes-Data` through to the app.

Some responses get `no-store` whatever the page set: draft pages and draft redirects, the client-rendered fallback, the page for a failed form post, action answers and antiforgery tokens. On those, Netjes also removes the headers a CDN or proxy reads ahead of `Cache-Control`, in any casing:

- `CDN-Cache-Control`, and any other header whose name ends in `-Cache-Control`, such as a CDN's own `Cloudflare-CDN-Cache-Control`.
- `Surrogate-Control`.
- `Edge-Control`.
- `X-Accel-Expires`.

A CDN that reads one of them would otherwise keep a draft, or go on serving the fallback, whatever `Cache-Control` says.

Netjes removes them when it renders the response. It removes them again as the response starts, after the `Response.OnStarting` callbacks of loaders, actions and middleware registered after `UseNetjes`. A callback of middleware ahead of `UseNetjes` runs after Netjes's, so what it adds still goes out. On every other response, the headers a page sets go out as they are. [ADR 0019](../decisions/0019-forced-no-store-removes-cdn-cache-headers.md) records the decision.

## Images

The `<Image>` endpoint, `/_netjes/image`, is output-cached whenever the app uses output caching, for signed-in visitors too. It sends `Cache-Control: public` and an `ETag`, as [Headers](#headers) describes. See [images](images.md).
