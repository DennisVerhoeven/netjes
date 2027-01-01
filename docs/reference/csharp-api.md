# C# API

The public API of the `Netjes` and `Netjes.Images.SkiaSharp` NuGet packages: every public type and extension method, with its signature and behaviour. Options are in the [options reference](options.md).

Extension methods live in the namespaces of the types they extend, which a web project already imports.

The types are in `Netjes`, `Netjes.Images`, `Netjes.Images.SkiaSharp`, `Netjes.Rendering` and `Netjes.Routing`. The package's build targets import `Netjes` into a project that references the package when implicit usings are on. A test project that references the app's project gets the types but not the targets, so add `<Using Include="Netjes" />` to it, as a new app's test project does.

The extension methods belong to these static classes. App code never names them:

| Class | Namespace | Methods |
|---|---|---|
| `NetjesServiceCollectionExtensions` | `Microsoft.Extensions.DependencyInjection` | `AddNetjes` on `IServiceCollection` and on `IHealthChecksBuilder` |
| `NetjesApplicationBuilderExtensions` | `Microsoft.AspNetCore.Builder` | `UseNetjes`, `MapNotFoundHandler` |
| `NetjesEndpointRouteBuilderExtensions` | `Microsoft.AspNetCore.Builder` | `MapPages`, `MapPageLoader`, `MapLayoutLoader`, `MapPageAction`, `MapMetadataImageLoader`, `MapPagePackage`, `MapAction`, `CachePage`, `CacheQueryKeys`, `AvailableOffline` |
| `StaticExportEndpointConventionBuilderExtensions` | `Microsoft.AspNetCore.Builder` | `StaticParams`, `ExcludeFromExport`, `IncludeInExport` |
| `NetjesLocalizationServiceCollectionExtensions` | `Microsoft.Extensions.DependencyInjection` | `AddNetjesLocalization` |
| `NetjesLocalizationApplicationBuilderExtensions` | `Microsoft.AspNetCore.Builder` | `UseNetjesLocalization`, `MapLocaleRedirect` |
| `NetjesHostExtensions` | `Microsoft.Extensions.Hosting` | `GetNetjesCommand` |
| `NetjesHttpContextExtensions` | `Microsoft.AspNetCore.Http` | `GetCspNonce` |
| `SitemapEndpointRouteBuilderExtensions` | `Netjes` | `MapSitemap`, `MapRobotsTxt`, `ExcludeFromSitemap` |
| `ImageSourceServiceCollectionExtensions` | `Microsoft.Extensions.DependencyInjection` | `AddNetjesImageSource` |
| `SkiaImagesServiceCollectionExtensions` | `Microsoft.Extensions.DependencyInjection` (package `Netjes.Images.SkiaSharp`) | `AddNetjesSkiaImages` |

## Setting up

### AddNetjes

```csharp
public static IServiceCollection AddNetjes(this IServiceCollection services, Action<NetjesOptions>? configure = null)
```

Pair it with `UseNetjes()` and `MapPages()`. It registers:

- The options, bound from the `Netjes` configuration section and then `configure`. They are validated when first read and as the host starts: a `NoReloadCookies` entry that is neither a cookie name nor a prefix ending in `*` throws `OptionsValidationException`, naming it.
- Antiforgery, the sidecar pool, the renderer, type generation, the route warnings, the export command, draft mode, the image endpoint's services and the output-cache rules for pages.

### UseNetjes

```csharp
public static IApplicationBuilder UseNetjes(this IApplicationBuilder app)
```

Call it before authentication and before `UseOutputCache()`. It adds:

- **Static files.** In development, `public/` and the [metadata files](../guides/metadata.md#icons-and-the-manifest) at the root of `app/`, by their names only. In production, the client build, with `immutable` caching for the hashed files in `/assets`. Vite's `.vite/` folder is never served.
- **Routing**, and the middleware that renders the nearest `error.tsx` for exceptions and empty error responses of pages.
- **`X-Netjes-Now`**, the server's clock, on every client payload.
- **`X-Content-Type-Options: nosniff`** on every response that passes through it, unless the response has the header when it starts or `Netjes:SecurityHeaders:Enabled` is false. See [security](../guides/security.md#security-headers).
- **Streaming headers.** Every `text/event-stream` response that passes through it, whoever writes it, gets `no-transform` in its `Cache-Control`. It also gets `X-Accel-Buffering: no`, unless it has a value of its own. See [Streamed responses through proxies](../guides/deployment.md#streamed-responses-through-proxies).
- **Literal-case redirects.** After routing, a `GET` or `HEAD` for a page in another case of the literal segments its file names gets a 308 to the file's spelling. A client navigation gets a redirect payload. `/robots.txt` and `/sitemap.xml`, as `MapRobotsTxt` and `MapSitemap` serve them, redirect the same way. `RedirectLiteralCase` (on by default) controls this.
- **Trailing-slash redirects.** When `TrailingSlash` is `Never`, a URL with a trailing slash gets the same 308, whether or not `RedirectLiteralCase` is on. See [One URL per page](../guides/routing.md#one-url-per-page).

So `UseOutputCache()` never stores a spelling these settings redirect.

A server action that fails without JavaScript renders its form's page by running the pipeline again from `UseNetjes()`, so middleware registered before it does not run for that render.

It stops the app in these cases:

- In production, the client build's manifest is missing. It throws, saying what to run. An app that does not catch the exception logs one line and exits with code 1.
- The app has Next.js pages router files in `pages/`. The message names the `app/` file to move each one to.
- The app has API routes in `pages/api/`. The message tells you to map them as minimal API endpoints. See [Routing](../guides/routing.md#what-is-not-there).

### MapNotFoundHandler

```csharp
public static IApplicationBuilder MapNotFoundHandler(
    this IApplicationBuilder app, Func<HttpContext, ValueTask<NotFoundResponse?>> handler)

public sealed class NotFoundResponse
{
    public static NotFoundResponse Redirect(
        string location, int statusCode = StatusCodes.Status302Found, bool allowCaching = false);
    public static NotFoundResponse Gone(bool allowCaching = false);
}
```

Register it on the builder `UseNetjes()` is on.

For a `GET` or `HEAD`, handlers run in registration order:

- at a Netjes not-found endpoint;
- at the end of the pipeline, when no endpoint matched;
- after a page loader returns `Page.NotFound()` and endpoint filters leave it not-found.

A handler gets the current `HttpContext`, with the visitor's path, query and the app's base path. Use `RequestServices` for scoped services and `RequestAborted` for cancellation. Return `null` to pass.

`Redirect` accepts a trusted root-relative path or an explicit absolute HTTP(S) URL without credentials. The status is 301, 302 or 308. Netjes prepends the escaped base path to a root-relative path unless it already includes it. `Gone` sends an empty 410 that status-code pages do not rewrite. Neither answer is cached by default, and `allowCaching: true` lets the app's cache rules apply.

From a redirect's destination, Netjes follows the chain of its own same-origin spelling and locale redirects, for every supported locale and the default without a cookie. If any chain could return to the same address or reach eight hops, the answer counts as a pass. Case and escapes in route values still tell destinations apart. See [Error handling](../error-handling.md).

### MapPages

```csharp
public static IEndpointConventionBuilder MapPages(this IEndpointRouteBuilder endpoints)
```

Maps every page file that has no `MapPageLoader`. Mount page packages before it. It also maps:

- A lowest-priority fallback that renders the not-found page. Below a page package's mount, [the mount's](#mappagepackage).
- The image endpoint `/_netjes/image` (`GET` and `HEAD`).
- The antiforgery token endpoint `/_netjes/antiforgery` (`GET`).
- With `CollectWebVitals`, the vitals endpoint `/_netjes/vitals`.

Conventions on the result, such as `RequireAuthorization()` or `CachePage(...)`, apply to all the file pages, those of mounted [page packages](#page-packages) too, after their mount's. The fallback gets none of them, so they never challenge an unknown URL:

- A fallback policy still covers the fallback, as every endpoint without authorization metadata.
- Below a page package's mount, [`ConfigureNotFound`](#pagepackagebuilder) gives the unknown URLs an endpoint with conventions of their own.
- The authorization still guards the layout loaders around the not-found page and around the 401 and 403 pages. A refused visitor gets the page without any layout loader running. See [ADR 0053](../decisions/0053-an-unknown-url-stays-a-404-and-runs-only-the-layout-loaders-the-visitor-may-see.md) and [ADR 0054](../decisions/0054-layout-loaders-around-404-and-error-pages-are-judged-as-the-middleware-judges-their-pages.md).

`MapPages` reads the routes as the app starts. Files in `app/` that break the file conventions stop the app, and so does an app page with the same shape as a mounted package's page. See [Route errors](#route-errors).

### AddNetjes (health checks)

```csharp
public static IHealthChecksBuilder AddNetjes(this IHealthChecksBuilder builder)
```

Adds a health check named `netjes` for the Node processes. It is Healthy when all processes are ready, Degraded while some restart, and Unhealthy when none is ready. A process counts as restarting from the moment it is taken out: when it exits, and in production also when it stops answering. See [deployment](../guides/deployment.md#health-checks).

### GetNetjesCommand

```csharp
public static string? GetNetjesCommand(this IHost host)
```

Returns the `netjes` CLI command this run is for (`generate`, `routes` or `export`), or `null` for an ordinary run. `generate` and `routes` answer no requests, so skip the startup work they do not need:

```csharp
if (app.GetNetjesCommand() is null) await SeedAsync(app.Services);
```

`export` requests every page and each endpoint marked `.IncludeInExport()`, so keep the startup work they need.

## Pages and loaders

### AnswerInParts

```csharp
public static RouteHandlerBuilder AnswerInParts(this RouteHandlerBuilder builder)
```

Chain on `MapPageLoader` to allow a GET with `X-Netjes-Data` and `X-Netjes-Parts: 1` to stream layouts before the page. Requires `InstantLoading` and at least one layout loader to run. Output-cached pages stay whole. See [Sending layouts first](../guides/data-loading.md#sending-layouts-first) for header restrictions and retries.

### MapPageLoader

```csharp
public static RouteHandlerBuilder MapPageLoader(this IEndpointRouteBuilder endpoints, string pattern, Delegate loader)
```

Maps the C# loader of a page, in place of a server component or `getServerSideProps`. `pattern` is the page's URL in file syntax. A pattern that matches no page file throws, naming the file it expected and the pages there are.

```csharp
app.MapPageLoader("/guestbook", (GuestbookStore store) => Page.Props(new GuestbookProps(store.Recent())));
```

The endpoint answers `GET` and `HEAD` at the page's URL. In a route group such as `app.MapGroup("/{tenant}")`, it sits below the group's prefix and binds the group's route parameters.

The delegate binds like a minimal API `GET` handler: route values, the query string, services, `HttpContext`, `ClaimsPrincipal` and `CancellationToken`, with no request body. See [binding](../guides/data-loading.md#binding). It returns a `PageResult` or `PageResult<T>`, whose type names the props type for the generated TypeScript.

`MapPageLoader` throws, naming the page, the parameter and the fixes, for a parameter that:

- minimal APIs cannot bind, such as a complex type that is not a registered service and has no `[AsParameters]`;
- reads the request body (`[FromBody]`, `[FromForm]`, `IFormFile`, `IFormFileCollection`, `IFormCollection`), which a navigation does not have;
- is an `IEnumerable<int>`, which minimal APIs would take from services, not from the query string as they do for `int[]`;
- is a type that adds accepts metadata (`IAcceptsMetadata`) for itself. Routing would then match the page only for requests with that Content-Type, and no navigation would reach it.

The result is a `RouteHandlerBuilder`, so `RequireAuthorization()`, `CachePage()`, `CacheOutput()`, filters and metadata work as on any endpoint, except `.Accepts<T>()`. Conventions of the layout loaders above the page apply too, including those of a page package's layout mounted after the call.

On the `PagePackageBuilder` of a [page package's mount](#pagepackagebuilder):

- `pattern` is the page's URL below the mount: `/articles/[slug]`, and `/` for the mount's own page.
- The page is one of the package's, or an app page that replaces one with `Override`.
- The endpoint answers at the page's URL where the package is mounted, such as `/help/articles/[slug]`. It gets the mount's conventions before its own. It binds the mount's route values as well, such as `tenant` under `/[tenant]/help`.
- It throws, naming the mount, when called on the app for a package's page or one an override replaced, and when called on a mount for an app page or a page of a package mounted inside it.
- It throws on a `MapGroup` made from a mount, since it would map at the wrong URL.

### MapLayoutLoader

```csharp
public static LayoutLoaderBuilder MapLayoutLoader(this IEndpointRouteBuilder endpoints, string segment, Delegate loader)
```

Maps the C# loader of a `layout.tsx`. Its props reach the layout next to `children` and `params`.

`segment` is the layout's URL, such as `/dashboard` or `/[team]`, or its folder, such as `app/(shop)`, when route groups share a URL. It throws when no layout or several match, and when a layout gets a second loader.

The loader binds like a minimal API `GET` handler, from the route values of the layout's own URL, the query string and services, with no inferred body. See [what a layout loader binds](../guides/data-loading.md#what-a-layout-loader-binds). It throws, naming the layout, for a parameter it cannot bind:

- a `[FromRoute]` naming a route value outside the layout's URL;
- a complex type that is not a registered service and does not bind itself;
- a parameter that reads the request body (`[FromBody]`, `[FromForm]`, `IFormFile`, `IFormFileCollection`, `IFormCollection`);
- an `IEnumerable<int>`, which minimal APIs would take from services.

The loader runs before the page renders, outermost layout first. Client navigations skip it while its route values and the user stay the same. `NotFound`, `Forbidden` and `Unauthorized` render the boundary above the layout. `Redirect` redirects the page.

Conventions on the result, such as `RequireAuthorization()`, apply to every page below the layout. Put access checks on route values deeper than the layout's URL in the page's loader.

On a page package's mount:

- `segment` is the layout's folder in the package, its pages folder first, such as `app` or `app/(center)`. It can also be the layout's URL below the mount, such as `/`.
- The layout is one of the package's, in the merged folder, such as `app/help/(center)`. The result's conventions apply to every page below that folder, including the app's own pages, such as `app/help/(center)/shortcuts/page.tsx`. The mount's own conventions do not reach it.
- It throws, naming the mount, when called on the app for a package's layout or on a mount for an app layout.

### LayoutLoaderBuilder

```csharp
public sealed class LayoutLoaderBuilder : IEndpointConventionBuilder
{
    public void Add(Action<EndpointBuilder> convention);
    public void Finally(Action<EndpointBuilder> finallyConvention);
}
```

What `MapLayoutLoader` returns. Each convention applies to the layout loader and every page endpoint below it, so `RequireAuthorization()` protects the whole section before any loader runs.

Some pages render in the layout for a user no page endpoint has let in:

- the 404 for an unknown URL;
- the status and error pages of the fallback and of a server action;
- a minimal API's `Page.NotFound()` or `Page.Forbidden()`;
- a page's 401 and 403 pages, and its status and error pages from before its authorization ran.

For these pages Netjes authorizes the loader before it runs, as for the pages in the layout's folder. This covers file pages and pages with a loader, which carry none of `MapPages()`'s conventions. A refused user gets that page inside the layouts above, with the same status.

### MapPageAction

```csharp
public static RouteHandlerBuilder MapPageAction(this IEndpointRouteBuilder endpoints, string pattern, Delegate action)
```

Maps a `POST` handler at a page's URL, for a `<Form method="post">` on that page, with or without JavaScript. Bind fields with `[FromForm]`. Return `Page.Redirect(...)` after a change, or `Page.Props(...)` with errors in the props to render the page again, often `.WithStatus(422)`.

- **Validation.** Before the delegate runs, Netjes checks the `DataAnnotations` of its inputs, then `IValidatableObject`, as for `MapAction`, with or without `AddValidation()`. A failure renders the page again from its loader with status 422. The page reads the errors and the declared fields' values with `usePageActionState()`. See [validation in page actions](../guides/actions-and-forms.md#validation-in-page-actions). An unreadable attribute throws.
- **Binding.** A `[FromForm]` input is never `null` unless the parameter is declared nullable. A post with none of its fields gets an empty input, checked like any other. `MapPageAction` throws, naming the page, for a delegate minimal APIs cannot bind (such as one with two inferred bodies). It also throws for a `[FromForm]` input that form binding never builds: one with several public constructors or none, or an abstract or interface type.
- **Antiforgery.** The action requires a valid antiforgery token, also when it binds no form fields, and a same-origin request. Put `app.UseAntiforgery()` in the pipeline. `.DisableAntiforgery()` turns off both checks, for a form another site posts back.
- **Size.** The server's request size limit applies, not `ActionBodySizeLimit`.
- **Cookies.** A post from the client router whose response sets or deletes a cookie is marked `X-Netjes-Cookies: changed`. The marker is left off when the only cookies are the antiforgery cookie and those `NoReloadCookies` names or covers by a prefix.

See [actions and forms](../guides/actions-and-forms.md#page-actions). On a page package's mount, and for a package's page on the app, `MapPageAction` follows `MapPageLoader`'s rules.

### Page

```csharp
public static class Page
{
    public static PageResult<TProps> Props<TProps>(TProps props);
    public static PageResult<NoProps> Props();
    public static PageResult Render(string pattern, object? props = null);
    public static PageResult NotFound();
    public static PageResult Forbidden();
    public static PageResult Unauthorized();
    public static PageResult Redirect(string location, bool permanent = false);
    public static PageResult LocalRedirect(string location, bool permanent = false);
    public static bool IsLocalUrl(string? url);
    public static Deferred<T> Defer<T>(Task<T> task);
    public static Deferred<T> Defer<T>(Func<IServiceProvider, Task<T>> load);
    public static Task RedirectToSignIn(HttpContext context, string path, string returnUrlParameter = "returnUrl");
    public static ValueTask TooManyRequests(OnRejectedContext context, string? message = null);
}
```

| Member | What it does |
|---|---|
| `Props(props)` | Renders the endpoint's page with these props. The result is typed by them, so the return type names the props for the generated TypeScript and for tests (`result.Props`). Throws outside endpoints mapped with `MapPageLoader` or `MapPageAction`. |
| `Props()` | The same without props (`{}`). |
| `Render(pattern, props)` | Renders the page for `pattern` (`/blog/[slug]`) from any endpoint, such as a minimal API. The page's layout loaders run under that endpoint's authorization, not the page's. Give the endpoint the authorization the page has ([Security](../guides/security.md#layout-loaders-around-404-and-error-pages)). |
| `NotFound()` | Renders the nearest `not-found.tsx` inside the layouts above it, else the root not-found page, with status 404. An app page whose folders do not reach a page package's mount, but whose URL is below it (a catch-all), renders the mount's not-found page, unless the page's own is at the mount's URL or below it ([MapPagePackage](#mappagepackage)). |
| `Forbidden()` | Renders the nearest `forbidden.tsx`, else the error page, with status 403. |
| `Unauthorized()` | Renders the nearest `unauthorized.tsx`, else the error page, with status 401. |
| `Redirect(location, permanent)` | Redirects with 307 (308 when `permanent`) for `GET` and `HEAD`, and 303 after a `POST`. The client router follows it without a full page load, and loads a URL of the app that no page answers, such as a file, as a document, once. `location` is a relative or `http`/`https` URL. Any other scheme throws, and so does a `%` before the first `:` or `/`. |
| `LocalRedirect(location, permanent)` | Like `Redirect`, but throws unless `location` is a path on this site. Use it for URLs that come from the request, such as a `returnUrl`. |
| `IsLocalUrl(url)` | Returns whether `url` is a path on this site by ASP.NET Core's rules (`/path`, not `//host` or `/\host`), after dropping what browsers drop. Check a `returnUrl` with it and fall back instead of throwing. |
| `Defer(task)` | A prop that is still being computed. The page renders without waiting, and the task's result streams to it when it completes. Read it with `use()` inside a Suspense boundary. |
| `Defer(load)` | The same, with the work started once the page's payload is written, in a DI scope of its own. Use it for work that needs scoped services such as a `DbContext`. |
| `RedirectToSignIn(context, path, returnUrlParameter)` | Sends a challenged visitor to the sign-in page at `path`. Details below. |
| `TooManyRequests(context, message)` | Answers a refused post with status 429. Details below. |

See [rendering and streaming](../guides/rendering-and-streaming.md#slow-data-with-pagedefer) for `Defer`.

**`RedirectToSignIn`.** Call it from an authentication event, such as cookie authentication's `OnRedirectToLogin`. `path` is a path on this site without the base path, with or without a query. The visitor arrives there with the request's path and query as `returnUrl` (or `returnUrlParameter`). The answer depends on the request:

- A document gets a redirect: 307, or 303 after a form post.
- A client navigation gets a redirect payload the router follows.
- A call to a server action, or any other request below `/_netjes`, gets an empty 401. Netjes answers that with a failure (a `ServerActionError` in the browser) or the 401 page.

The URL to come back to has no base path and is encoded as the browser sent it. It is left out when it is not a local URL. The answer carries `Cache-Control: no-store, private`, so the output cache skips it. A `path` that is not a local URL throws `ArgumentException`. See [Sending a visitor to sign in](../guides/security.md#sending-a-visitor-to-sign-in).

**`TooManyRequests`.** Set it as the rate limiter's `OnRejected`, or as a policy's. It answers with status 429, `Retry-After` from the lease and `Cache-Control: no-store`, then:

- A page action's post gets its page again from its loader, with and without JavaScript. `usePageActionState()` reports status 429 with `message` (default "Too many requests. Try again later.") under `""` and under the fields the action declares. It never reports a secret.
- A server action's form posted without JavaScript gets the page it was posted from again, for `useAction`.
- A script's call to a server action gets a failure with status 429 and the message.

A post is handed back only when it passes the action's origin and antiforgery checks. Any other request gets an empty 429, which Netjes answers with the error page or a failure. See [Rate limits](../guides/actions-and-forms.md#rate-limits).

### PageResult

```csharp
public sealed class PageResult : IResult
{
    public PageResult WithStatus(int statusCode);
    public PageResult WithMetadata(PageMetadata metadata);
    public PageResult WithCacheTags(params string[] tags);
    public PageResult WithQuery(IReadOnlyList<object?> queryKey, object? data);
    public Task ExecuteAsync(HttpContext httpContext);
}
```

What the untyped `Page` methods return.

```csharp
return Page.Props(new PostProps(post))
    .WithMetadata(new PageMetadata { Title = post.Title })
    .WithCacheTags($"post:{post.Id}")
    .WithQuery(["post", post.Id], post);
```

- `WithStatus(statusCode)` renders with another status, such as 422 when a page action shows the form again with errors.
- `WithMetadata(metadata)` sets the title, description, Open Graph and other head tags from C#, like `generateMetadata`. It merges over the metadata the page and layout files export, and layout title templates still apply. See [metadata](../guides/metadata.md).
- `WithCacheTags(tags)` adds tags to the output-cache entry of a props result, such as `Page.Props(...)` in a page or layout loader or `Page.Render(...)` in an endpoint. Calls accumulate and combine with `WithMetadata`, `WithQuery` and `WithStatus`. Redirects and other non-props results ignore the tags.
- To tag a cacheable redirect, inject [`IPageCacheTags`](#ipagecachetags) in the loader and call `Add` before returning the redirect. A client-navigation redirect is cacheable as a 200 payload.
- `WithQuery(queryKey, data)` seeds the page's TanStack Query cache. `useQuery` with that key renders `data` on the server and on the first browser render, without fetching. Once the data is stale (`staleTime`, one minute by default), the query fetches again. Data the browser fetched more recently is kept. An empty key throws. Chain calls to seed several queries.

### PageResult&lt;TProps&gt;

```csharp
public sealed class PageResult<TProps> : IResult
{
    public TProps? Props { get; }
    public PageResult<TProps> WithStatus(int statusCode);
    public PageResult<TProps> WithQuery(IReadOnlyList<object?> queryKey, object? data);
    public PageResult<TProps> WithMetadata(PageMetadata metadata);
    public PageResult<TProps> WithCacheTags(params string[] tags);
    public Task ExecuteAsync(HttpContext httpContext);
    public static implicit operator PageResult<TProps>(PageResult result);
}
```

What `Page.Props(props)` returns. Every untyped result converts to it. One loader can therefore return the page, `NotFound()` or `Redirect(...)`, and its inferred return type stays `PageResult<TProps>`. `Props` holds the props when the result renders the page. It is `null` for a redirect, not-found or status result.

### NoProps

```csharp
public sealed record NoProps;
```

The props type of `Page.Props()`, serialized as `{}`.

### Deferred&lt;T&gt;

```csharp
public sealed class Deferred<T>;
```

The type of a `Page.Defer` prop. Declare props with it, for example `Deferred<IReadOnlyList<Comment>> Comments`. The generated TypeScript types it as a `deferred()` schema. It serializes as a placeholder, and only inside page and layout props.

### Href

```csharp
[JsonConverter(typeof(HrefJsonConverter))]
public sealed class Href : IEquatable<Href>
{
    public Href(string url);
    public string Value { get; }
    public static bool TryCreate(string? url, out Href? href);
    public bool Equals(Href? other);
    public override string ToString();
    public static bool operator ==(Href? left, Href? right);
    public static bool operator !=(Href? left, Href? right);
    public static implicit operator string?(Href? href);
}

public sealed class HrefJsonConverter : JsonConverter<Href>;
```

A link in props, to one of the app's pages or to another site:

- A root-relative URL without the base path: `/blog/hello`, `/docs/guides/caching#keys`.
- A query or a fragment of the page on screen: `?page=2`, `#top`.
- An `http:`, `https:`, `mailto:` or `tel:` URL.

```csharp
public sealed record PostProps(string Title, Href Next);

new PostProps(post.Title, new Href($"/blog/{Uri.EscapeDataString(next.Slug)}"));
```

The generated TypeScript types a property of this type as the `Href` schema. The schema checks the value against the app's pages where the props are parsed. A component passes it to `<Link>` without `Href.parse` or a cast. See [Links from C#](../guides/data-loading.md#links-from-c). Other shapes:

| C# type | Generated |
|---|---|
| `Href?` | `Href.nullable()` |
| A list of `Href` | `z.array(Href)` |
| A dictionary of `Href` | `z.record(z.string(), Href)` |
| `Deferred<Href>` | `deferred(Href)` |

- `new Href(url)` throws `ArgumentNullException` for `null`. It throws `ArgumentException` for a URL that:
  - starts with none of `/`, `?`, `#`, `http:`, `https:`, `mailto:` and `tel:` (the schemes in any case);
  - starts with `//` or `/\`, which browsers read as another host;
  - holds an ASCII control character, such as a tab or a newline, which browsers drop (`/\t/evil.example` goes to `evil.example`);
  - starts or ends with a space.
- `TryCreate` checks the same. Where the constructor would throw, it returns `false` and sets `href` to `null`.
- C# checks the shape of the URL, not whether it is a page. `/llms.txt` and a URL that already has the base path are valid here.
- Where the props are parsed, on the server and in the browser, a root-relative `Href` that no page serves fails the parse. The message is `Invalid props: …`, or `Invalid layout props: …` and `Invalid shared props: …` for those props. The error goes to the nearest error boundary.
- A server render answers that failure with status 500 only when the component that parses is outside every Suspense boundary. Under one, such as a `loading.tsx`, the document goes out with the loader's status and that boundary's fallback. The error page shows once the parse fails in the browser.
- Make an `Href` only of a URL the code knows to be a page. A link to an endpoint or a file stays a `string`.
- An `Href` has no base path. The client router adds the app's, as it does for every root-relative link. `LinkGenerator`'s overloads that take an `HttpContext` add the request's base path, so pass them `pathBase: PathString.Empty` for a URL that goes into an `Href`.
- JSON holds it as a plain string, in props and in any other JSON written with the app's options. The type names its converter, `HrefJsonConverter`. It is public so that an app's System.Text.Json source-generated context (`JsonSerializerContext`) can create it too.
- Reading a string without the shape, or a number, an object or an array, throws `JsonException`. `null` reads as `null`. A minimal API answers a JSON request body that holds one with 400.
- Minimal APIs bind no query value, route value or header to it: it has no conversion from `string`, no `TryParse` and no `BindAsync`.
- `[AsParameters]` refuses the type too, because the constructor's parameter, `url`, matches no property. A loader parameter of type `Href`, with or without `[AsParameters]`, stops the app at startup.
- Form binding builds an `Href` from a field named after the constructor's parameter, `next.url` for a property `Next`. It checks the shape only, so any `https:` URL fills it. It never binds from the field of the property's own name (`next`): that leaves an `init` property `null` and fails a positional record's post with 400.
- Keep `Href` out of `[FromForm]` inputs and take a `string`. A URL from the request, such as a `returnUrl`, also stays a `string`. Check it with `Page.IsLocalUrl` and redirect with `Page.LocalRedirect`.
- Two values are equal when their URLs are the same, character by character. `Value` and `ToString()` return the URL, and an `Href` converts to `string` wherever one is expected.

`Href` is in the `Netjes` namespace, which apps with implicit usings import everywhere. A file that also imports another namespace with a type named `Href` gets CS0104. Qualify one of the two, or give one an alias: `using SiteHref = MyCms.Href;`.

## Page packages

A page package is a NuGet package and an npm package of one version. Together they bring pages, layouts and boundaries, which an app mounts at a prefix. List the npm half in `netjes({ packages })` in `vite.config.ts`, as the [Vite plugin](vite-plugin.md#page-packages) describes. The C# half is a `PagePackage` and an extension that mounts it.

### MapPagePackage

```csharp
public static PagePackageBuilder MapPagePackage(this IEndpointRouteBuilder endpoints, PagePackage package, string prefix)
public static PagePackageBuilder MapPagePackage(this IEndpointRouteBuilder endpoints, PagePackage package, string prefix,
    PagePackagePlacement placement)
```

Mounts the package's pages folder at `prefix`, in folder syntax: `/help`, `/(marketing)/help`, `/support/(desk)/help`, `/[tenant]/help` or `/`.

- A prefix has literal URL segments, `[name]` values and `(group)` route groups. A catch-all, an `@slot`, a `_private` folder, an intercepting folder, `.`, `..`, `%`, `\` and an empty segment throw `ArgumentException`.
- The package's files merge into the app's route table by folder, under the prefix's folders. Its `layout.tsx` at the mount wraps the app's own pages in that folder too. Its route group `(center)` wraps the app's pages in `app/help/(center)/`. The URLs leave out the groups, as for the app's own folders.
- Each of its files has an id made of its npm name, its pages folder and its path there, such as `@netjes-examples/help-center/app/contact/page.tsx`. The payload's `page`, errors, `netjes routes` and telemetry use that id.

In development and in the `generate` and `routes` commands, Netjes finds the package in `node_modules` of the app or a folder above it, with a workspace link resolved. A file added to it is routed without a restart. In production the package comes from the client build's record, `dist/client/.vite/netjes.json`, which names each file's chunk in the manifest. The record is published with the manifest and, like it, never served or exported.

These stop the app in one line (`NetjesStartupException`):

- `'@netjes-examples/help-center' is mounted but not installed: npm install @netjes-examples/help-center@1.2.0`. The version is the C# half's.
- `'@netjes-examples/help-center' is mounted but not in the client build: add it to netjes({ packages }) in vite.config.ts and build again`.
- A package the Vite plugin refuses too:
  - a `package.json` that is not JSON, or has no `netjes` field or no `peerDependencies.netjes`;
  - a `pages`, `sources` or `css` that leaves the package (`..`, a leading `/`, a drive letter or `\`);
  - no pages folder (`app`, unless `pages` names another).
- A file in the record without a chunk in the manifest.
- The two halves are two versions: `@netjes-examples/help-center is 1.2.0 on npm and Netjes.Examples.HelpCenter is 1.1.0 on NuGet: install one version of both`. The `nuget` in the npm half's `netjes` field names the NuGet half, or else its assembly does.
- The npm half's `peerDependencies.netjes` leaves out the running Netjes: `@netjes-examples/help-center 1.2.0 supports Netjes ^0.0.4; this app runs Netjes 0.0.5`. The comparison ignores the `+` suffix of the running version.
- Ranges are read as npm and the Vite plugin read them. `^0.0.4` holds 0.0.4 alone. A prerelease is in a range only when the range names a prerelease of that version. A range that is none holds no version.

The checks run in that order, before the package's files are scanned. An app run as its own program (`dotnet run`, the netjes CLI) logs the line as one critical entry and exits with code 1, as for a missing build. A test host's start throws it.

`MapPagePackage` also throws for these:

- A file the conventions refuse, such as a `global-error` or a `route.ts`.
- A conflict with another package, or between two packages' layouts in one folder. See [Route errors](#route-errors).

With a [`PagePackagePlacement`](#pagepackageplacement), some of the package's pages go under a second prefix. Each page is at one of the two. A layout or boundary is under each prefix that has a page in or below its folder, and at the outer one alone when one prefix is inside the other and the folder is around all the pages there.

- Two prefixes with one URL throw `ArgumentException`.
- A page of the outer prefix can be inside the inner one, in the package's files of its own folders. Two of the package's pages at one address throw `RouteConflictException`, which names both prefixes.

An app page of the same shape as one of the package's pages is held until `MapPages()`, which throws it. `MapPageLoader` and `MapLayoutLoader` throw for that page's URL too. Call `MapPagePackage` on the app, before `MapPages()` and once per package. Inside a `MapGroup`, after `MapPages()`, or for a package mounted already, it throws `InvalidOperationException`.

An unknown URL below the mount renders the not-found of the mount's folder, inside the layouts there, with status 404. That is the package's own `not-found.tsx` inside its layout and the app's layouts above the mount, or else the nearest not-found above. A mount with a placement does this once it has [`ConfigureNotFound`](#pagepackagebuilder), below both prefixes. Until then the app's `not-found.tsx` renders.

- `Page.NotFound()` from an app page whose folders do not reach the mount, such as `app/[[...slug]]/page.tsx`, renders the same. The exception is a page whose own nearest not-found is at the mount's URL or below, such as `app/(x)/help/not-found.tsx` under a mount at `/help`.
- A page inside the mount's folder renders its own nearest not-found, as every page does.
- A URL is below the mount when its path, below the base path, starts with the segments of the prefix's URL, literals in any case. `/HELP/nope` is below `/help`. `/helpx/nope`, `/help%2Fnope` and `/help%5Cnope` are not.
- With a mount inside another, such as `/a/(g)/b` inside `/a`, the deepest mount the URL is below takes it.
- A mount at the root URL, `/` or `/(site)`, leaves unknown URLs to the app's `not-found.tsx`, which is at that URL too. The exported `404.html` is one of them. An app without a `not-found.tsx` gets the mount's.
- The prefix's values are route values there, as for the package's own pages. The layout loaders bind them (`tenant` under `/[tenant]/help`), and the payload's `params` and `mounts` hold them.

The fallback endpoint carries no layout loader's authorization, none of the mount's conventions and none of `MapPages()`'s. A catch-all's endpoint carries only those of its own folders. So before anything loads, Netjes authorizes:

- each layout loader on the way to the mount, and on the fallback under `MapPages()`'s authorization too;
- each folder there that holds a package's files, under that package's mount's conventions, such as `RequireAuthorization()` on the mount.

When the user fails one of these, nothing loads or renders, and the nearest not-found above it renders instead. The refused visitor never runs the layout loaders from that folder down. They get a 404, not a 401 or 403, unless a fallback policy challenges them on the unknown URL first. `ConfigureNotFound`, below, decides that for the URLs below the mount.

The layout loaders that run do so for the user a page in the deepest folder the visitor passed would have. The app's `IPolicyEvaluator` runs the policies of the layout loaders and mounts on the way. It also runs `MapPages()`'s, once a layout loader was judged with them. It authenticates the schemes the policies name, and that user stays on the request, as the authorization middleware leaves it for a page. The segment keys and the antiforgery token are built for that user too. Where the policies name no scheme, the request's user stays. See [ADR 0059](../decisions/0059-a-not-founds-layout-loaders-run-for-the-user-their-policies-sign-in.md).

### PagePackageBuilder

```csharp
namespace Netjes.Routing;

public sealed class PagePackageBuilder : IEndpointRouteBuilder, IEndpointConventionBuilder
{
    public PagePackageMount Mount { get; }
    public RouteGroupBuilder GroupFor(string path);
    public PagePackageBuilder Override(string pattern);
    public PagePackageBuilder WriteTypes(string path);
    public PagePackageBuilder AddTypeScriptExport(string group, string key, IReadOnlyDictionary<string, Type> slots);
    public PagePackageBuilder AddTypeScriptExport(string group, string key, IReadOnlyDictionary<string, Type> slots, bool appOnly);
    public PagePackageBuilder ConfigureNotFound(Action<IEndpointConventionBuilder> configure);
}
```

What `MapPagePackage` returns, for the package's extension to map through. A minimal API endpoint mapped on it (`MapGet`, `MapPost`) maps below the mount's URL.

```csharp
public static PagePackageBuilder MapHelpCenter(this IEndpointRouteBuilder app, string prefix = "/help")
{
    var help = app.MapPagePackage(Package, prefix);
    help.MapGet("/status", () => "ok");
    return help;
}
```

`GroupFor(path)` returns the route group for the package's endpoints at and below `path`, a path below the mount. It maps under the prefix that has the path, with the mount's conventions, so a package maps its endpoints one way with and without a [placement](#pagepackageplacement). Conventions on the group are for its endpoints alone.

```csharp
help.GroupFor("/people").MapGet("/people/export", (PeopleStore store) => TypedResults.File(store.Export(), "text/csv"));
```

An endpoint mapped under the prefix that does not have its path throws `InvalidOperationException` as the app starts, and the message names the `GroupFor` call.

Netjes's own extensions are scoped to the mount:

- `MapPageLoader` and `MapPageAction` take a pattern below the mount: `/articles/[slug]`, or `/` for its own page. They map at the page's URL where the package is mounted, for the package's own pages only. See [MapPageLoader](#mappageloader).
- `MapLayoutLoader` takes the layout's folder in the package, such as `app/(center)`, or its URL below the mount, for the package's own layouts only. See [MapLayoutLoader](#maplayoutloader).
- `MapAction` maps at `/_netjes/actions/{name}`, as on the app, and the package owns the name. See [MapAction](#mapaction).

On a `MapGroup` made from the mount, these four throw, naming the mount. The app's own extensions refuse the package's pages and layouts the same way.

Conventions on the mount, such as `RequireAuthorization()`, `ExcludeFromExport()` and `ExcludeFromSitemap()`, apply to the package's own endpoints. Those are its file pages, its loaders, page actions and server actions, and the endpoints mapped through it.

- They do not reach the app's own pages under the prefix.
- They do not reach a layout loader mapped through the mount, which keeps its own conventions and gives them to the pages below its layout.
- An app layout loader above the app's pages protects them. An app layout loader above the mount protects the package's pages as well.

So an app page in one of the package's folders renders the package's layouts, and runs their loaders, for every visitor the page lets in, whatever the mount's conventions. Where a page refuses a visitor whom the mount's conventions refuse too, the conventions decide how much of the package renders:

- The page's 401 or 403 stops at the package's first folder on the way. That folder's boundary renders without its layout.
- A 404 below the mount renders the nearest not-found above that folder, as [MapPagePackage](#mappagepackage) describes.
- No layout loader of the package runs for either.

`Override(pattern)` replaces the package's page at `pattern` with the app's page in the same folder of the merged tree. This renders `app/help/contact/page.tsx` in place of the package's `contact/page.tsx`:

```csharp
app.MapHelpCenter("/help").Override("/help/contact");
```

- `pattern` is the page's URL as the app links to it, below the mount. It is matched by shape, literals in any case and one trailing slash left out: `/HELP/Contact/` is `/help/contact`. It names the parameters as both pages do.
- The app's page renders with the package's loader and page action. It keeps the conventions of the mount and of the layout loaders above the package's page.
- The app maps no loader or page action of its own for it. `MapPageLoader` and `MapPageAction` on the app throw for it, and `Override` throws when the app mapped one of them for the page before the mount.
- Call it before `MapPages()`, before or after the package's extension has mapped the page's loader.
- `ArgumentException`: a pattern that is no URL pattern (no leading `/`, a `\`, a `%`, `.`, `..` or an empty segment) or is not below the mount.
- `RouteConflictException`: the package has no page there, the app has none there, or their parameters are named otherwise. It also throws when the app's page is outside a folder whose files wrap the package's, or the page is another package's.
- `InvalidOperationException`: called after `MapPages()`, or for a page the app maps a loader or page action for.

Without an override, an app page of the same shape as a package's page stops `MapPages()`.

`WriteTypes(path)` writes the package's own generated file at `path`, relative to the app's root as `TypesFile` is. Call it in the app the package is developed in:

```csharp
.WriteTypes("../HelpCenter/generated/netjes.ts")
```

- The file holds the zod schemas of what the package maps through its mount (its loaders, page actions, layout loaders, server actions and endpoints) and its typed routes.
- All of it is below the mount and leaves out the prefix's parameters, so the file is the same wherever an app mounts the package. The package ships it. See [The generated module](react-api.md#a-page-packages-file).
- Netjes writes it with the app's own file, when the app starts in Development and by `netjes generate`. `netjes generate --check` checks it next to that file; see [netjes generate](cli.md#netjes-generate). With `TypesFile` set to `null`, as a test host sets it, neither is written.
- The app's own file routes the package's pages but holds none of its schemas, except those of its exports (`AddTypeScriptExport`, below).
- An empty `path`, the app's own file and another package's file throw `ArgumentException`.

`AddTypeScriptExport(group, key, slots)` adds an entry to an export of the package's own, in the app's generated file and in the package's. Use it for schemas that the app's code and the package's both read by key. An example is the props of each kind of block a package stores and the app's pages render too:

```csharp
.AddTypeScriptExport("blocks", "hero", new Dictionary<string, Type> { ["props"] = typeof(HeroBlock) })
```

That writes the zod schema of each slot's type. See [Schemas the app reads too](../guides/page-packages.md#schemas-the-app-reads-too):

```ts
export const blocks = { "hero": { "props": HeroBlock } } as const;
```

Entries are in ordinal order of their keys and slots of their names, and both are quoted. The package owns the export. These throw at startup:

- `ArgumentException` for a `group` that is no JavaScript identifier of ASCII letters, digits, `_` and `$`.
- `ArgumentException` for a `group` that is a reserved word of a JavaScript module: `class`, `default`, `await`, `let`, `eval`, ...
- `ArgumentException` for a `group` that a page package's generated file declares or imports: `pages`, `layouts`, `serverActions`, `Href`, `route`, `Link`, `useRouter`, `MountHref`, `z`, ...
- `ArgumentException` for a `key` or slot name `__proto__`, which an object literal takes for its prototype, or one with half a surrogate pair, which a JSON string writes as U+FFFD.
- `ArgumentException` for a slot without a type, or of a type no value has: an open generic type, a by-ref type, a pointer or `void`.
- `InvalidOperationException` for a second entry of one key in the export, or an entry in an export that another package added. It also throws for an entry of the other kind of `appOnly` than the export's others.

The overload with `appOnly: true` writes the export in the app's generated file alone, with the schemas of its types, and leaves it out of the package's file. Use it for what the app registers through the package, such as the typed data of added widgets. The package's file is the same wherever an app mounts the package and ships with it, so it cannot hold one app's entries.

The names the package's file takes (`Link`, `useRouter`, `MountHref`, ...) are free for such an export, which only the app's file holds. The names of the app's file are not.

Name clashes resolve like this:

- A C# type named like the export gets another name in both files, as does a type named like one of the file's own exports.
- A slot's type named like one of the app's types keeps its name in the package's file and gets another in the app's file.
- The app's own schemas keep their names.

`ConfigureNotFound(configure)` gives the unknown URLs below the mount an endpoint of their own. The endpoint carries only the conventions `configure` puts on it.

```csharp
.ConfigureNotFound(notFound => notFound.AllowAnonymous())
```

That exempts the unknown URLs from the app's fallback policy. A visitor the policy refuses gets the not-found below the mount with status 404, not the policy's challenge. `.RequireAuthorization(...)` there challenges them instead.

- Its route is the mount's URL with a catch-all: `/{tenant}/help/{**not-found:nonfile}` for a mount at `/[tenant]/(desk)/help`. It has the same last order as the fallback that `MapPages()` adds, and route precedence ranks the fallback after it. Like the fallback, it is named `Page not found`.
- The not-found renders as it does without the call, as [MapPagePackage](#mappagepackage) describes. Each layout loader on the way is authorized before any runs, and a visitor one refuses gets the nearest not-found above it.
- The mount's own conventions and `MapPages()`'s do not reach the endpoint.
- A mount inside this one without a `ConfigureNotFound` of its own takes these conventions, since its URLs are below this mount. One with its own takes those.
- Each call adds to the conventions of the calls before.
- A value of the prefix matches any segment there, as it does for the package's pages. Under a mount at `/[tenant]/help` the endpoint takes `/staff/help/nope` too.

`ConfigureNotFound` throws `InvalidOperationException`:

- after `MapPages()`;
- on a mount at the root URL, `/` or `/(site)`, below which every unknown URL of the app is;
- on a mount whose URL has no literal segment, such as `/[tenant]` or `/(site)/[tenant]`, below which the unknown URLs under the app's other mounts and folders are too;
- when another mount at the same URL already has conventions for its not-found.

On a mount with a placement it covers both prefixes, and both have to meet these rules.

See [ADR 0060](../decisions/0060-the-not-found-below-a-mount-takes-conventions-of-its-own.md).

### PagePackage

```csharp
public sealed class PagePackage
{
    public PagePackage(string name, System.Reflection.Assembly assembly);
    public string Name { get; }
    public string Version { get; }
    public bool DrawsItsOwnShell { get; init; }
    public bool RequiresNonce { get; init; }
}
```

`PagePackage` is the C# half's descriptor. A package keeps one in a static.

- `name` is the npm package name. Any other name throws `ArgumentException`.
- `Version` is the assembly's informational version without its `+` suffix. The npm half's version has to equal it.

The two flags describe the package's pages for the [route warnings](../guides/routing.md#route-warnings), which `netjes routes` lists too. They change nothing else.

- `DrawsItsOwnShell`: the package's layout draws a whole page around its pages, with a header, navigation and footer of its own, as a back-office package does. The `package-shell` warning names an app whose root layout wraps every page and has no route group layout directly below it, such as `app/(site)/layout.tsx`, to hold the app's chrome.
- `RequiresNonce`: the package's pages stream (`Page.Defer`, or a Suspense boundary still waiting when the shell goes out). The `package-nonce` warning names an app whose `NetjesOptions.ContentSecurityPolicy` has no `{nonce}` and refuses inline scripts. Such a policy blocks what streams, and a [hash-based policy](../guides/security.md#hash-based) is one.

```csharp
public static class BackOfficePackage
{
    public static PagePackage Package { get; } = new("@acme/back-office", typeof(BackOfficePackage).Assembly)
    {
        DrawsItsOwnShell = true,
    };
}
```

### PagePackageMount

```csharp
public sealed class PagePackageMount
{
    public PagePackage Package { get; }
    public string Folder { get; }
    public string Pattern { get; }
    public PagePackagePlacement? Placement { get; }
    public Href Url(string path, RouteValueDictionary? values = null);
    public PageResult Render(string path, object? props = null);
    public static PagePackageMount ForTests(PagePackage package, string prefix);
    public static PagePackageMount ForTests(PagePackage package, string prefix, PagePackagePlacement placement);
}
```

A `PagePackageMount` records where an app mounted a package. `Folder` is the prefix's folders, relative to the app directory: `support/(desk)/help`. `Pattern` is its URL pattern without groups: `/support/help` or `/[tenant]/help`. `Placement` is the [second prefix](#pagepackageplacement) with the pages there, or `null`. `Folder` and `Pattern` are the first prefix's. `Url` and `Render` go to the prefix that has the path.

`Url(path, values)` returns the app's URL of `path`, a URL below the mount. A package's services use it to write links in C#, such as in an email or a cookie's path.

```csharp
mount.Url("/articles");   // /help/articles, for a package mounted at /help
mount.Url("/");           // /help
mount.Url("/?page=2");    // /help?page=2
mount.Url("/#top");       // /help#top
```

- Like every [`Href`](#href), the result has no base path.
- `values` holds the values of the prefix's parameters, such as the request's route values (`http.Request.RouteValues`). Other values are ignored.
- Each value is encoded as one segment, so a `/`, `?`, `#` or `%` in it stays in its segment: `acme/x` gives `/acme%2Fx/help/articles` under `/[tenant]/help`.
- A `path` throws `ArgumentException` when it does not start with one `/`. That covers another host (`//host`, `/\host`), a scheme, a relative URL, a query or fragment on its own, and a control character or space at either end.
- A `path` also throws when it has a `.` or `..` segment, written `%2e` or after a `\` too, since a browser would climb out of the mount with it.
- A missing value of the prefix throws, and so does an empty one, `.` or `..`, which a browser would resolve away.

`Render(path, props)` renders the package's page at `path` from any endpoint, as [`Page.Render`](#page) does for the app's own pages. `path` is a pattern below the mount in file syntax, and `/` is the mount's own page.

```csharp
mount.Render("/sign-in", props);   // renders the page at /help/sign-in, for a package mounted at /help
```

The package writes only the pattern below its mount. The mount adds the app's prefix and fills the prefix's values (`/[tenant]/help`) from the request. So a package's rate limiter or error handler can render its own form again without knowing the mount. As with `Page.Render`, the page's layout loaders run under the authorization of the endpoint that returns it. A `path` that does not start with one `/`, or has a query or a fragment, throws `ArgumentException`.

`ForTests(package, prefix)` makes a mount without an app, for a package's own tests. Services that build URLs from the mount or render a package page run against it, with no routing and no host. `prefix` is any prefix `MapPagePackage` takes: `/help`, `/support/(desk)/help` or `/[tenant]/help`. A prefix that call would refuse throws `ArgumentException`. An app's mounts come from `MapPagePackage`.

Each page payload carries `mounts`: every mounted package's URL for the request, by npm name, such as `/help` or `/acme/help`. The value is `null` when the request has no value for one of the prefix's parameters, or the value is empty, `.` or `..`. The package's links in the browser go below it, see [`mounted`](react-api.md#mounted). An app that mounts nothing sends no `mounts`. A package with a placement is in `placements` too, with the second prefix's `url` and the placement's `paths` and `except`.

### PagePackagePlacement

```csharp
public sealed class PagePackagePlacement
{
    public PagePackagePlacement(string prefix, IReadOnlyList<string> paths, IReadOnlyList<string>? except = null);

    public string Pattern { get; }
    public IReadOnlyList<string> Paths { get; }
    public IReadOnlyList<string> Except { get; }
    public bool Covers(string path);
}
```

The part of a package that an app puts under a second prefix. [MapPagePackage](#mappagepackage) takes it:

```csharp
var placement = new PagePackagePlacement("/(staff)/office", ["/people", "/settings"], except: ["/people/join"]);
app.MapPagePackage(Package, "/desk", placement);

placement.Covers("/people/42?tab=roles");   // true: /office/people/42
placement.Covers("/people/join");           // false: /desk/people/join
placement.Covers("/peoples");               // false: whole segments count
```

- `prefix` is any prefix `MapPagePackage` takes. `Pattern` is its URL pattern without groups.
- `paths` are the package's paths, as it links to them. Each holds the page there and every page below it. `except` are paths below those that stay under the package's own prefix.
- Segments are compared whole and in any case. The longest path that holds a page decides, so a path below an exception can be placed again.
- `Covers(path)` says whether a URL or a pattern of the package is under the second prefix. It leaves out a query and a fragment and decodes each segment.

These throw `ArgumentException`: no path at all, a path that is not `/` and whole literal segments, a path that is there twice, and an exception that is under the package's own prefix without it. See [the guide](../guides/page-packages.md#some-of-the-pages-at-a-second-prefix).

### PagePackageMounts

```csharp
public sealed class PagePackageMounts
{
    public IReadOnlyList<PagePackageMount> All { get; }
    public PagePackageMount Get(string name);
    public static PagePackageMounts ForTests(params PagePackageMount[] mounts);
}
```

A singleton for a package's own services, such as the URLs in its emails or the path of its cookie.

- `All` lists every mount in the order the app mounted them.
- `Get(name)` returns the mount of the package with that npm name. It throws `InvalidOperationException` for a package that is not mounted.
- `ForTests(mounts)` is the same lookup over mounts made with [`PagePackageMount.ForTests`](#pagepackagemount), in the order given. Use it in tests of services that take `PagePackageMounts`. It throws `ArgumentException` for one package twice, as `MapPagePackage` does.

## Metadata, sitemap and robots

### MapMetadataImageLoader

```csharp
public static RouteHandlerBuilder MapMetadataImageLoader(this IEndpointRouteBuilder endpoints, string pattern, Delegate loader)
```

Maps a `GET` and `HEAD` loader on the app for a [generated social image](../guides/metadata.md#generated-social-images). Give the file pattern without its extension, including any route group: `/blog/[slug]/opengraph-image`.

- The delegate can be async. It binds the generator folder's route values, DI services and the cancellation token. A request, body, query, header or custom `BindAsync` parameter throws.
- It returns `Page.Props(...)` or `Page.NotFound()`.
- The returned builder supports authorization and `CachePage`, including tags added during the load. The endpoint inherits the page's authorization metadata.
- The image loader, not the page loader, checks whether an image exists for the route values. It runs before a server cache lookup.
- It generates no client API or props schemas.

Generated images use the built-in Node sidecar. A replacement `ISsrRenderer` does not generate them.

### PageMetadata

```csharp
public sealed record PageMetadata
{
    public string? Title { get; init; }
    public string? AbsoluteTitle { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<string>? Keywords { get; init; }
    public PageMetadataRobots? Robots { get; init; }
    public PageMetadataAlternates? Alternates { get; init; }
    public PageMetadataOpenGraph? OpenGraph { get; init; }
    public PageMetadataTwitter? Twitter { get; init; }
    public string? ThemeColor { get; init; }
    public IReadOnlyDictionary<string, string>? Other { get; init; }
    public string? Lang { get; init; }   // a BCP 47 language tag; another shape throws ArgumentException
}

public sealed record PageMetadataRobots(bool Index = true, bool Follow = true);
public sealed record PageMetadataAlternates(string? Canonical = null, IReadOnlyDictionary<string, string>? Languages = null);
public sealed record PageMetadataOpenGraph
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Url { get; init; }
    public string? SiteName { get; init; }
    public string? Type { get; init; }
    public string? Locale { get; init; }
    public IReadOnlyList<PageMetadataImage>? Images { get; init; }
}
public sealed record PageMetadataImage(string Url, int? Width = null, int? Height = null, string? Alt = null);   // implicit conversion from string
public sealed record PageMetadataTwitter
{
    public string? Card { get; init; }   // summary, summary_large_image, app or player
    public string? Site { get; init; }
    public string? Creator { get; init; }
    public IReadOnlyList<PageMetadataImage>? Images { get; init; }   // a string converts to an image with only a URL
}
```

`PageMetadata` sets head tags from C#. Pass it to `WithMetadata`. A property left `null` leaves the files' metadata as it is.

- `Other` adds `<meta name content>` tags.
- `Alternates.Languages` adds a `<link rel="alternate" hreflang>` for each locale.
- A `PageMetadataImage` is written as `og:image` (or `twitter:image`) with its `Url`. The set ones of `og:image:width`, `og:image:height` and `og:image:alt` follow for an Open Graph image, or `twitter:image:alt` for a Twitter one.
- Twitter tags that neither `Twitter` nor the files set fall back to Open Graph and the page's title and description once the two are merged, as in Next.js. See [Open Graph and Twitter](../guides/metadata.md#open-graph-and-twitter).
- The title, description and robots also go in the head of the [client-rendered fallback](../guides/rendering-and-streaming.md#when-no-sidecar-is-ready).

`Lang` is the `lang` of `<html>`, not a head tag. It is the one part of a layout loader's metadata Netjes uses.

- The page loader's value wins over its layout loaders'. The innermost layout loader's wins over those above it. A page where none gives one has the locale or `NetjesOptions.Lang`.
- The server writes it in the first response, the client-rendered fallback included. A client navigation sets the attribute for the page it shows.
- A value that is not a BCP 47 language tag throws `ArgumentException` when it is set. Valid values are `nl`, `en-GB` and `zh-Hant-TW`. See [The `lang` attribute](../guides/metadata.md#the-lang-attribute).

### MapSitemap, MapRobotsTxt, ExcludeFromSitemap

```csharp
public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder endpoints, Uri siteUrl, TimeSpan? cacheFor = null);
public static IEndpointConventionBuilder MapRobotsTxt(this IEndpointRouteBuilder endpoints, Uri siteUrl, IReadOnlyList<string>? disallow = null);
public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder endpoints, TimeSpan? cacheFor = null);
public static IEndpointConventionBuilder MapRobotsTxt(this IEndpointRouteBuilder endpoints, IReadOnlyList<string>? disallow = null);
public static TBuilder ExcludeFromSitemap<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder;
```

These are the counterparts of Next.js's `app/sitemap.ts` and `app/robots.ts`.

- `MapSitemap` serves `/sitemap.xml` for `GET` and `HEAD`. It lists every page without route parameters, and dynamic pages through their `.StaticParams(...)`, as absolute URLs under `siteUrl` and the base path. Locale parameters expand over the supported cultures with alternate-language links.
- `MapSitemap` leaves out pages that call `.ExcludeFromSitemap()` and pages that require authorization, their own or the fallback policy's unless they are `.AllowAnonymous()`.
- `MapSitemap` builds the list of pages at most once per `cacheFor` (default an hour) and sends the response with that `max-age`. Base paths are percent-encoded.
- The XML is stored for the first eight base paths requested in each `cacheFor`. A client can cause others through `X-Forwarded-Prefix`. Those are built from the stored list on each request. Under a base path longer than 256 characters as the XML writes it (percent-encoded, with each `&` as `&amp;`), the sitemap answers 404 without building anything.
- `MapRobotsTxt` serves `/robots.txt` for `GET` and `HEAD`: `User-agent: *`, a `Disallow` line for each path in `disallow` (or `Allow: /` without any), and a `Sitemap:` line with the sitemap's absolute URL. That URL sits under `siteUrl` and the base path, like `MapSitemap`'s.
- The overloads without a URL use `NetjesOptions.SiteUrl` (`Netjes:SiteUrl`). They throw `InvalidOperationException` when the app maps them while it is not set.
- `netjes export` writes both files, since both carry `IncludeInExport`, unless the call is `.ExcludeFromExport()`. The exported sitemap lists the pages the export writes, in its order, without those marked `.ExcludeFromSitemap()`. A page marked `.ExcludeFromExport()` is not listed.
- The export uses the `siteUrl` passed in the environment it runs in, Production unless `ASPNETCORE_ENVIRONMENT` says otherwise. It logs a warning when that URL is a loopback address such as `http://localhost:5080`. See [static export](../guides/static-export.md#sitemap-and-robotstxt).

Both endpoints allow anonymous access. A `HEAD` gets the status and headers of a `GET` without the body. Each answers one spelling of its path, as a page does. Another case, such as `/Sitemap.xml`, or a trailing slash under `TrailingSlash.Never`, gets a 308 to `/sitemap.xml` or `/robots.txt`, as `RedirectLiteralCase` and `TrailingSlash` ask. See [One URL per page](../guides/routing.md#one-url-per-page).

## Server actions

### MapAction

```csharp
public static RouteHandlerBuilder MapAction(this IEndpointRouteBuilder endpoints, string name, Delegate action)
```

`MapAction` maps a server action, the counterpart of a Next.js `'use server'` function: a `POST` endpoint at `/_netjes/actions/{name}`.

```csharp
app.MapAction("home.greet", ([FromForm] GreetInput input) =>
    string.IsNullOrWhiteSpace(input.Name)
        ? ServerAction.Invalid("name", "Tell us your name.")
        : ServerAction.Ok($"Hello, {input.Name.Trim()}!"));
```

`GreetInput` is a record with a `string? Name` property. The [actions guide](../guides/actions-and-forms.md) has the full example.

- `name` is letters, digits, `.`, `-` and `_` (`posts.create`). Another character, or a name mapped twice, throws.
- Names are compared ignoring case, as routing matches the URL: `posts.create` and `Posts.Create` are one name. The error names who mapped each, the app or a page package.
- On a page package's mount the action maps at `/_netjes/actions/{name}` all the same, with the mount's conventions before its own. A package prefixes its names (`help.vote`).
- The client posts every action to that one URL. In a route group with a prefix, such as `app.MapGroup("/api")`, or one made from a mount, `MapAction` throws. In a group without a prefix, such as `MapGroup("")` or `MapGroup("/")`, it maps with the group's conventions.

- The delegate binds like a minimal API handler: a JSON body, `[FromForm]` fields, services. An input minimal APIs cannot bind throws, naming the action. So does a `[FromForm]` input with several public constructors or none, or an abstract or interface type, which form binding never builds.
- The delegate returns a `ServerActionResult` or `ServerActionResult<T>`, which types the generated `serverActions` reference.
- Before the delegate runs, the DataAnnotations of its inputs and then `IValidatableObject` are checked. Failures come back as `ServerAction.Invalid` field errors, with or without `AddValidation()`. See [validation](../guides/actions-and-forms.md#validation).
- An attribute that cannot be read throws when the action is mapped. That holds for an input and for a derived type it lists with `[JsonDerivedType]`.
- A `[FromForm]` input is never `null` unless the parameter is declared nullable. A post with none of its fields gets an empty input, checked like any other.

- Every call needs a valid antiforgery token and a same-origin request. `.DisableAntiforgery()` turns off the token check only.
- Request bodies are limited to `ActionBodySizeLimit`, 1 MB by default, unless the action has its own limit. See [body limits](../guides/actions-and-forms.md#body-limits).
- Without JavaScript a form posts here too.
- An action that sets or deletes a cookie, such as signing in or out, makes the client router forget the pages it keeps for Back and Forward. This holds in every tab of the app. See [signing in and out](../guides/actions-and-forms.md#signing-in-and-out).
- A cookie that `NoReloadCookies` names, or covers with a prefix that ends in `*`, does not. A cookie authentication scheme's cookie always does. See [cookies that change nothing on screen](../guides/actions-and-forms.md#cookies-that-change-nothing-on-screen).

### ServerAction

```csharp
public static class ServerAction
{
    public static ServerActionResult<TResult> Ok<TResult>(TResult result);
    public static ServerActionResult Ok();
    public static ServerActionResult Invalid(IDictionary<string, string[]> errors);
    public static ServerActionResult Invalid(string field, string message);
    public static ServerActionResult Forbidden();
    public static ServerActionResult NotFound();
    public static ServerActionResult Redirect(string location);
}
```

| Member | What it does |
|---|---|
| `Ok(result)` | Success. The client's call resolves to `{ ok: true, result }`. Typed by the result, for the generated reference. Without JavaScript the browser is redirected back to the form's page. |
| `Ok()` | Success with no result. |
| `Invalid(errors)`, `Invalid(field, message)` | Validation failed: 422 with the errors per field, with field names in the app's JSON naming policy. A client call resolves to `{ ok: false, errors }`, and `useAction`'s state also keeps what was typed. Without JavaScript the form's page is rendered again with the errors. |
| `Forbidden()` | 403. A client call throws to the nearest error boundary. A post without JavaScript gets the error page. |
| `NotFound()` | 404, handled like `Forbidden()`. |
| `Redirect(location)` | Success. The client navigates to `location`. The URL rules are those of `Page.Redirect`. |

### ServerActionResult and ServerActionResult&lt;TResult&gt;

```csharp
public sealed class ServerActionResult : IResult
{
    public ServerActionResult Revalidate(params string[] tags);
    public ServerActionResult RevalidatePath(params string[] paths);
    public ServerActionResult Refresh();
    public ServerActionResult Invalidate(params IReadOnlyList<object?>[] queryKeys);
    public ServerActionResult WithQuery(IReadOnlyList<object?> queryKey, object? data);
    public Task ExecuteAsync(HttpContext http);
}
```

`ServerActionResult<TResult>` has the same methods, returning `ServerActionResult<TResult>`. It converts from `ServerActionResult`, so one action can return `Ok(result)` or `Invalid(...)`.

| Method | What it does |
|---|---|
| `Revalidate(tags)` | Evicts every output-cache entry with these tags, then the client loads its page again. That covers pages tagged with `CachePage` and the app's endpoints tagged with `.CacheOutput(p => p.Tag(...))` ([endpoints that are not pages](../guides/caching.md#endpoints-that-are-not-pages)). |
| `RevalidatePath(paths)` | Evicts the output-cached pages at these paths, then the client loads its page again. Query string, case and trailing slash do not matter. It evicts pages only, never the entry of an endpoint that is not a page. |
| `Refresh()` | The client loads its current page again, with every loader running, once the action completes. |
| `Invalidate(queryKeys)` | Invalidates these TanStack Query keys, and those they prefix, on the client, so they are fetched again. |
| `WithQuery(queryKey, data)` | Sets a TanStack Query entry on the client, such as the updated record, without a fetch. Throws for an empty key. |

## Caching and drafts

### CachePage

```csharp
public static TBuilder CachePage<TBuilder>(this TBuilder builder, TimeSpan duration, params string[] tags)
    where TBuilder : IEndpointConventionBuilder
```

`CachePage` output-caches the page for `duration`, tagged with `tags`, like incremental static regeneration. It builds on ASP.NET Core output caching: call `AddOutputCache()` and `UseOutputCache()`, the latter after `UseNetjes()` and authentication.

```csharp
app.MapPageLoader("/blog/[slug]", (string slug) => Page.Props(new { slug })).CachePage(TimeSpan.FromMinutes(5), "posts");
```

- Entries are keyed by the page rules: the path and query as sent, document or payload, the layouts the client holds, and the build. To keep query strings the page does not read out of the cache, add [`CacheQueryKeys`](#cachequerykeys).
- A cached page never carries an antiforgery token.
- An endpoint that is no page but renders one (`Page.Render`) is keyed the same way.
- Each endpoint it is put on carries `duration` and `tags` as [`CachedPageMetadata`](#endpoint-metadata). `CachePage` copies `tags`, so changing the array later changes nothing.
- In the Development environment nothing is stored. Each request renders the page, which goes out `no-store, private` unless it sets its own `Cache-Control`. See [caching](../guides/caching.md#in-the-development-environment).

### CacheQueryKeys

```csharp
public static TBuilder CacheQueryKeys<TBuilder>(this TBuilder builder, params string[] keys)
    where TBuilder : IEndpointConventionBuilder
```

`CacheQueryKeys` names the query keys an output-cached page reads, so other query strings add no entries.

```csharp
.CachePage(TimeSpan.FromMinutes(5)).CacheQueryKeys("page")
```

A request is cached as usual, keyed on its query string as sent, in two cases. It has no query string, or every segment of the query string has a name in `keys`. Names are decoded as `Request.Query` decodes them and compared without regard to case.

Any other request is rendered for itself. That means another key, an empty segment (`?`, `?page=2&`) or a segment without a name (`?=1`). Such a request:

- is neither served from the output cache nor stored in it;
- gets a page with `Cache-Control: no-store, private` unless the page sets its own;
- gets ASP.NET Core's `no-cache, no-store` instead when it is a visitor's first page and sets the antiforgery cookie, under output caching other than `CachePage`;
- keeps the URL as sent in its payload.

A loader's redirect is not stored either, and carries no `Cache-Control`, as on any page. With no keys, every query string is treated this way.

- It applies to a page under any output caching and to an endpoint `CachePage` is put on, in either order of the calls.
- It does not turn caching on. On an endpoint the page rules do not apply to, it does nothing and does not throw, since a route group can mix pages and APIs. Use `SetVaryByQuery` there.
- Of two calls on one endpoint, the last decides.
- On a layout loader it applies to each page below the layout. A later call replaces it there: the page's own, or, for a page without a loader, one on `MapPages()`.
- A `null` array throws `ArgumentNullException`, and a `null` or empty key throws `ArgumentException`.

See [query strings a page does not read](../guides/caching.md#query-strings-a-page-does-not-read).

### AvailableOffline

```csharp
public static TBuilder AvailableOffline<TBuilder>(this TBuilder builder)
    where TBuilder : IEndpointConventionBuilder
```

Lets a service worker (`netjes/service-worker`) keep the page for offline use. Put it on any of these:

- `MapPageLoader`
- `MapPages()`, which covers every file page
- a route group
- a page package's mount, `MapPagePackage(...)`
- an endpoint that returns `Page.Render`

```csharp
app.MapPages().AvailableOffline();
```

Each endpoint it is put on carries an [`OfflinePageMetadata`](#endpoint-metadata). The server then does this. [ADR 0075](../decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md) gives the reasons.

- **Stores.** A 200 page response, a document or a client payload (a streamed one too), read with `GET` or `HEAD`, carries `X-Netjes-Offline: 1`. These never carry it:
  - a draft
  - the page a failed form post renders (422, 429)
  - a page action's response
  - a [client-rendered fallback](../guides/rendering-and-streaming.md#when-no-sidecar-is-ready)
  - an error, forbidden, unauthorized or not-found page
  - a redirect
- **Payloads.** They are always complete: the server ignores `X-Netjes-Segments`, so a stored payload works after any page. With `CachePage`, one payload entry is kept whatever that header says.
- **Scope.** While any endpoint carries it, every page the renderer writes carries `X-Netjes-Offline-Scope`. A visitor whose scope is `unknown` gets no `X-Netjes-Offline`. See [`NetjesHeaders`](#netjesheaders).
- **`Cache-Control`.** It stays the page's own, `no-store, private` by default. HTTP caches keep the page only when the app's own policy lets them, a `public` one included. See [caching](../guides/caching.md#no-store-and-a-service-workers-cache).
- **Content-Security-Policy.** The check warns when the policy refuses the app's service worker. See [security](../guides/security.md#what-netjes-checks).

### IPageCacheTags

```csharp
public interface IPageCacheTags
{
    void Add(params string[] tags);
}
```

A scoped service registered by `AddNetjes()`. Loaders, endpoints and the services they call add render-time tags with it to the current response's output-cache entry, next to the policy tags. Values loaded with `Page.Defer(sp => ...)` add to the same entry from their own scopes.

`Add` does nothing without output caching, or when the request bypasses storage, as pages do in Development. Netjes skips invalid tags, and tags beyond the limit, with a warning. See [Tags from loaders](../guides/caching.md#tags-from-loaders).

### IPageCache

```csharp
public interface IPageCache
{
    ValueTask RevalidateTagAsync(string tag, CancellationToken cancellationToken = default);
    ValueTask RevalidatePathAsync(string path, CancellationToken cancellationToken = default);
}
```

Evicts output-cache entries from anywhere, such as a webhook or a background job, like `revalidateTag` and `revalidatePath` outside actions. Inject it:

```csharp
app.MapPost("/webhooks/cms", async (IPageCache cache) =>
{
    await cache.RevalidateTagAsync("posts");
    return Results.NoContent();
});
```

- `RevalidateTagAsync` evicts every entry with the tag, from a render or from a policy such as `CachePage` or a `CacheOutput` tag.
- `RevalidatePathAsync` evicts the document and the payloads of the page at the path. It never evicts the entry of an endpoint that is not a page: evict that one by a tag.
- Without output caching both methods do nothing.

On one app instance, an eviction can overlap a matching render. If the render's store write has not started, the response is neither stored nor reused for waiting requests. If it has, the default service waits for the write before evicting.

### IDraftMode

```csharp
public interface IDraftMode
{
    bool IsEnabled { get; }
    void Enable();
    void Disable();
}
```

Draft mode, like Next.js's `draftMode()`. Inject it into loaders to read `IsEnabled`. Call `Enable()` and `Disable()` from an endpoint that requires authorization:

```csharp
app.MapGet("/preview/on", (IDraftMode draft) =>
    {
        draft.Enable();
        return Results.LocalRedirect("/");
    })
    .RequireAuthorization();
```

`Enable()` sets a signed, `HttpOnly` cookie that lasts `DraftModeDuration`. While it is on:

- Output caching is bypassed, and nothing that answers the request is stored.
- Pages, and the redirects loaders return, go out `no-store, private`.

See [caching](../guides/caching.md#draft-mode).

## Static export

```csharp
public static TBuilder StaticParams<TBuilder>(this TBuilder builder, Func<IServiceProvider, IEnumerable<object>> parameters)
    where TBuilder : IEndpointConventionBuilder;
public static RouteHandlerBuilder StaticParams<TService>(this RouteHandlerBuilder builder, Func<TService, IEnumerable<object>> parameters)
    where TService : notnull;
public static TBuilder ExcludeFromExport<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder;
public static TBuilder IncludeInExport<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder;
```

- `StaticParams` lists the route values a dynamic page is exported for, like `generateStaticParams`. Give one object per page, such as `new { slug = "hello" }`, with arrays for catch-all parameters. The second overload resolves `TService` for you. `MapSitemap` uses the same list.
- `ExcludeFromExport` leaves the page out of `netjes export`. On an endpoint marked `IncludeInExport`, such as `MapSitemap` or `MapRobotsTxt`, it leaves that endpoint's file out.
- `IncludeInExport` makes `netjes export` write an endpoint that is no page as a file at its URL.

```csharp
app.MapGet("/llms.txt", () => "# Docs").IncludeInExport();
```

`IncludeInExport` works like this:

- The export requests the endpoint with a `GET` without a query string, after the pages. It writes the body of the 200 byte for byte, without headers, like a Next.js route handler with `dynamic = 'force-static'`.
- The export fails before it writes anything when:
  - the endpoint does not answer `GET`, has route parameters, or does not allow anonymous requests
  - its URL does not end in a file extension, such as `/llms.txt`, or `/feeds/news.xml` under a route group
  - a file of the client build has the endpoint's path
  - a path segment cannot be a file name
  - another output file has the path, or needs it as a directory
  - a segment is a Windows device name
- Any status other than 200 fails the export. An endpoint that reads the query string gets a warning.
- `MapSitemap` and `MapRobotsTxt` carry it. See [other endpoints as files](../guides/static-export.md#other-endpoints-as-files-includeinexport).

See [static export](../guides/static-export.md).

## Localization

```csharp
public static IServiceCollection AddNetjesLocalization(this IServiceCollection services, Action<NetjesLocalizationOptions>? configure = null);
public static IApplicationBuilder UseNetjesLocalization(this IApplicationBuilder app);
public static IEndpointConventionBuilder MapLocaleRedirect(this IEndpointRouteBuilder endpoints);
```

```csharp
builder.Services.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]);
// ...
app.UseNetjes();
app.UseNetjesLocalization();
app.MapLocaleRedirect();
```

- `AddNetjesLocalization` turns on locale routing: request localization driven only by the `[lang]` route value, with parent-culture fallback off. The payload then carries the locale, `<html lang>` follows it, and `useLocale()` returns it.
- `UseNetjesLocalization`, after `UseNetjes()`, sets the request culture from the route value. An unsupported locale gets the not-found page in the default culture on a page, and a bare 404 on any other endpoint with the parameter. A supported locale in another case is replaced by its configured name.
- `MapLocaleRedirect` sends a visitor to their locale where the URL names none. It picks the locale in this order:

1. The culture the cookie `LocaleCookie` names, when it is supported.
2. The browser's best supported locale by `Accept-Language`. An `nl-BE` browser goes to `/nl`.
3. The default.

With `PrefixDefaultLocale = true`, `MapLocaleRedirect` answers with a 307. A client navigation gets a redirect payload instead:

- `/`, for `GET` and `HEAD`, goes to the visitor's locale. The query string is kept.
- Every other `GET` or `HEAD` without a locale or a file extension goes to the same path under the locale, when a localized page answers it there: `/about` to `/nl/about`. The query string and base path are kept.

It leaves the app's own endpoints, pages outside `[lang]`, other methods and anything below `/_netjes/` alone. It never sends a location that could lead off the site. The answers vary on `Accept-Language`, and on `Cookie` with a locale cookie.

With `PrefixDefaultLocale = false`, `MapLocaleRedirect` maps nothing at `/`, the default home. It redirects only a visitor whose locale is another culture, with a 307 to that culture's URL where routing gives it to the same page.

Keep the pages under `app/[lang]/`. In prefix mode an `app/page.tsx` next to it ties with it for `/`. ASP.NET Core then answers 500, and Netjes reports a route warning. See [An endpoint that ties with a page](../guides/routing.md#an-endpoint-that-ties-with-a-page).

`NetjesLocalizationOptions`:

| Option | Default | What it does |
|---|---|---|
| `SupportedCultures` | `["en"]` | The first is the default. |
| `RouteParameter` | `lang` | The route parameter that holds the locale. |
| `PrefixDefaultLocale` | `true` | `false` puts the default locale's pages at the URL without it, and redirects `/en/about` permanently to `/about`. |
| `Alternates` | `true` | Generates alternate-language links for localized pages and the sitemap. |
| `LocaleCookie` | `null` | The cookie that holds the visitor's chosen culture. `null` reads none. |

See [Locales](../guides/routing.md#locales) and [redirects, rewrites and headers](../guides/redirects-rewrites-headers.md#internationalized-routing).

## Security

### GetCspNonce

```csharp
public static string GetCspNonce(this HttpContext http)
```

Returns this request's Content-Security-Policy nonce, created on first use. Netjes puts it on every script and stylesheet it renders, and `useNonce()` returns it, so your own policy allows exactly those. A document with a nonce is never stored in the output cache. When `NetjesOptions.ContentSecurityPolicy` contains `{nonce}`, Netjes calls it for you. See [security](../guides/security.md#content-security-policy).

### NetjesContentSecurityPolicy

```csharp
public static class NetjesContentSecurityPolicy
{
    public static string ScriptHashes { get; }
}
```

`ScriptHashes` holds the `script-src` sources that allow Netjes's fixed inline scripts by hash, for a policy without a nonce. It is one `'sha256-…'` per script, in its quotes and separated by spaces:

```csharp
var policy = $"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'; base-uri 'self'";
```

A fixed script has the same text in every document. This version has one, the bootstrap that collects streamed `Page.Defer` values. A Netjes version that changes it or adds another changes the value.

No hash covers these scripts:

- The scripts that deliver `Page.Defer` values, and React's scripts that reveal Suspense boundaries: they differ from render to render.
- React's script for form actions that are functions: its text follows the React version.

`ScriptHashes` is a property, not a constant, because the compiler copies a constant into every assembly that uses it. An assembly compiled against one Netjes version would keep that version's hashes under another. The npm package exports the same value as [`CSP_SCRIPT_HASHES`](react-api.md#csp_script_hashes). See [security](../guides/security.md#hash-based).

## Options

`NetjesOptions`, `NetjesMode` (`Development`, `Production`), `NetjesImageOptions`, `NetjesSecurityHeaderOptions`, `NetjesLocalizationOptions` and `SkiaImageOptions` are described in the [options reference](options.md).

### TypeScriptNameAttribute

```csharp
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum | AttributeTargets.Interface)]
public sealed class TypeScriptNameAttribute(string name) : Attribute
{
    public string Name { get; }
}
```

Names the TypeScript schema and type that the generated file writes for a C# type, in place of the type's own name. Only types that carry it are renamed.

```csharp
public static class AuditFilters
{
    // The generated file writes `export const AuditFilterValues` and `export type AuditFilterValues`, not `Values`.
    [TypeScriptName("AuditFilterValues")]
    public sealed record Values(string? Actor, string? Action);
}
```

The name must be:

- an identifier of ASCII letters, digits, `_` and `$` that does not start with a digit
- no reserved word of a JavaScript module
- none of the names the generated file declares or imports, such as `pages`, `Href` and `z`

The generator stops and names the types when:

- the name breaks a rule above
- two types get the same name
- a type of the file's own names already has it

A generic type's closed forms all take its name, so name a non-generic type.

In the app's file, a page package type whose given name matches one of the app's own types takes another name there, as package types do. It keeps the given name in the package's file. A type that would have had that name by its own name takes another. See [Naming a type](../guides/data-loading.md#naming-a-type).

### TrailingSlash

```csharp
public enum TrailingSlash
{
    Ignore = 0,
    Never = 1,
}
```

`TrailingSlash` is the type of `NetjesOptions.TrailingSlash`, in the `Netjes` namespace.

| Value | What it does |
|---|---|
| `Ignore` (0, the default) | Answers a page's URL with and without a trailing slash. |
| `Never` (1) | Answers a URL with a slash with a 308 to the URL without it. |

`NetjesOptions.RedirectLiteralCase` is a `bool`, true by default. It redirects another case of a page's literal segments to its file's spelling. See [options](options.md#routing) and [One URL per page](../guides/routing.md#one-url-per-page).

Like `Href`, `TrailingSlash` is in `Netjes`, which apps with implicit usings import everywhere. A file that also imports another namespace with a type named `TrailingSlash` gets CS0104. Qualify one of the two, or give one an alias:

```csharp
using NetjesTrailingSlash = Netjes.TrailingSlash;
```

## Telemetry and headers

### NetjesTelemetry

```csharp
public static class NetjesTelemetry
{
    public const string Name = "Netjes";
}
```

The name of Netjes's `ActivitySource` and `Meter`. Register it with OpenTelemetry:

```csharp
.WithTracing(t => t.AddSource(NetjesTelemetry.Name))
.WithMetrics(m => m.AddMeter(NetjesTelemetry.Name))
```

The spans and metrics are listed in [deployment](../guides/deployment.md#telemetry).

### NetjesHeaders

```csharp
public static class NetjesHeaders
{
    public const string Data = "X-Netjes-Data";
    public const string ServerTime = "X-Netjes-Now";
    public const string Parts = "X-Netjes-Parts";
    public const string Segments = "X-Netjes-Segments";
    public const string Antiforgery = "X-Netjes-Antiforgery";
    public const string Cookies = "X-Netjes-Cookies";
    public const string Redirected = "X-Netjes-Redirected";
    public const string Offline = "X-Netjes-Offline";
    public const string OfflineScope = "X-Netjes-Offline-Scope";
}
```

The headers between the client router and the server, for tests and proxies. A test requests a page payload with `request.Headers.Add(NetjesHeaders.Data, "1")`.

| Constant | What it is |
|---|---|
| `Data` | Sent by the client router to get the page payload as JSON instead of a document. |
| `ServerTime` | On client payloads: the server's clock in Unix milliseconds, also on output-cached ones. |
| `Segments` | Sent by the client router with the keys of the layouts it holds. |
| `Antiforgery` | `invalid` on the 400 a client's action call gets when its antiforgery token was refused. |
| `Cookies` | `changed` on the response to a client's action call or form post that set or deleted a cookie other than the antiforgery cookie. |
| `Redirected` | `1`, with `Data`, on the client router's request for the URL a redirect sent it to. Where no page answers that URL, the server answers `{ "kind": "document" }` without running the endpoint, and the router loads the URL as a document ([When the router hands over to the browser](../guides/routing.md#when-the-router-hands-over-to-the-browser)). |
| `Offline` | `1` on a page response a service worker may store. [`AvailableOffline()`](#availableoffline) lists which. |
| `OfflineScope` | The visitor a service worker keeps a page for: `anon`, a 22-character hash or `unknown`. Details below. |

`OfflineScope` is on every page the renderer writes while any endpoint is `AvailableOffline()`, and on none otherwise. That includes documents, payloads, and not-found and error pages, fresh or from the output cache. Its value is one of these:

- `anon`: the visitor is not signed in.
- 22 characters: base64url of a SHA-256 hash of the application's name and the user's identifier. The identifier is each identity's `ClaimTypes.NameIdentifier`, else its `sub`. The value is the same on every request and instance, and never shows the identifier.
- `unknown`: the authenticated identities carry no identifier, or disagree on it. A name alone is not unique.

Netjes sets it as the response starts, from the request's user as authentication and authorization left it. A page from the output cache therefore carries the current visitor's. It is not on a redirect (a loader's, a challenge's, or the one to a URL's own spelling), the client router's hand-off, static files or other endpoints' answers. A page that starts before authentication ran carries neither this header nor `Offline`.

## Images

### AddNetjesImageSource and IImageSource

```csharp
public static IServiceCollection AddNetjesImageSource(
    this IServiceCollection services, string prefix, string cacheNamespace, Func<IServiceProvider, IImageSource> factory);

namespace Netjes.Images;

public interface IImageSource
{
    ValueTask<ImageSourceResult> OpenAsync(PathString path, IServiceProvider services, CancellationToken cancellationToken);
}

public abstract record ImageSourceResult
{
    public sealed record Found(
        long Length, Func<string, CancellationToken, ValueTask<Stream?>> OpenReadAsync,
        string Version, ImageCut? Cut = null, IReadOnlyList<string>? CacheTags = null) : ImageSourceResult
    {
        public string? CachePartition { get; init; }
    }
    public sealed record NotFound : ImageSourceResult;
    public sealed record Moved(string Url) : ImageSourceResult;
}

public sealed record ImageCut(ImageCrop? Crop = null, ImageFocus? Focus = null);
public sealed record ImageCrop(double X, double Y, double Width, double Height);
public sealed record ImageFocus(double X, double Y);
```

Registers a public image source at a canonical, app-relative path prefix.

- The factory and `OpenAsync` use a dedicated service scope. It stays available to the stream opener and through disposal.
- The longest prefix on a case-sensitive segment boundary wins. The source receives the canonical remainder with a leading slash.
- Give separate registrations that share an output cache distinct `cacheNamespace` values.
- When one registration resolves distinct stores, set `CachePartition` to an ID from the resolved store, stable across aliases and replicas. For a single store, leave it unset.
- `OpenReadAsync` receives the exact `Version` the source resolved. Open that revision, or return null when it is gone. Change `Version` when the bytes or framing change.
- Honor the cancellation tokens during resolution, opening and reading. Cleanup that outlasts the response keeps its scope, slot and token, and holds neither the request nor the output-cache lock.
- A `Moved` URL stays below the same registration's prefix, without the app's base path. It goes out as a 308 with `public, max-age=60`, to the optimized variant.

See [public image sources](../guides/images.md#public-images-from-an-apps-file-store).

### IImageTransformer and its types

```csharp
namespace Netjes.Images;

public interface IImageTransformer
{
    ValueTask<ImageTransformResult> TransformAsync(
        ImageSource source, ImageRequest request, HttpContext http, CancellationToken cancellationToken = default);
}

public sealed record ImageRequest(int Width, int? Quality = null, string? Aspect = null, ImageCut? Cut = null);

public abstract record ImageTransformResult
{
    public sealed record Success(ProcessedImage Image) : ImageTransformResult;
    public sealed record Rejected(string Message) : ImageTransformResult;
    public sealed record Busy : ImageTransformResult;
}
```

`AddNetjes` registers it. Call it from an app endpoint outside output caching, after the endpoint has authorized access to the file. It validates the request against `Netjes:Images`, negotiates the format with `Accept` and uses the optimizer's limits and processor. It rejects SVG inputs whatever `AllowSvg` says, and sets no response headers. `Rejected` is a bad input or an image the processor refused. `Busy` means the queue is full.

For an `ImageSource source` the endpoint has read:

```csharp
var result = await transformer.TransformAsync(source, new ImageRequest(Width: 320), http, http.RequestAborted);
return result switch
{
    ImageTransformResult.Success ok => Results.File(ok.Image.Content.ToArray(), ok.Image.ContentType),
    ImageTransformResult.Rejected rejected => Results.BadRequest(rejected.Message),
    _ => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
};
```

See [private images](../guides/images.md#private-images).

### IImageProcessor and its types

```csharp
namespace Netjes.Images;

public interface IImageProcessor
{
    IReadOnlyList<string> OutputFormats { get; }
    bool Cuts => false;
    string CacheVersion => "";
    ValueTask<ProcessedImage> ProcessAsync(ImageSource source, ImageTransform transform, CancellationToken cancellationToken);
}

public sealed record ImageSource(ReadOnlyMemory<byte> Content, string ContentType);
public sealed record ImageTransform(int Width, int Quality, string? Format)
{
    public double? Aspect { get; init; }
    public ImageCut? Cut { get; init; }
}
public sealed record ProcessedImage(ReadOnlyMemory<byte> Content, string ContentType);
public sealed class ImageRejectedException(string message) : Exception(message);
public sealed class PassThroughImageProcessor : IImageProcessor;
```

The image endpoint and the transformer use the registered `IImageProcessor`, a singleton. Register your own to resize and encode differently.

- `OutputFormats`: the formats it can encode, preferred first (`image/webp`). The endpoint picks one the browser accepts.
- `ImageSource`: the original bytes and their detected format (`image/png`, `image/jpeg`, `image/gif`, `image/webp` or `image/avif`), whatever the file's extension or the remote `Content-Type` said.
- `ImageTransform`: one of the configured widths (never upscale past the source), the quality (1 to 100), and an output format from `OutputFormats`. `null` keeps the source's format.
- `Cuts`: advertises support for `ImageTransform.Aspect` (width divided by height) and `Cut` (fractions of the upright image). The default processor does not cut.
- `CacheVersion`: a stable version for registered-source cache keys and ETags. Change it when processor settings or behavior change without a new assembly version. SkiaSharp includes its pixel cap.
- `ProcessedImage`: the bytes to send and their media type.
- `ImageRejectedException`: throw it to refuse an image, such as one with too many pixels. The endpoint answers with its message: 400 for a local or registered image, 502 for a remote one.
- `PassThroughImageProcessor`: the default. It serves images unchanged, but cached.

### AddNetjesSkiaImages (Netjes.Images.SkiaSharp)

```csharp
public static IServiceCollection AddNetjesSkiaImages(this IServiceCollection services, Action<SkiaImageOptions>? configure = null)

namespace Netjes.Images.SkiaSharp;
public sealed class SkiaImageProcessor : IImageProcessor
{
    public SkiaImageProcessor(SkiaImageOptions options);
    public SkiaImageProcessor();
    public bool Cuts { get; }
    public string CacheVersion { get; }
}
```

`AddNetjesSkiaImages` replaces the image processor with `SkiaImageProcessor`, before or after `AddNetjes()`. See [images](../guides/images.md).

The processor:

- Resizes to the requested width, never larger than the source.
- Applies the EXIF orientation and any aspect cut.
- Decodes large JPEGs at a reduced size when there is no crop.
- Encodes WebP when the browser accepts it, else the source's format.
- Decodes PNG, JPEG and WebP only, and only bytes that start like the declared format.
- Refuses images whose header declares more than `SkiaImageOptions.MaxPixels` (default 40 million), and images it cannot decode.
- Passes GIF (which may be animated) and AVIF through unchanged.

`SkiaImageOptions.MaxConcurrency` (default: one per processor) caps how many images are processed at once.

## Rendering seams

### ISsrRenderer

```csharp
namespace Netjes.Rendering;

public interface ISsrRenderer
{
    Task<string> RenderAsync(string payloadJson, CancellationToken cancellationToken);
    Task<Stream> RenderStreamAsync(string payloadJson, SsrStreamOptions options, CancellationToken cancellationToken); // default: buffers RenderAsync
    Task ResolveAsync(string renderId, string id, string? valueJson, string? error, CancellationToken cancellationToken); // default: does nothing
}

public sealed record SsrStreamOptions(bool WaitForAll, string? RenderId = null);
```

`ISsrRenderer` renders a page payload (HTML-safe JSON) to an HTML document. The default is the sidecar pool. Register your own to replace server rendering. Tests do this to run without Node, and the sidecar then does not start. See [testing](../guides/testing.md#the-app-over-http).

- `RenderStreamAsync` streams the shell first, then each Suspense boundary as it resolves. It throws before returning if the shell fails. `WaitForAll` asks for the complete document (crawlers, export). `RenderId` is set when the payload has deferred values.
- `ResolveAsync` delivers a deferred value for a `RenderId`. An empty `error` is a failure whose message is withheld. Pass it on as it is, and the browser rejects the value with its own stand-in, marked `withheld`.

### SsrRenderException

```csharp
public sealed class SsrRenderException(string message, string? jsStack, Exception? inner = null) : Exception
{
    public string? JsStack { get; }
}
```

Thrown when server rendering fails in the Node sidecar, or the sidecar cannot be reached or takes too long. `JsStack` holds the JavaScript stack when there is one, and error pages show it in development.

## Endpoint metadata

```csharp
namespace Netjes.Routing;

public sealed class PageRouteMetadata
{
    public string Pattern { get; }
    public bool IsLoader { get; }
}

public sealed class CachedPageMetadata
{
    public TimeSpan Duration { get; }
    public IReadOnlyList<string> Tags { get; }
}

public sealed class OfflinePageMetadata;
```

Netjes puts these classes on endpoints. Read them to find the app's pages and loaders, as `netjes routes` does, and the settings `CachePage` was given. Their constructors are internal.

The `cached` field of `netjes routes --json` does not come from `CachedPageMetadata`. It is true under any output-cache policy. See [the route table](../guides/routing.md#the-route-table).

- `PageRouteMetadata` is on every endpoint that serves a page: the `GET` and `HEAD` endpoint of a page file or of `MapPageLoader`, and the `POST` endpoint of `MapPageAction`.
  - `Pattern` is the page's URL as its file names it, such as `/blog/[slug]`. For a page package's page it is the URL where the package is mounted, such as `/help/articles/[slug]`, as `netjes routes` lists it. It leaves out the prefix of a route group the endpoint is mapped in. The endpoint's own route pattern includes that prefix.
  - `IsLoader` is true on the endpoint `MapPageLoader` maps, and false on a page file's own endpoint (a page without a loader) and a page action's.
  - No other endpoint carries it: not the not-found fallback, a server action, a minimal API that returns `Page.Render`, `/_netjes/image`, or the `/sitemap.xml` of `MapSitemap`.
- `CachedPageMetadata` is on every endpoint `CachePage` is put on:
  - A page loader, each file page under `MapPages().CachePage(...)`, a minimal API that returns `Page.Render`, a route group's endpoints.
  - `Duration` and `Tags` are what `CachePage` was given, in the order given.
  - An endpoint output-cached without `CachePage` (`CacheOutput`, `[OutputCache]`, a base policy) carries none.
  - A `CacheOutput(...)` after `CachePage` on the same endpoint replaces the policy `CachePage` set. The metadata still holds what `CachePage` was given. See [caching](../guides/caching.md#under-any-output-caching).
- `OfflinePageMetadata` is on every endpoint [`AvailableOffline()`](#availableoffline) is put on, including the endpoints of a route group, a mount or `MapPages()`. It has no members.

Read them from `Endpoint.Metadata` once the app has started, through the [factory](../guides/testing.md#the-app-over-http) in a test or an injected `EndpointDataSource` in the app. For example, every cached page needs a tag:

```csharp
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Netjes.Routing;

public sealed class CachedPageTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public void EveryCachedPage_HasATagToRevalidateItBy()
    {
        foreach (var endpoint in app.Services.GetRequiredService<EndpointDataSource>().Endpoints)
        {
            if (endpoint.Metadata.GetMetadata<PageRouteMetadata>() is { } page
                && endpoint.Metadata.GetMetadata<CachedPageMetadata>() is { } cached)
            {
                Assert.True(cached.Tags.Count > 0, $"{page.Pattern} is cached for {cached.Duration} without a tag.");
            }
        }
    }
}
```

A page with a page action has two endpoints with the same `Pattern`, a `GET` one and the action's `POST` one. To count pages, take the endpoints whose `IHttpMethodMetadata` lists `GET`. Display names such as `Page /blog/[slug]` are not part of the API.

## Route errors

```csharp
namespace Netjes.Routing;

public sealed class RouteConflictException(string message) : Exception;
public sealed class InvalidPageFileException(string message) : Exception;
```

Netjes throws these when files in `app/` break the file conventions. The message names the files and the fix.

- `RouteConflictException` is thrown for:
  - Two pages of one shape, such as `app/[lang]/about/page.tsx` and `app/[slug]/about/page.tsx`.
  - Two files for one convention in one folder, such as `page.tsx` and `page.jsx`.
  - With [page packages](#page-packages) mounted:
    - An app page of the same shape as a package's page, thrown by `MapPages()`.
    - Two packages' pages of one shape.
    - Two sources' files for one convention in one folder.
    - Folders of two sources that differ only in case.
    - An `Override` that fits no page of the package. See [PagePackageBuilder](#pagepackagebuilder).

  Pages that only overlap, such as `[id]` next to `[...rest]`, get a [route warning](../guides/routing.md#two-pages-that-match-the-same-urls) instead.
- `InvalidPageFileException` is thrown for a file name the conventions do not allow. Examples are a catch-all that is not the last segment, a `global-error` file below the app root, and a `route.ts` file. `UseNetjes` also throws it for page files in a `pages/` folder. See [Routing](../guides/routing.md#what-is-not-there).

`MapPages` reads the routes as the app starts: from `app/` in development, from the client build's manifest in production. Either exception stops the app there, and a test that starts the app catches it by type. When a file changes while the development server runs, Netjes logs the error and keeps the previous routes.

The route table built from `app/` is not part of the API. A tool that needs the routes runs `netjes routes --json`, see [the netjes command](cli.md#netjes-routes). App code and tests read pages from their endpoints, see [endpoint metadata](#endpoint-metadata).
