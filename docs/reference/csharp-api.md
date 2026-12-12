# C# API

The public API of the `Netjes` and `Netjes.Images.SkiaSharp` NuGet packages: every public type and extension method, grouped by purpose, with its signature and behaviour. The guides show how the pieces fit together; options are in the [options reference](options.md).

Extension methods live in the namespaces of what they extend, which a web project already imports: `Microsoft.AspNetCore.Builder` (`UseNetjes`, `MapPages`, `MapPageLoader`, ...), `Microsoft.Extensions.DependencyInjection` (`AddNetjes`, ...), `Microsoft.Extensions.Hosting` and `Microsoft.AspNetCore.Http`; the sitemap's are in `Netjes`. The types are in `Netjes`, `Netjes.Images`, `Netjes.Images.SkiaSharp`, `Netjes.Rendering` and `Netjes.Routing`. The package's build targets import `Netjes` into a project that references the package when implicit usings are on. A test project that references the app's project gets the types but not the targets, so add `<Using Include="Netjes" />` to it, as a new app's test project does.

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

Registers Netjes: options bound from the `Netjes` configuration section and then `configure`, and validated when first read and as the host starts (a `NoReloadCookies` entry that is neither a cookie name nor a prefix that ends in `*` throws `OptionsValidationException`, naming it), antiforgery, the sidecar pool, the renderer, type generation, the route warnings, the export command, draft mode, the image endpoint's services and the output-cache rules for pages. Pair it with `UseNetjes()` and `MapPages()`:

```csharp
builder.Services.AddNetjes();
var app = builder.Build();
app.UseNetjes();
app.MapPages();
```

### UseNetjes

```csharp
public static IApplicationBuilder UseNetjes(this IApplicationBuilder app)
```

Adds static files (`public/` and the [metadata files](../guides/metadata.md#icons-and-the-manifest) at the root of `app/`, by their names only, in development; the client build in production, with `immutable` caching for the hashed files in `/assets` and Vite's `.vite/` folder never served), routing, and the middleware that renders the nearest `error.tsx` for exceptions and empty error responses of pages. It also stamps every client payload with the server's clock (`X-Netjes-Now`), and adds `X-Content-Type-Options: nosniff` to every response that passes through it, unless the response has that header when it starts or `Netjes:SecurityHeaders:Enabled` is false ([security](../guides/security.md#security-headers)). Last, after routing, it answers a `GET` or `HEAD` for a page in another case of the literal segments its file names with a 308 to the file's spelling (a client navigation gets a redirect payload), as `RedirectLiteralCase` (on by default) asks, and does the same for the `/robots.txt` and `/sitemap.xml` that `MapRobotsTxt` and `MapSitemap` serve. When `TrailingSlash` is `Never`, it answers one with a trailing slash in the same way, whether or not `RedirectLiteralCase` is on ([One URL per page](../guides/routing.md#one-url-per-page)). Call it before authentication and before `UseOutputCache()`, which then never stores a spelling these settings redirect: another case of a literal segment, and under `Never` a trailing slash. A server action that fails without JavaScript renders its form's page by running the pipeline again from here, so middleware registered before `UseNetjes()` does not run for that render. In production it reads the client build's manifest, and throws when it is missing, saying what to run: an app that does not catch it logs that in one line and exits with code 1. It also stops an app with Next.js pages router files in a `pages/` folder, naming the `app/` file to move each one to, and the API routes in `pages/api/` to map as minimal API endpoints ([Routing](../guides/routing.md#what-is-not-there)).

`UseNetjes` also gives every `text/event-stream` response that passes through it, whoever writes it, `X-Accel-Buffering: no` unless it has a value of its own, and `no-transform` in its `Cache-Control` ([Streamed responses through proxies](../guides/deployment.md#streamed-responses-through-proxies)).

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

Register it on the same builder as `UseNetjes()`. For a `GET` or `HEAD`, the handlers run in registration order at a Netjes not-found endpoint, at the end of the pipeline if no endpoint matched, or after a page loader itself returns `Page.NotFound()` and endpoint filters leave it not-found. They receive the current `HttpContext`, with the visitor's path and query and the app's base path. Use `RequestServices` for scoped services and `RequestAborted` for cancellation. Return `null` to pass without writing to the response.

`Redirect` accepts a trusted root-relative path or an explicit absolute HTTP(S) URL without credentials. Netjes prepends the escaped base path to a root-relative path unless the destination already includes it. The status must be 301, 302 or 308. Netjes checks its own same-origin spelling and locale redirects for every supported locale and the default without a cookie. The handler's answer counts as a pass if any checked chain could return to the same address or reach eight hops. Case and escapes in route values can still distinguish destinations. `Gone` sends an empty 410 that status-code pages do not rewrite. Neither answer is cached by default; `allowCaching: true` lets the app's existing cache rules apply. See [Error handling](../error-handling.md).

### MapPages

```csharp
public static IEndpointConventionBuilder MapPages(this IEndpointRouteBuilder endpoints)
```

Maps every page file that has no `MapPageLoader`, a lowest-priority fallback that renders the not-found page (below a page package's mount, [the mount's](#mappagepackage)), the image endpoint (`/_netjes/image`, for `GET` and `HEAD`), the antiforgery token endpoint (`/_netjes/antiforgery`, for `GET` only), and with `CollectWebVitals` the vitals endpoint (`/_netjes/vitals`). Conventions on the result, such as `RequireAuthorization()` or `CachePage(...)`, apply to all the file pages, the file pages of mounted [page packages](#page-packages) too, after their mount's. The fallback gets none of them, so they never challenge an unknown URL (a fallback policy covers the fallback, as every endpoint without authorization metadata; below a page package's mount, [`ConfigureNotFound`](#pagepackagebuilder) gives the unknown URLs an endpoint with conventions of their own), but their authorization guards the layout loaders around its not-found page, and around the 401 and 403 pages of the visitors it refuses: such a visitor gets the page without running any ([ADR 0053](../decisions/0053-an-unknown-url-stays-a-404-and-runs-only-the-layout-loaders-the-visitor-may-see.md), [ADR 0054](../decisions/0054-layout-loaders-around-404-and-error-pages-are-judged-as-the-middleware-judges-their-pages.md)). It reads the routes as the app starts, so files in `app/` that break the file conventions stop the app there, and so does an app page of the same shape as a mounted package's page ([Route errors](#route-errors)). Mount page packages before it.

Block a signed-out visitor from every file page: `app.MapPages().RequireAuthorization();`.

### AddNetjes (health checks)

```csharp
public static IHealthChecksBuilder AddNetjes(this IHealthChecksBuilder builder)
```

Adds a health check named `netjes` for the Node processes: Healthy when all are ready, Degraded while some restart, Unhealthy when none is ready. A process counts as restarting from the moment it is taken out: when it exits, and in production also when it stops answering. See [deployment](../guides/deployment.md#health-checks).

### GetNetjesCommand

```csharp
public static string? GetNetjesCommand(this IHost host)
```

The `netjes` CLI command this run of the app is for (`generate`, `routes` or `export`), or `null` for an ordinary run. `generate` and `routes` answer no requests, so skip the startup work they do not need: `if (app.GetNetjesCommand() is null) await SeedAsync(app.Services);`. `export` requests every page and each endpoint marked `.IncludeInExport()`, so it needs what they need.

## Pages and loaders

### MapPageLoader

```csharp
public static RouteHandlerBuilder MapPageLoader(this IEndpointRouteBuilder endpoints, string pattern, Delegate loader)
```

The C# loader of a page, in place of a server component or `getServerSideProps`. `pattern` is the page's URL in file syntax (`/blog/[slug]`) and must match a page file; otherwise it throws, naming the file it expected and the pages there are. The endpoint answers `GET` and `HEAD` at the page's URL, below the prefix of a route group it is mapped in (`app.MapGroup("/{tenant}")`), whose route parameters it binds as it binds the page's own. The delegate binds like a minimal API `GET` handler (route values, the query string, services, `HttpContext`, `ClaimsPrincipal`, `CancellationToken`, no request body) and returns a `PageResult` or `PageResult<T>`; its return type names the props type for the generated TypeScript. A parameter minimal APIs cannot bind, such as a complex type that is not a registered service and has no `[AsParameters]`, throws here, naming the page, the parameter and the fixes, and so does one that reads the request body (`[FromBody]`, `[FromForm]`, `IFormFile`, `IFormFileCollection`, `IFormCollection`), which a navigation does not have, or an `IEnumerable<int>`, which minimal APIs would take from services and not from the query string, as `int[]` is, or a type that adds accepts metadata (`IAcceptsMetadata`) for itself, with which routing would match the page only for requests with that Content-Type and no navigation would reach it ([binding](../guides/data-loading.md#binding)). The result is a `RouteHandlerBuilder`, so `RequireAuthorization()`, `CachePage()`, `CacheOutput()`, filters and metadata work as on any endpoint, except accepts metadata (`.Accepts<T>()`), which would keep navigations from the page in the same way. Conventions of layout loaders above the page apply to it too, also those of a page package's layout mounted after the call. See [data loading](../guides/data-loading.md).

On the `PagePackageBuilder` of a [page package's mount](#pagepackagebuilder), `pattern` is the page's URL below the mount (`/articles/[slug]`, and `/` for the mount's own page), and the page is one of the package's, or an app page that replaces one with `Override`. The endpoint answers at the page's URL where the package is mounted (`/help/articles/[slug]`), gets the mount's conventions before its own, and binds the mount's route values as well (`tenant` under `/[tenant]/help`). Called on the app for a package's page, or for one an override replaced, it throws, naming the mount; called on a mount for an app page, or for a page of a package mounted inside it, it throws too. On a `MapGroup` made from a mount it throws, since it would map at the wrong URL.

### MapLayoutLoader

```csharp
public static LayoutLoaderBuilder MapLayoutLoader(this IEndpointRouteBuilder endpoints, string segment, Delegate loader)
```

The C# loader of a `layout.tsx`: its props reach the layout component next to `children` and `params`. `segment` is the layout's URL (`/dashboard`, `/[team]`) or, when route groups share a URL, its folder (`app/(shop)`); it throws when no layout or several match. The loader binds like a minimal API `GET` handler, from the route values of the layout's own URL, the query string and services, with no inferred body; a parameter it cannot bind, such as a `[FromRoute]` naming a route value outside the layout's URL, a complex type that is not a registered service and does not bind itself, one that reads the request body (`[FromBody]`, `[FromForm]`, `IFormFile`, `IFormFileCollection`, `IFormCollection`), or an `IEnumerable<int>`, which minimal APIs would take from services, throws here, naming the layout ([what a layout loader binds](../guides/data-loading.md#what-a-layout-loader-binds)). It runs before the page renders, outermost layout first, and is skipped on client navigations while its route values and the user stay the same. `NotFound`, `Forbidden` and `Unauthorized` render the boundary above the layout; `Redirect` redirects the page. Conventions on the result, such as `RequireAuthorization()`, apply to every page below the layout. Access checks on route values deeper than the layout's URL belong in the page's loader. Mapping a second loader for one layout throws.

On a page package's mount, `segment` is the layout's folder in the package, its pages folder first (`app`, `app/(center)`), or its URL below the mount (`/`), and the layout is one of the package's. It is the layout of the merged folder (`app/help/(center)`), so the conventions on the result apply to every page below it, the app's own pages in that folder included (`app/help/(center)/shortcuts/page.tsx`); the mount's own conventions do not reach it. Called on the app for a package's layout it throws, naming the mount, and called on a mount for an app layout it throws too.

### LayoutLoaderBuilder

```csharp
public sealed class LayoutLoaderBuilder : IEndpointConventionBuilder
{
    public void Add(Action<EndpointBuilder> convention);
    public void Finally(Action<EndpointBuilder> finallyConvention);
}
```

What `MapLayoutLoader` returns. Each convention is applied to the layout loader and to every page endpoint below the layout, so `RequireAuthorization()` on it protects the whole section before any loader runs. A page that renders inside the layout for a user no page endpoint has let in (the 404 for an unknown URL, the status and error pages of the fallback and of a server action, a minimal API's `Page.NotFound()` or `Page.Forbidden()`, a page's 401 and 403 pages, and its status and error pages from before its authorization ran) authorizes the loader before it runs too, as the pages in its folder would be, a page with a loader (which carries none of `MapPages()`'s conventions) and a file page alike, and a user it refuses gets that page inside the layouts above, with the same status.

### MapPageAction

```csharp
public static RouteHandlerBuilder MapPageAction(this IEndpointRouteBuilder endpoints, string pattern, Delegate action)
```

A `POST` handler at a page's URL, for `<Form method="post">` on that page, with or without JavaScript. Bind fields with `[FromForm]`; a delegate minimal APIs cannot bind, such as one with two inferred bodies, throws here, naming the page ([page actions](../guides/actions-and-forms.md#page-actions)), and so does a `[FromForm]` input with several public constructors or none, or an abstract or interface type, which form binding never builds. Return `Page.Redirect(...)` after a change, or `Page.Props(...)` (often `.WithStatus(422)`) to render the page again, with errors you put in the props. Before the delegate runs, the DataAnnotations of its inputs, and then `IValidatableObject`, are checked as for `MapAction`, with or without `AddValidation()`; a failure renders the page again from its loader with status 422, and the page reads the errors and the declared fields' values with `usePageActionState()` ([validation in page actions](../guides/actions-and-forms.md#validation-in-page-actions)). An attribute that cannot be read throws here. A `[FromForm]` input is never `null` unless the parameter is declared nullable: a post with none of its fields gets an empty input, checked like any other. It always requires a valid antiforgery token, also when it binds no form fields, and a same-origin request, so `app.UseAntiforgery()` must be in the pipeline. `.DisableAntiforgery()` turns off both, for a form another site posts back. The server's request size limit applies, not `ActionBodySizeLimit`. A post from the client router whose response sets or deletes a cookie is marked `X-Netjes-Cookies: changed`, unless the only cookies are the antiforgery cookie and those `NoReloadCookies` names or covers by a prefix. See [actions and forms](../guides/actions-and-forms.md). On a page package's mount, and for a package's page on the app, it follows the rules of `MapPageLoader`.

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

Results for page loaders, layout loaders and page actions, and the answers of an authentication event and a rate limiter's refusal.

| Member | What it does |
|---|---|
| `Props(props)` | Render the endpoint's page with these props. The result is typed by them, so the loader's inferred return type names the props for the generated TypeScript and for tests (`result.Props`). Only in endpoints mapped with `MapPageLoader` or `MapPageAction`; it throws elsewhere. |
| `Props()` | The same without props (`{}`). |
| `Render(pattern, props)` | Render the page for `pattern` (`/blog/[slug]`) from any endpoint, such as a minimal API. The page's layout loaders run under that endpoint's authorization, not the page's: give the endpoint the authorization the page has ([Security](../guides/security.md#layout-loaders-around-404-and-error-pages)). |
| `NotFound()` | Render the nearest `not-found.tsx`, inside the layouts above it, else the root not-found page, with status 404. From an app page whose folders do not reach a page package's mount that the URL is below, such as a catch-all, the mount's, unless the page's own is at the mount's URL or below it ([MapPagePackage](#mappagepackage)). |
| `Forbidden()` | Render the nearest `forbidden.tsx`, else the error page, with status 403. |
| `Unauthorized()` | Render the nearest `unauthorized.tsx`, else the error page, with status 401. |
| `Redirect(location, permanent)` | Redirect: 307 (308 when `permanent`) for `GET` and `HEAD`, 303 after a `POST`. The client router follows it without a full page load, and loads a URL of the app that no page answers, such as a file, as a document, once. Accepts relative URLs and `http`/`https` URLs, and throws for any other scheme and for a `%` before the first `:` or `/`. |
| `LocalRedirect(location, permanent)` | Like `Redirect`, but throws unless `location` is a path on this site. Use it for URLs that come from the request, such as a `returnUrl`. |
| `IsLocalUrl(url)` | Whether `url` is a path on this site by ASP.NET Core's rules (`/path`, not `//host` or `/\host`), after dropping what browsers drop. Check a `returnUrl` with it and fall back instead of throwing. |
| `Defer(task)` | A prop that is still being computed: the page renders without waiting, and the task's result streams to it when it completes. Read it with `use()` inside a Suspense boundary. |
| `Defer(load)` | The same, with the work started once the page's payload is written, in a DI scope of its own: for work that needs scoped services such as a `DbContext`. |
| `RedirectToSignIn(context, path, returnUrlParameter)` | For an authentication event, such as cookie authentication's `OnRedirectToLogin`: sends the visitor to the sign-in page at `path` (a path on this site without the base path, with or without a query), with the request's path and query as `returnUrl` (or `returnUrlParameter`). A document gets a redirect, 307 or 303 after a form post, and a client navigation a redirect payload the router follows. A call to a server action, or any other request below `/_netjes`, gets an empty 401, which Netjes answers with a failure (a `ServerActionError` in the browser) or the 401 page. The URL to come back to has no base path, is encoded as the browser sent it, and is left out when it is not a local URL. The answer goes out `Cache-Control: no-store, private`, and the output cache does not store it. Throws `ArgumentException` for a `path` that is not a local URL ([Sending a visitor to sign in](../guides/security.md#sending-a-visitor-to-sign-in)). |
| `TooManyRequests(context, message)` | For the rate limiter's `OnRejected`, or a policy's: answers with status 429, `Retry-After` from the lease and `Cache-Control: no-store`. A page action's post gets its page again from its loader, with and without JavaScript, and `usePageActionState()` reports status 429 with `message` (default "Too many requests. Try again later.") under `""` and the fields the action declares, never a secret; a server action's form posted without JavaScript gets the page it was posted from again, for `useAction`; a script's call to a server action gets a failure with status 429 and the message. A post is handed back only when it passes the action's origin and antiforgery checks; any other request gets an empty 429, which Netjes answers with the error page or a failure ([Rate limits](../guides/actions-and-forms.md#rate-limits)). |

See [rendering and streaming](../guides/rendering-and-streaming.md#slow-data-with-pagedefer) for `Defer`.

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

- `WithStatus(statusCode)` renders with another status, such as 422 when a page action renders the form again with errors.
- `WithMetadata(metadata)` sets the title, description, Open Graph and other head tags from C#, merged over the metadata the page and layout files export (layout title templates still apply), like `generateMetadata`. See [metadata](../guides/metadata.md).
- `WithCacheTags(tags)` adds tags to the output-cache entry for a props result, such as `Page.Props(...)` in a page or layout loader or `Page.Render(...)` in an endpoint. Calls accumulate and compose with `WithMetadata`, `WithQuery` and `WithStatus`. Redirect and other non-props results ignore these tags. To tag a cacheable redirect, inject [`IPageCacheTags`](#ipagecachetags) in the loader and call `Add` before returning the redirect. A client-navigation redirect can be cached as a 200 payload.
- `WithQuery(queryKey, data)` seeds the page's TanStack Query cache: `useQuery` with that key renders `data` on the server and on the first render in the browser, without fetching. It is fetched again once stale (`staleTime`, one minute by default), and data the browser fetched more recently is kept. It throws for an empty key; chain it for several queries.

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

What `Page.Props(props)` returns. Every untyped result converts to it, so one loader can return the page or `NotFound()`, `Redirect(...)` and the rest, and its inferred return type is still `PageResult<TProps>`. `Props` holds the props when the result renders the page, and is `null` for a redirect, not-found or status result.

### NoProps

```csharp
public sealed record NoProps;
```

The props type of `Page.Props()`, serialized as `{}`.

### Deferred&lt;T&gt;

```csharp
public sealed class Deferred<T>;
```

The type of a `Page.Defer` prop. Declare props with it (`Deferred<IReadOnlyList<Comment>> Comments`); the generated TypeScript types it as a `deferred()` schema. It serializes as a placeholder, and only inside page and layout props.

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

A link in props, to one of the app's pages or to another site: a root-relative URL without the base path (`/blog/hello`, `/docs/guides/caching#keys`), a query or a fragment of the page on screen (`?page=2`, `#top`), or an `http:`, `https:`, `mailto:` or `tel:` URL. The generated TypeScript types a property of this type as the `Href` schema, which checks it against the app's pages where the props are parsed, so a component passes it to `<Link>` without `Href.parse` or a cast ([Links from C#](../guides/data-loading.md#links-from-c)). `Href?`, lists, dictionaries and `Deferred<Href>` are generated as `Href.nullable()`, `z.array(Href)`, `z.record(z.string(), Href)` and `deferred(Href)`.

- `new Href(url)` throws `ArgumentException` for a URL that starts with none of `/`, `?`, `#`, `http:`, `https:`, `mailto:` and `tel:` (the schemes in any case); starts with `//` or `/\`, which browsers read as another host; holds an ASCII control character, such as a tab or a newline, which browsers drop (`/\t/evil.example` goes to `evil.example`); or starts or ends with a space. It throws `ArgumentNullException` for `null`. `TryCreate` checks the same and returns `false`, with `href` set to `null`, where the constructor would throw.
- C# checks the shape of the URL, not whether it is a page: `/llms.txt` and a URL that already has the base path are valid here. Where the props are parsed, on the server and in the browser, a root-relative `Href` that no page serves fails the parse with `Invalid props: …` (`Invalid layout props: …` or `Invalid shared props: …` for those), which goes to the nearest error boundary. A server render answers that with status 500 only when the component that parses is outside every Suspense boundary; under one, such as a `loading.tsx`, the document goes out with the loader's status and that boundary's fallback, and the error page shows once the parse fails in the browser. Make an `Href` only of a URL the code knows to be a page; a link to an endpoint or a file stays a `string`.
- It has no base path: the client router adds the app's, as it does for every root-relative link. `LinkGenerator`'s overloads that take an `HttpContext` add the request's base path, so pass them `pathBase: PathString.Empty` for a URL that goes into an `Href`.
- JSON holds it as a plain string, in props and in any other JSON written with the app's options: the type names its converter, `HrefJsonConverter`, which is public so that a System.Text.Json source-generated context (`JsonSerializerContext`) in the app can create it too. Reading a string without that shape, or a number, an object or an array, throws `JsonException` (`null` reads as `null`), so a minimal API answers a JSON request body that holds one with 400.
- Minimal APIs bind no query value, route value or header to it: it has no conversion from `string`, no `TryParse` and no `BindAsync`. The constructor's parameter, `url`, matches no property, so `[AsParameters]` refuses the type as well, and a loader parameter of type `Href`, with or without `[AsParameters]`, stops the app at startup. Form binding builds one from a field named after the constructor's parameter (`next.url` for a property `Next`), checked for its shape only, so any `https:` URL fills it, and never from the field of the property's own name (`next`), which leaves an `init` property `null` and fails a positional record's post with 400. Keep `Href` out of `[FromForm]` inputs and take a `string`. A URL from the request, such as a `returnUrl`, stays a `string`: check it with `Page.IsLocalUrl` and redirect with `Page.LocalRedirect`.
- Two values are equal when their URLs are the same, character by character. `Value` and `ToString()` return the URL, and an `Href` converts to `string` wherever one is expected.

The name is in `Netjes`, which apps with implicit usings import everywhere: a file that also imports another namespace with a type named `Href` gets CS0104 for it. Qualify one of the two, or give one an alias (`using SiteHref = MyCms.Href;`).

## Page packages

A page package is a NuGet package and an npm package of one version that bring pages, layouts and boundaries, which an app mounts at a prefix. The npm half is listed in `netjes({ packages })` in `vite.config.ts` ([Vite plugin](vite-plugin.md#page-packages)); the C# half holds a `PagePackage` and an extension that mounts it.

### MapPagePackage

```csharp
public static PagePackageBuilder MapPagePackage(this IEndpointRouteBuilder endpoints, PagePackage package, string prefix)
```

Mounts the package's pages folder at `prefix`, in folder syntax: `/help`, `/(marketing)/help`, `/support/(desk)/help`, `/[tenant]/help` or `/`. Its segments are literal URL segments, `[name]` values and `(group)` route groups; a catch-all, an `@slot`, a `_private` folder, an intercepting folder, `.`, `..`, `%`, `\` and an empty segment throw `ArgumentException`. The package's files merge into the app's route table by folder, under the prefix's folders: its `layout.tsx` at the mount wraps the app's own pages in that folder too, and its route group `(center)` wraps the app's pages in `app/help/(center)/`. The URLs leave out the groups, as for the app's own folders. Each of its files has an id of its npm name, its pages folder and its path there, such as `@netjes-examples/help-center/app/contact/page.tsx`, which is what the payload's `page`, errors, `netjes routes` and telemetry name.

In development and in the `generate` and `routes` commands, the package is found in `node_modules` of the app or a folder above it, with a workspace link resolved, and a file added to it is routed without a restart. In production it comes from the client build's record, `dist/client/.vite/netjes.json`, which names each file's chunk in the manifest; the record is published with the manifest and, like it, never served or exported. These stop the app in one line (`NetjesStartupException`):

- `'@netjes-examples/help-center' is mounted but not installed: npm install @netjes-examples/help-center@1.2.0`, with the version of the C# half;
- `'@netjes-examples/help-center' is mounted but not in the client build: add it to netjes({ packages }) in vite.config.ts and build again`;
- a package whose `package.json` is not JSON or has no `netjes` field or no `peerDependencies.netjes`, whose `pages`, `sources` or `css` leaves the package (`..`, a leading `/`, a drive letter or `\`), or that has no pages folder (`app`, unless `pages` names another), as the Vite plugin refuses them;
- a file in the record without a chunk in the manifest;
- `@netjes-examples/help-center is 1.2.0 on npm and Netjes.Examples.HelpCenter is 1.1.0 on NuGet: install one version of both`: the two halves are two versions. The NuGet half is named by the `nuget` in the npm half's `netjes` field, or else by its assembly;
- `@netjes-examples/help-center 1.2.0 supports Netjes ^0.0.4; this app runs Netjes 0.0.5`: the npm half's `peerDependencies.netjes` leaves out the running Netjes, whose informational version is compared without its `+` suffix. The range is read as npm and the Vite plugin read it: `^0.0.4` holds 0.0.4 alone, a prerelease is in a range only when the range names a prerelease of that version, and a range that is none holds no version.

The checks run in that order, before the package's files are scanned. An app run as its own program (`dotnet run`, the netjes CLI) logs the line as one critical entry and exits with code 1, as for a missing build; a test host's start throws it.

A file of the package that the conventions refuse, such as a `global-error` or a `route.ts`, and a conflict with another package or between two packages' layouts in one folder, throw here ([Route errors](#route-errors)). An app page of the same shape as one of the package's pages is held until `MapPages()`, which throws it, and so do `MapPageLoader` and `MapLayoutLoader` for that page's URL. Call it on the app, before `MapPages()` and once per package: inside a `MapGroup`, after `MapPages()` and for a package mounted already, it throws `InvalidOperationException`.

An unknown URL below the mount renders the not-found of the mount's folder, inside the layouts there: the package's own `not-found.tsx` inside its layout and the app's layouts above the mount, or else the nearest not-found above, with status 404. So does `Page.NotFound()` from an app page whose folders do not reach the mount, such as `app/[[...slug]]/page.tsx`, unless the page's own nearest not-found is at the mount's URL or below it, such as `app/(x)/help/not-found.tsx` under a mount at `/help`; a page inside the mount's folder renders its own nearest not-found, as every page does. A URL is below the mount when its path, below the base path, starts with the segments of the prefix's URL, literals in any case: `/HELP/nope` is below `/help`, and `/helpx/nope`, `/help%2Fnope` and `/help%5Cnope` are not. With a mount inside another (`/a/(g)/b` inside `/a`), the deepest one the URL is below takes it. A mount at the root URL (`/`, `/(site)`) leaves unknown URLs, the exported `404.html` included, to the app's `not-found.tsx`, which is at that URL too; in an app without one, the mount's renders. The prefix's values are route values there, as for the package's own pages, so the layout loaders bind them (`tenant` under `/[tenant]/help`), and the payload's `params` and `mounts` hold them. The fallback endpoint carries no layout loader's authorization, none of the mount's conventions and none of `MapPages()`'s, and a catch-all's endpoint only those of its own folders. So before anything loads, each layout loader on the way to the mount is authorized (on the fallback, under `MapPages()`'s authorization too), and so is each folder there that holds a package's files, under that package's mount's conventions (`RequireAuthorization()` on the mount). From the first one the user fails, nothing loads or renders, and the nearest not-found above it renders instead: a visitor refused there never runs the layout loaders from that folder down, and gets a 404, not a 401 or 403, unless a fallback policy challenges them on the unknown URL first (`ConfigureNotFound` on the mount, below, decides that for the URLs below it). The layout loaders that run do so for the user a page in the deepest folder the visitor passed would have: the policies of the layout loaders and mounts on the way, and `MapPages()`'s once a layout loader was judged with them, go through the app's `IPolicyEvaluator`, which authenticates the schemes they name, and that user stays on the request, as the authorization middleware leaves it for a page. The segment keys and the antiforgery token are built for it as well. Where those policies name no scheme, the request's user stays ([ADR 0059](../decisions/0059-a-not-founds-layout-loaders-run-for-the-user-their-policies-sign-in.md)).

### PagePackageBuilder

```csharp
namespace Netjes.Routing;

public sealed class PagePackageBuilder : IEndpointRouteBuilder, IEndpointConventionBuilder
{
    public PagePackageMount Mount { get; }
    public PagePackageBuilder Override(string pattern);
    public PagePackageBuilder WriteTypes(string path);
    public PagePackageBuilder AddTypeScriptExport(string group, string key, IReadOnlyDictionary<string, Type> slots);
    public PagePackageBuilder AddTypeScriptExport(string group, string key, IReadOnlyDictionary<string, Type> slots, bool appOnly);
    public PagePackageBuilder ConfigureNotFound(Action<IEndpointConventionBuilder> configure);
}
```

What `MapPagePackage` returns, for the package's extension to map through: `MapHelpCenter(this IEndpointRouteBuilder app, string prefix = "/help")` calls `app.MapPagePackage(Package, prefix)`, maps through the result and returns it. A minimal API endpoint mapped on it (`MapGet`, `MapPost`) maps below the mount's URL. Netjes's own extensions are scoped to the mount:

- `MapPageLoader` and `MapPageAction` take a pattern below the mount (`/articles/[slug]`, `/` for its own page) and map at the page's URL where the package is mounted, for the package's own pages only ([MapPageLoader](#mappageloader));
- `MapLayoutLoader` takes the layout's folder in the package (`app/(center)`) or its URL below the mount, for the package's own layouts only ([MapLayoutLoader](#maplayoutloader));
- `MapAction` maps at `/_netjes/actions/{name}`, as on the app, and the package owns the name ([MapAction](#mapaction)).

On a `MapGroup` made from the mount, these four throw, naming the mount. The app's own extensions refuse the package's pages and layouts the same way.

Conventions on it, such as `RequireAuthorization()`, `ExcludeFromExport()` and `ExcludeFromSitemap()`, apply to the package's own endpoints: its file pages, its loaders, page actions and server actions, and the endpoints mapped through it. They do not reach the app's own pages under the prefix, nor a layout loader mapped through the mount, which keeps its own conventions and gives those to the pages below its layout; an app layout loader above the app's pages protects them, and an app layout loader above the mount protects the package's pages as well. So an app page in one of the package's folders renders the package's layouts, and runs their loaders, for every visitor the page lets in, whatever the mount's conventions. Where a page refuses a visitor whom the mount's conventions refuse too, they decide how much of the package renders: the page's 401 or 403 stops at the package's first folder on the way, whose boundary renders without its layout, and a 404 below the mount renders the nearest not-found above that folder ([MapPagePackage](#mappagepackage)), so no layout loader of the package runs for them.

`Override(pattern)` replaces the package's page at `pattern` with the app's page in the same folder of the merged tree: `.Override("/help/contact")` renders `app/help/contact/page.tsx` in place of the package's `contact/page.tsx`. `pattern` is the page's URL as the app links to it, below the mount; it is matched by shape, literals in any case and one trailing slash left out (`/HELP/Contact/` is `/help/contact`), and it names the parameters as both pages do. The app's page renders with the package's loader and page action, and keeps the conventions of the mount and of the layout loaders above the package's page; the app maps no loader or page action of its own for it: `MapPageLoader` and `MapPageAction` on the app throw for it, and `Override` throws when the app mapped one of them for the page before the mount. Call it before `MapPages()`, before or after the package's extension has mapped the page's loader. It throws `ArgumentException` for a pattern that is no URL pattern (no leading `/`, a `\`, a `%`, `.`, `..` or an empty segment) or is not below the mount, `RouteConflictException` when the package has no page there, the app has none there, their parameters are named otherwise, the app's page is outside a folder whose files wrap the package's, or the page is another package's, and `InvalidOperationException` after `MapPages()` and for a page the app maps a loader or page action for. Without an override, an app page of the same shape as a package's page stops `MapPages()`.

`WriteTypes(path)` writes the package's own generated file at `path`, relative to the app's root as `TypesFile` is: `.WriteTypes("../HelpCenter/generated/netjes.ts")`, in the app the package is developed in. The file holds the zod schemas of what the package maps through its mount (its loaders, page actions, layout loaders, server actions and endpoints) and its typed routes, all below the mount and without the prefix's parameters, so it is the same wherever an app mounts the package, and the package ships it ([The generated module](react-api.md#a-page-packages-file)). It is written with the app's own file, when the app starts in Development and by `netjes generate`, and `netjes generate --check` checks it next to that file ([netjes generate](cli.md#netjes-generate)); with `TypesFile` set to `null`, as a test host sets it, neither is written. The app's own file routes the package's pages but holds none of its schemas, except those of its exports (`AddTypeScriptExport`, below). An empty `path`, the app's own file and another package's file throw `ArgumentException`.

`AddTypeScriptExport(group, key, slots)` adds an entry to an export of the package's own, in the app's generated file and in the package's, for schemas that the app's code and the package's both read by key, such as the props of each kind of block a package stores and the app's pages render too: `.AddTypeScriptExport("blocks", "hero", new Dictionary<string, Type> { ["props"] = typeof(HeroBlock) })` writes `export const blocks = { "hero": { "props": HeroBlock } } as const;` with the zod schema of each slot's type ([Schemas the app reads too](../guides/page-packages.md#schemas-the-app-reads-too)). Entries are in ordinal order of their keys, slots of their names, and both are quoted. The package owns the export. These throw at startup:

- `ArgumentException`: a `group` that is no JavaScript identifier of ASCII letters, digits, `_` and `$`, a reserved word of a JavaScript module (`class`, `default`, `await`, `let`, `eval`, ...), or a name a page package's generated file declares or imports (`pages`, `layouts`, `serverActions`, `Href`, `route`, `Link`, `useRouter`, `MountHref`, `z`, ...); a `key` or slot name `__proto__`, which an object literal takes for its prototype, or one with half a surrogate pair, which a JSON string writes as U+FFFD; a slot without a type, or of a type no value has: an open generic type, a by-ref type, a pointer or `void`;
- `InvalidOperationException`: a second entry of one key in the export, an entry in an export that another package added, and an entry of the other kind of `appOnly` than the export's others.

The overload with `appOnly: true` writes the export in the app's generated file alone, with the schemas of its types, and leaves it out of the package's file. Use it for what the app registers through the package, such as the typed data of the widgets an app adds: the package's file is the same wherever an app mounts the package and ships with it, so it cannot hold one app's entries. Every entry of an export has the same `appOnly`. The names the package's file takes (`Link`, `useRouter`, `MountHref`, ...) are free for such an export, which the app's file holds alone; the names of the app's file are not.

A C# type named like the export gets another name in both files, as one named like the file's own exports does. The app's own schemas keep their names: a slot's type named like one of the app's types gets another name in the app's file, and keeps its own in the package's.

`ConfigureNotFound(configure)` gives the unknown URLs below the mount an endpoint of their own, which carries only the conventions `configure` puts on it: `.ConfigureNotFound(notFound => notFound.AllowAnonymous())` exempts them from the app's fallback policy, so a visitor it refuses gets the not-found below the mount with status 404, not the policy's challenge, and `.RequireAuthorization(...)` there challenges them. Its route is the mount's URL with a catch-all, `/{tenant}/help/{**not-found:nonfile}` for a mount at `/[tenant]/(desk)/help`, in the same last order as the fallback that `MapPages()` adds, which route precedence ranks after it; like the fallback, it is named `Page not found`. The not-found renders as it does without the call ([MapPagePackage](#mappagepackage)): each layout loader on the way is authorized before any runs, and a visitor one refuses gets the nearest not-found above it. The mount's own conventions and `MapPages()`'s do not reach the endpoint. A mount inside this one without a `ConfigureNotFound` of its own takes these conventions, since its URLs are below this mount; one with its own takes those. Each call adds to the conventions of the calls before. A value of the prefix matches any segment there, as it does for the package's pages, so under a mount at `/[tenant]/help` the endpoint takes `/staff/help/nope` too. It throws `InvalidOperationException` after `MapPages()`, on a mount at the root URL (`/`, `/(site)`), below which every unknown URL of the app is, on a mount whose URL has no literal segment (`/[tenant]`, `/(site)/[tenant]`), below which the unknown URLs under the app's other mounts and folders are too, and when another mount at the same URL already has conventions for its not-found ([ADR 0060](../decisions/0060-the-not-found-below-a-mount-takes-conventions-of-its-own.md)).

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

The C# half's descriptor, which a package keeps in a static. `name` is the npm name, and `Version` is the assembly's informational version without its `+` suffix, which the npm half's version has to equal. A name that is not an npm package name throws `ArgumentException`.

The two flags describe the package's pages for the [route warnings](../guides/routing.md#route-warnings), which `netjes routes` lists too, and change nothing else. `DrawsItsOwnShell` marks a package whose layout draws a whole page around its pages, with a header, navigation and footer of its own, as a back-office package does: the `package-shell` warning names an app whose own root layout wraps every page while it has no route group layout directly below it, such as `app/(site)/layout.tsx`, to hold the app's chrome. `RequiresNonce` marks a package whose pages stream (`Page.Defer`, or a Suspense boundary still waiting when the shell goes out): the `package-nonce` warning names an app whose `NetjesOptions.ContentSecurityPolicy` has no `{nonce}` and refuses inline scripts, since such a policy, as a hash-based one is, blocks what streams ([hash-based policies](../guides/security.md#hash-based)).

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
    public Href Url(string path, RouteValueDictionary? values = null);
    public PageResult Render(string path, object? props = null);
    public static PagePackageMount ForTests(PagePackage package, string prefix);
}
```

Where a package is mounted. `Folder` is the prefix's folders, relative to the app directory (`support/(desk)/help`); `Pattern` is its URL pattern without groups (`/support/help`, `/[tenant]/help`).

`Url(path, values)` is the app's URL of `path`, a URL below the mount, for a package's services that write links in C#, such as an email or a cookie's path. `/articles` is `/help/articles` for a package mounted at `/help`, `/` is the mount itself (`/help`), and a query or fragment stays where it is (`/?page=2` is `/help?page=2`). Like every [`Href`](#href), it has no base path. `values` holds the values of the prefix's parameters, such as the request's route values (`http.Request.RouteValues`); others are ignored. Each value is encoded as one segment, so a `/`, `?`, `#` or `%` in it stays in its segment: `acme/x` gives `/acme%2Fx/help/articles` under `/[tenant]/help`. A `path` that does not start with one `/` (another host as in `//host` or `/\host`, a scheme, a relative URL, a query or fragment on its own, or one with a control character or a space at either end), or that has a `.` or `..` segment, also written `%2e` or after a `\`, which would climb out of the mount once a browser resolves it, throws `ArgumentException`, and so does a missing value of the prefix, an empty one, `.` and `..`, which a browser would resolve away.

`Render(path, props)` renders the package's page at `path`, a pattern below the mount in file syntax, from any endpoint, as [`Page.Render`](#page) does for the app's own: `mount.Render("/sign-in", props)` renders the page at `/help/sign-in` for a package mounted at `/help`, and `/` is the mount's own page. The package writes only the pattern below its mount; the mount adds the prefix the app chose, with the values of a prefix such as `/[tenant]/help` filled from the request, so a package's rate limiter or error handler can render one of its own forms again without knowing where it is mounted. Like `Page.Render`, the layout loaders of the page run under the authorization of the endpoint that returns it. A `path` that does not start with one `/`, or has a query or a fragment, throws `ArgumentException`.

`ForTests(package, prefix)` makes a mount without an app, for a package's own tests: its services that build URLs from the mount, or render a page of the package, run against a mount made at any prefix, `/help`, `/support/(desk)/help` or `/[tenant]/help`, with no routing and no host. It takes the prefix as `MapPagePackage` does and throws `ArgumentException` for one that call would refuse. It is for tests: an app's mounts come from `MapPagePackage`.

Each page payload carries, in `mounts`, every mounted package's URL for the request, by npm name: `/help`, `/acme/help`, or `null` when the request has no value for one of the prefix's parameters, or one that is empty, `.` or `..`. The package's links in the browser go below it ([`mounted`](react-api.md#mounted)). An app that mounts nothing sends no `mounts`.

### PagePackageMounts

```csharp
public sealed class PagePackageMounts
{
    public IReadOnlyList<PagePackageMount> All { get; }
    public PagePackageMount Get(string name);
    public static PagePackageMounts ForTests(params PagePackageMount[] mounts);
}
```

A singleton, for a package's own services, such as the URLs in its emails or the path of its cookie: every mount, in the order the app mounted them. `Get` throws `InvalidOperationException` for a package that is not mounted. `ForTests(mounts)` is the same lookup over the mounts made with [`PagePackageMount.ForTests`](#pagepackagemount), in the order given, for the tests of a package's services that take `PagePackageMounts`; it throws `ArgumentException` for one package twice, as `MapPagePackage` does.

## Metadata, sitemap and robots

### MapMetadataImageLoader

```csharp
public static RouteHandlerBuilder MapMetadataImageLoader(this IEndpointRouteBuilder endpoints, string pattern, Delegate loader)
```

Maps a `GET` and `HEAD` loader on the app for a [generated social image](../guides/metadata.md#generated-social-images). Give the file pattern without its extension, including any route group: `/blog/[slug]/opengraph-image`. The delegate may be async. It binds the generator folder's route values, DI services and the request cancellation token, and no request, body, query, header or custom `BindAsync` parameter. It returns `Page.Props(...)` or `Page.NotFound()`. The returned builder supports authorization and `CachePage`, including tags added during the load. The endpoint inherits the page's authorization metadata. The image loader, not the page loader, checks whether an image exists for the route values. It runs before a server cache lookup. This method does not generate client API or props schemas.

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

Head tags from C#, passed to `WithMetadata`. Properties left `null` leave the files' metadata as it is. `Other` adds `<meta name content>` tags, and `Alternates.Languages` adds a `<link rel="alternate" hreflang>` for each locale. A `PageMetadataImage` is written as `og:image` (or `twitter:image`) with its `Url`, followed by `og:image:width`, `og:image:height` and `og:image:alt` for an Open Graph image, or `twitter:image:alt` for a Twitter one, whichever are set. The Twitter tags that neither `Twitter` nor the files set fill in from Open Graph and the page's title and description once the two are merged, as in Next.js ([Open Graph and Twitter](../guides/metadata.md#open-graph-and-twitter)). The title, description and robots are also what the [client-rendered fallback](../guides/rendering-and-streaming.md#when-no-sidecar-is-ready) puts in its head.

`Lang` is the `lang` of `<html>`, not a head tag: the page loader's wins over its layout loaders', the innermost layout loader's over those above it, and a page none of them gives one has the locale or `NetjesOptions.Lang`. It is the one part of a layout loader's metadata Netjes uses. The server writes it in the first response, the client-rendered fallback included, and a client navigation sets the attribute for the page it shows. A value that is not the shape of a BCP 47 language tag (`nl`, `en-GB`, `zh-Hant-TW`) throws `ArgumentException` when it is set ([The `lang` attribute](../guides/metadata.md#the-lang-attribute)).

### MapSitemap, MapRobotsTxt, ExcludeFromSitemap

```csharp
public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder endpoints, Uri siteUrl, TimeSpan? cacheFor = null);
public static IEndpointConventionBuilder MapRobotsTxt(this IEndpointRouteBuilder endpoints, Uri siteUrl, IReadOnlyList<string>? disallow = null);
public static IEndpointConventionBuilder MapSitemap(this IEndpointRouteBuilder endpoints, TimeSpan? cacheFor = null);
public static IEndpointConventionBuilder MapRobotsTxt(this IEndpointRouteBuilder endpoints, IReadOnlyList<string>? disallow = null);
public static TBuilder ExcludeFromSitemap<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder;
```

In the `Netjes` namespace (`SitemapEndpointRouteBuilderExtensions`), like Next.js's `app/sitemap.ts` and `app/robots.ts`.

- `MapSitemap` serves `/sitemap.xml`, for `GET` and `HEAD`: every page without route parameters, and dynamic pages through their `.StaticParams(...)`, as absolute URLs under `siteUrl` and the base path. Pages that require authorization (their own, or the fallback policy's unless they are `.AllowAnonymous()`) or call `.ExcludeFromSitemap()` are left out. The list of pages is built at most once per `cacheFor` (default an hour) and the response is sent with that `max-age`. Base paths are percent-encoded in the URLs. The XML is stored for the first eight base paths requested in each `cacheFor`; others, which a client can cause through `X-Forwarded-Prefix`, are built from the stored list on each request. Under a base path longer than 256 characters as the XML writes it (percent-encoded, with each `&` as `&amp;`), it answers 404 without building anything.
- `MapRobotsTxt` serves `/robots.txt`, for `GET` and `HEAD`: `User-agent: *`, a `Disallow` line for each path in `disallow` (or `Allow: /` without any), and a `Sitemap:` line with the sitemap's absolute URL, under `siteUrl` and the base path like `MapSitemap`'s.
- The overloads without a URL use `NetjesOptions.SiteUrl` (`Netjes:SiteUrl`), and throw `InvalidOperationException` when the app maps them while it is not set.
- `netjes export` writes both files, since both carry `IncludeInExport`, unless the call is `.ExcludeFromExport()`. In the export, the sitemap lists the pages the export writes, in its order, without those marked `.ExcludeFromSitemap()`, so a page marked `.ExcludeFromExport()` is not listed. Both use the `siteUrl` passed in the environment the export runs in, Production unless `ASPNETCORE_ENVIRONMENT` says otherwise, and the export logs a warning when it is a loopback address such as `http://localhost:5080` ([static export](../guides/static-export.md#sitemap-and-robotstxt)).

Both endpoints allow anonymous access, and answer a `HEAD` with the status and headers of a `GET`, without the body. Each answers one spelling of its path, as a page does: another case (`/Sitemap.xml`), or a trailing slash under `TrailingSlash.Never`, gets a 308 to `/sitemap.xml` or `/robots.txt`, as `RedirectLiteralCase` and `TrailingSlash` ask ([One URL per page](../guides/routing.md#one-url-per-page)).

## Server actions

### MapAction

```csharp
public static RouteHandlerBuilder MapAction(this IEndpointRouteBuilder endpoints, string name, Delegate action)
```

A server action, the counterpart of a Next.js `'use server'` function: a `POST` endpoint at `/_netjes/actions/{name}`. `name` is letters, digits, `.`, `-` and `_` (`posts.create`); another character, or a name mapped twice, throws. Names are compared ignoring case, as routing matches the URL: `posts.create` and `Posts.Create` are one name, and the error names who mapped each, the app or a page package. On a page package's mount it maps at `/_netjes/actions/{name}` all the same, with the mount's conventions before its own, so a package prefixes its names (`help.vote`). The client posts every action to that one URL, so in a route group with a prefix (`app.MapGroup("/api")`), or one made from a mount, it throws; in a group without one (`MapGroup("")`, `MapGroup("/")`) it maps with the group's conventions. The delegate binds like a minimal API handler (a JSON body, `[FromForm]` fields, services), and one minimal APIs cannot bind throws here, naming the action, as does a `[FromForm]` input with several public constructors or none, or an abstract or interface type, which form binding never builds. It returns a `ServerActionResult` or `ServerActionResult<T>`, which types the generated `serverActions` reference. Before the delegate runs, the DataAnnotations of its inputs, and then `IValidatableObject`, are checked, and failures come back as `ServerAction.Invalid` field errors, with or without `AddValidation()`; an attribute that cannot be read, on an input or on a derived type it lists with `[JsonDerivedType]`, throws here ([validation](../guides/actions-and-forms.md#validation)). A `[FromForm]` input is never `null` unless the parameter is declared nullable: a post with none of its fields gets an empty input, checked like any other. Every call needs a valid antiforgery token and a same-origin request; `.DisableAntiforgery()` turns off the token check only. Request bodies are limited to `ActionBodySizeLimit` (1 MB) unless the action has its own limit ([body limits](../guides/actions-and-forms.md#body-limits)). Without JavaScript a form posts here too. An action that sets or deletes a cookie, such as signing in or out, makes the client router forget the pages it keeps for Back and Forward, in every tab of the app ([signing in and out](../guides/actions-and-forms.md#signing-in-and-out)); a cookie that `NoReloadCookies` names, or covers by a prefix that ends in `*`, does not, unless it is a cookie authentication scheme's ([cookies that change nothing on screen](../guides/actions-and-forms.md#cookies-that-change-nothing-on-screen)).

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
| `Ok(result)` | Success; the client's call resolves to `{ ok: true, result }`. Typed by the result, for the generated reference. Without JavaScript the browser is redirected back to the form's page. |
| `Ok()` | Success with no result. |
| `Invalid(errors)`, `Invalid(field, message)` | Validation failed: 422 with the errors per field, field names written with the app's JSON naming policy. A call from the client resolves to `{ ok: false, errors }`, and `useAction`'s state also keeps what was typed; without JavaScript the form's page is rendered again with them. |
| `Forbidden()` | 403. A client call throws to the nearest error boundary; a post without JavaScript gets the error page. |
| `NotFound()` | 404, handled like `Forbidden()`. |
| `Redirect(location)` | Success; the client navigates to `location`. The same URL rules as `Page.Redirect`. |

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

`ServerActionResult<TResult>` has the same methods, returning `ServerActionResult<TResult>`, and converts from `ServerActionResult`, so one action can return `Ok(result)` or `Invalid(...)`.

| Method | What it does |
|---|---|
| `Revalidate(tags)` | Evicts every output-cache entry with these tags, then the client loads its page again: pages tagged with `CachePage`, and endpoints of the app tagged with `.CacheOutput(p => p.Tag(...))` ([endpoints that are not pages](../guides/caching.md#endpoints-that-are-not-pages)). |
| `RevalidatePath(paths)` | Evicts the output-cached pages at these paths (any query string, case and trailing slash aside), then the client loads its page again. It evicts pages only, never the entry of an endpoint that is not a page. |
| `Refresh()` | The client loads its current page again (every loader runs) once the action completes. |
| `Invalidate(queryKeys)` | Invalidates these TanStack Query keys, and those they prefix, on the client, so they are fetched again. |
| `WithQuery(queryKey, data)` | Sets a TanStack Query entry on the client, such as the updated record, without a fetch. Throws for an empty key. |

## Caching and drafts

### CachePage

```csharp
public static TBuilder CachePage<TBuilder>(this TBuilder builder, TimeSpan duration, params string[] tags)
    where TBuilder : IEndpointConventionBuilder
```

Output-caches the page for `duration`, tagged with `tags`, on ASP.NET Core output caching (`AddOutputCache()` and `UseOutputCache()`, after `UseNetjes()` and authentication), like incremental static regeneration: `app.MapPageLoader("/blog/[slug]", (string slug) => Page.Props(new { slug })).CachePage(TimeSpan.FromMinutes(5), "posts");`. Entries are keyed by the page rules: the path and query as sent, document or payload, the layouts the client holds, the build. To keep query strings the page does not read out of the cache, add [`CacheQueryKeys`](#cachequerykeys). Pages under it never carry an antiforgery token. It also keys an endpoint that is no page but renders one (`Page.Render`). Each endpoint it is put on carries `duration` and `tags` as [`CachedPageMetadata`](#endpoint-metadata). It keeps its own copy of `tags`, so changing the array after the call changes neither the metadata nor the tags the entries get. In the Development environment nothing is stored: each request renders the page, which goes out `no-store, private` unless it sets its own `Cache-Control` ([caching](../guides/caching.md#in-the-development-environment)). See [caching](../guides/caching.md).

### CacheQueryKeys

```csharp
public static TBuilder CacheQueryKeys<TBuilder>(this TBuilder builder, params string[] keys)
    where TBuilder : IEndpointConventionBuilder
```

Names the query keys an output-cached page reads, so other query strings add no entries: `.CachePage(TimeSpan.FromMinutes(5)).CacheQueryKeys("page")`. A request is cached as usual, keyed on its query string as sent, when it has no query string or when every segment of its query string has a name in `keys`, decoded as `Request.Query` decodes it and compared without regard to case. Any other request, with another key, an empty segment (`?`, `?page=2&`) or a segment without a name (`?=1`), is rendered for itself: it is neither served from the output cache nor stored in it, the page rendered for it goes out `Cache-Control: no-store, private` unless the page sets its own (or a visitor's first page sets the antiforgery cookie, under output caching other than `CachePage`, and gets ASP.NET Core's `no-cache, no-store`), and its payload keeps the URL as sent. A loader's redirect is not stored either, and carries no `Cache-Control`, as on any page. With no keys, every query string is treated so. It applies to a page under any output caching and to an endpoint `CachePage` is put on, in either order of the calls. It does not turn caching on, and on an endpoint the page rules do not apply to, it does nothing and does not throw, since a route group can mix pages and APIs: use `SetVaryByQuery` there. Of two calls on one endpoint, the last decides. On a layout loader it applies to each page below the layout, unless a later call replaces it there: the page's own, or, for a page without a loader, one on `MapPages()`. A `null` array throws `ArgumentNullException`, and a `null` or empty key `ArgumentException`. See [query strings a page does not read](../guides/caching.md#query-strings-a-page-does-not-read).

### AvailableOffline

```csharp
public static TBuilder AvailableOffline<TBuilder>(this TBuilder builder)
    where TBuilder : IEndpointConventionBuilder
```

Lets a service worker (`netjes/service-worker`) keep the page for offline use. Put it on `MapPageLoader`, on `MapPages()` (every file page), on a route group, on a page package's mount (`MapPagePackage(...)`) and on an endpoint that returns `Page.Render`; each endpoint it is put on carries an [`OfflinePageMetadata`](#endpoint-metadata). What the server then does ([ADR 0075](../decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md)):

- A page response read with `GET` or `HEAD` and rendered with 200, a document or a client payload (a streamed one too), carries `X-Netjes-Offline: 1`: the worker stores it. A draft, the page a failed form post renders (422, 429), a page action's response, a [client-rendered fallback](../guides/rendering-and-streaming.md#when-no-sidecar-is-ready), an error, forbidden, unauthorized or not-found page and a redirect do not.
- Its payloads are always complete: it ignores `X-Netjes-Segments`, so every layout's props are in it and a stored payload works after any page. With `CachePage`, one payload entry is kept whatever that header says.
- While any endpoint carries it, every page the renderer writes carries `X-Netjes-Offline-Scope`, whose visitor the worker keeps stored pages for ([`NetjesHeaders`](#netjesheaders)). A visitor whose scope is `unknown` gets no `X-Netjes-Offline`.
- `Cache-Control` is unchanged: it stays the page's own, `no-store, private` by default, so HTTP caches keep the page only when the app's own policy lets them, a `public` one included ([caching](../guides/caching.md#no-store-and-a-service-workers-cache)).
- The Content-Security-Policy check warns when the policy refuses the app's service worker ([security](../guides/security.md#what-netjes-checks)).

### IPageCacheTags

```csharp
public interface IPageCacheTags
{
    void Add(params string[] tags);
}
```

A scoped service registered by `AddNetjes()` for loaders, endpoints and the app services they call. It adds render-time tags to the current response's output-cache entry alongside the final tags from the cache policies. Values loaded with `Page.Defer(sp => ...)` contribute to the same entry from their own scopes. `Add` does nothing without output caching or when the request bypasses storage, as pages do in Development. Netjes skips invalid tags and render-time additions beyond the limit with a warning. See [Tags from loaders](../guides/caching.md#tags-from-loaders).

### IPageCache

```csharp
public interface IPageCache
{
    ValueTask RevalidateTagAsync(string tag, CancellationToken cancellationToken = default);
    ValueTask RevalidatePathAsync(string path, CancellationToken cancellationToken = default);
}
```

Evicts output-cache entries from anywhere (a webhook, a background job), like `revalidateTag` and `revalidatePath` outside actions. Inject it:

```csharp
app.MapPost("/webhooks/cms", async (IPageCache cache) =>
{
    await cache.RevalidateTagAsync("posts");
    return Results.NoContent();
});
```

`RevalidateTagAsync` evicts every entry with the tag, whether added at render time or by a policy like `CachePage` or `.CacheOutput(p => p.Tag(...))`. `RevalidatePathAsync` evicts the document and the payloads of the page at the path. On the same app instance, if an eviction overlaps a matching render before its store write starts, the response is neither stored nor reused for waiting requests. If the write already started, the default service waits for it to finish before evicting. Without output caching both methods do nothing.

### IDraftMode

```csharp
public interface IDraftMode
{
    bool IsEnabled { get; }
    void Enable();
    void Disable();
}
```

Draft mode, like Next.js's `draftMode()`. Inject it into loaders to read `IsEnabled`. Call `Enable()` and `Disable()` from an endpoint that requires authorization. `Enable()` sets a signed, `HttpOnly` cookie that lasts `DraftModeDuration`. While it is on, output caching is bypassed and nothing that answers the request is stored, and pages and the redirects loaders return go out `no-store, private`. See [caching](../guides/caching.md#draft-mode).

## Static export

```csharp
public static TBuilder StaticParams<TBuilder>(this TBuilder builder, Func<IServiceProvider, IEnumerable<object>> parameters)
    where TBuilder : IEndpointConventionBuilder;
public static RouteHandlerBuilder StaticParams<TService>(this RouteHandlerBuilder builder, Func<TService, IEnumerable<object>> parameters)
    where TService : notnull;
public static TBuilder ExcludeFromExport<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder;
public static TBuilder IncludeInExport<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder;
```

- `StaticParams` lists the route values a dynamic page is exported for, like `generateStaticParams`: one object per page (`new { slug = "hello" }`), with arrays for catch-all parameters. The second overload resolves `TService` for you. `MapSitemap` uses the same list.
- `ExcludeFromExport` leaves the page out of `netjes export`. On an endpoint marked `IncludeInExport`, such as `MapSitemap` or `MapRobotsTxt`, it leaves that endpoint's file out.
- `IncludeInExport` makes `netjes export` write an endpoint that is no page as a file at its URL: it requests it with a `GET` without a query string after the pages, and writes the body of its 200 byte for byte, without its headers, like a Next.js route handler with `dynamic = 'force-static'`. The endpoint must answer `GET`, have no route parameters, end in a file extension (`/llms.txt`, `/feeds/news.xml` under a route group) and allow anonymous requests, and no file of the client build may have its path; otherwise the export fails before it writes anything. The same goes for a path segment that cannot be a file name, a path another output file has or needs as a directory, and a Windows device name. Any status other than 200 fails the export, and an endpoint that reads the query string is warned about. `ExcludeFromExport` wins over it. `MapSitemap` and `MapRobotsTxt` carry it ([other endpoints as files](../guides/static-export.md#other-endpoints-as-files-includeinexport)).

See [static export](../guides/static-export.md).

## Localization

```csharp
public static IServiceCollection AddNetjesLocalization(this IServiceCollection services, Action<NetjesLocalizationOptions>? configure = null);
public static IApplicationBuilder UseNetjesLocalization(this IApplicationBuilder app);
public static IEndpointConventionBuilder MapLocaleRedirect(this IEndpointRouteBuilder endpoints);
```

- `AddNetjesLocalization` turns on locale routing: request localization driven only by the `[lang]` route value, with parent-culture fallback off. With it, the payload carries the locale, `<html lang>` follows it, and `useLocale()` returns it.
- `UseNetjesLocalization`, after `UseNetjes()`, sets the request culture from the route value. An unsupported locale gets the not-found page (in the default culture) on a page, and a bare 404 on any other endpoint with the parameter; a supported one in another case is replaced by its configured name.
- `MapLocaleRedirect` sends a visitor to their locale where the URL names none: the culture in the cookie `LocaleCookie` names when it is supported, else the browser's best supported locale by `Accept-Language` (an `nl-BE` browser goes to `/nl`), else the default. It maps `/`, for `GET` and `HEAD`, to a 307 to that locale (query string kept; a client navigation gets a redirect payload), and answers every other `GET` or `HEAD` without a locale and without a file extension that a localized page answers once the locale is in front with a 307 there (`/about` to `/nl/about`, query string and base path kept; a client navigation gets a redirect payload). The app's own endpoints, pages outside `[lang]`, other methods and anything below `/_netjes/` are left alone, and a location that could lead off the site is never sent. The answers vary on `Accept-Language`, and on `Cookie` with a locale cookie. With `PrefixDefaultLocale = false` it maps nothing at `/`, the default home, and sends only a visitor whose locale is another culture on, with a 307 to that culture's URL where routing gives it to the same page. Keep the pages under `app/[lang]/`: in prefix mode an `app/page.tsx` next to it ties with it for `/`, so ASP.NET Core answers 500 there, and Netjes reports it as a route warning ([An endpoint that ties with a page](../guides/routing.md#an-endpoint-that-ties-with-a-page)).

`NetjesLocalizationOptions` has `SupportedCultures` (default `["en"]`, the first is the default), `RouteParameter` (default `lang`), `PrefixDefaultLocale` (default `true`; false puts the default locale's pages at the URL without the locale and redirects `/en/about` permanently to `/about`) and `LocaleCookie` (default `null`) ([Locales](../guides/routing.md#locales)). See [redirects, rewrites and headers](../guides/redirects-rewrites-headers.md#internationalized-routing).

## Security

### GetCspNonce

```csharp
public static string GetCspNonce(this HttpContext http)
```

This request's Content-Security-Policy nonce, created on first use. Netjes puts it on every script and stylesheet it renders, and `useNonce()` returns it, so a policy you write yourself allows exactly those. A document with a nonce is never stored in the output cache. With `NetjesOptions.ContentSecurityPolicy` containing `{nonce}`, Netjes calls it for you. See [security](../guides/security.md#content-security-policy).

### NetjesContentSecurityPolicy

```csharp
public static class NetjesContentSecurityPolicy
{
    public static string ScriptHashes { get; }
}
```

`ScriptHashes` holds the `script-src` sources that allow Netjes's fixed inline scripts by hash, for a policy without a nonce: one `'sha256-…'` per script, in its quotes and separated by spaces, as in `$"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'; base-uri 'self'"`. A fixed script has the same text in every document. In this version there is one, the bootstrap that collects streamed `Page.Defer` values; a Netjes version that changes it or adds such a script changes the value. The scripts that deliver `Page.Defer` values, and React's scripts that reveal Suspense boundaries, differ from render to render, so no hash covers them. React's script for form actions that are functions is left out too, since its text follows the React version. It is a property, not a constant: the compiler copies a constant's value into the assemblies that use it, so an assembly compiled against one version would keep that version's hashes when it runs with another. The npm package exports the same value as [`CSP_SCRIPT_HASHES`](react-api.md#csp_script_hashes). See [security](../guides/security.md#hash-based).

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

Names the TypeScript schema and type that the generated file writes for a C# type, in place of the type's own name: `[TypeScriptName("AuditFilterValues")]` on the record `AuditFilters.Values` writes `export const AuditFilterValues` and `export type AuditFilterValues`, where it would have been `Values`. Only types that carry it are renamed. The name is an identifier of ASCII letters, digits, `_` and `$` that does not start with a digit, is no reserved word of a JavaScript module and is none of the names the generated file declares or imports (`pages`, `Href`, `z`, ...). The generator stops, naming the types, for a name that is none of these, for one name given to two types (a generic type's closed forms all take it, so name a non-generic type), and for a name that a type of the file's own names already has. In the app's file, a type of a page package's export that is given the name of one of the app's own types takes another name there, as the package's types do, and keeps the given name in the package's file. A type of another name that would have had the name by its own takes another ([Naming a type](../guides/data-loading.md#naming-a-type)).

### TrailingSlash

```csharp
public enum TrailingSlash
{
    Ignore = 0,
    Never = 1,
}
```

`TrailingSlash` is the type of `NetjesOptions.TrailingSlash`, in the `Netjes` namespace: `Ignore` (0, the default) answers a page's URL with and without a trailing slash, and `Never` (1) answers one with a slash with a 308 to the URL without it. Next to it, `NetjesOptions.RedirectLiteralCase` (a `bool`, true by default) redirects another case of a page's literal segments to its file's spelling ([options](options.md#routing), [One URL per page](../guides/routing.md#one-url-per-page)).

Like `Href`, the name is in `Netjes`, which apps with implicit usings import everywhere: a file that also imports another namespace with a type named `TrailingSlash` gets CS0104 for it. Qualify one of the two, or give one an alias.

## Telemetry and headers

### NetjesTelemetry

```csharp
public static class NetjesTelemetry
{
    public const string Name = "Netjes";
}
```

The name of Netjes's `ActivitySource` and `Meter`: `.WithTracing(t => t.AddSource(NetjesTelemetry.Name))`, `.WithMetrics(m => m.AddMeter(NetjesTelemetry.Name))`. The spans and metrics are listed in [deployment](../guides/deployment.md#telemetry).

### NetjesHeaders

```csharp
public static class NetjesHeaders
{
    public const string Data = "X-Netjes-Data";
    public const string ServerTime = "X-Netjes-Now";
    public const string Segments = "X-Netjes-Segments";
    public const string Antiforgery = "X-Netjes-Antiforgery";
    public const string Cookies = "X-Netjes-Cookies";
    public const string Redirected = "X-Netjes-Redirected";
    public const string Offline = "X-Netjes-Offline";
    public const string OfflineScope = "X-Netjes-Offline-Scope";
}
```

The headers between the client router and the server, for tests and proxies. Example: a test requests a page payload with `request.Headers.Add(NetjesHeaders.Data, "1")`.

| Constant | What it is |
|---|---|
| `Data` | Sent by the client router to get the page payload as JSON instead of a document. |
| `ServerTime` | On client payloads: the server's clock in Unix milliseconds, also on output-cached ones. |
| `Segments` | Sent by the client router with the keys of the layouts it holds. |
| `Antiforgery` | `invalid` on the 400 a client's action call gets when its antiforgery token was refused. |
| `Cookies` | `changed` on the response to a client's action call or form post that set or deleted a cookie other than the antiforgery cookie. |
| `Redirected` | `1`, with `Data`, on the client router's request for the URL a redirect sent it to. Where no page answers that URL, the server answers `{ "kind": "document" }` without running the endpoint, and the router loads the URL as a document ([When the router hands over to the browser](../guides/routing.md#when-the-router-hands-over-to-the-browser)). |
| `Offline` | `1` on a page response a service worker may store: a 200 document or payload, read with `GET` or `HEAD`, of an endpoint marked [`AvailableOffline()`](#availableoffline), and not a draft, a client-rendered fallback, an error or not-found page, a redirect, or the response to a visitor whose scope is `unknown`. |
| `OfflineScope` | On every page the renderer writes (documents and payloads, not-found and error pages, fresh or from the output cache) while any endpoint is marked `AvailableOffline()`, and on none otherwise: `anon` for a visitor who is not signed in; for one who is, 22 characters (base64url of a SHA-256 hash of the application's name and the user's identifier, each identity's `ClaimTypes.NameIdentifier`, else its `sub`), the same on every request and every instance, which never shows the identifier; `unknown` when the authenticated identities carry no identifier (a name alone is not unique) or disagree on it. Set as the response starts, from the request's user as authentication and authorization left it, so a page from the output cache carries the current visitor's. Not on a redirect (a loader's, a challenge's, the one to a URL's own spelling), the client router's hand-off, static files or other endpoints' answers; a page that starts before authentication ran carries neither this header nor `Offline`. `Cache-Control` is unchanged. |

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

Registers a public image source at a canonical, app-relative path prefix. The factory and `OpenAsync` use a dedicated service scope that remains available to the stream opener and through disposal. The longest prefix on a case-sensitive segment boundary wins, and the source receives the canonical remainder with a leading slash. Use distinct `cacheNamespace` values for separate registrations sharing an output cache. If one registration resolves distinct stores, set `CachePartition` to an ID from the resolved store that is stable across aliases and replicas. Leave it unset for a single store. `OpenReadAsync` receives the exact `Version` resolved by the source. It must open that revision or return null if it is gone. Change `Version` when the bytes or framing change. Honor the cancellation tokens during resolution, opening and reading. Cleanup that outlasts the response keeps its scope, slot and token without holding the request or output-cache lock. A `Moved` URL must stay with the same registration; it goes out as a short-lived 308 to the optimized variant. See [public image sources](../guides/images.md#public-images-from-an-apps-file-store).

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

Registered by `AddNetjes`. Call it after access to a file is authorized, from an app endpoint outside output caching. It validates the request against `Netjes:Images`, negotiates the format with `Accept` and uses the same limits and processor as the optimizer. It rejects SVG inputs regardless of `AllowSvg` and does not set response headers. A `Rejected` result is a bad input or an image the processor refused. `Busy` means the queue is full. See [private images](../guides/images.md#private-images).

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

The image endpoint and transformer use the registered `IImageProcessor` (by default a singleton). Register your own to resize and encode differently.

- `OutputFormats`: the formats it can encode, preferred first (`image/webp`); the endpoint picks one the browser accepts.
- `ImageSource`: the original bytes and the format they are (`image/png`, `image/jpeg`, `image/gif`, `image/webp` or `image/avif`), whatever the file's extension or the remote `Content-Type` said.
- `ImageTransform`: one of the configured widths (do not upscale past the source), the quality (1 to 100), and an output format from `OutputFormats`, or `null` to keep the source's.
- `Cuts`: advertise support for `ImageTransform.Aspect` (width divided by height) and `Cut` (fractions of the upright image). The default processor does not cut.
- `CacheVersion`: a stable version for registered-source cache keys and ETags. Change it when processor settings or behavior change without a new assembly version. SkiaSharp includes its pixel cap.
- `ProcessedImage`: the bytes to send and their media type.
- `ImageRejectedException`: throw it to refuse an image (too many pixels, say); the endpoint answers with its message, 400 for a local or registered image and 502 for a remote one.
- `PassThroughImageProcessor`: the default, which serves images unchanged (but cached).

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

Replaces the image processor with `SkiaImageProcessor`, before or after `AddNetjes()`. It resizes to the requested width (never larger than the source), applies the EXIF orientation and any aspect cut, decodes large JPEGs at a reduced size when there is no crop, and encodes WebP when the browser accepts it, else the source's format. It decodes PNG, JPEG and WebP only, and only bytes that start like the declared format; it refuses images whose header declares more than `MaxPixels` and images it cannot decode, and passes GIF (which may be animated) and AVIF through unchanged. See [images](../guides/images.md).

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

What renders a page payload (HTML-safe JSON) to an HTML document; by default the sidecar pool. Register your own to replace server rendering, as tests do to run the app without Node (see [testing](../guides/testing.md#the-app-over-http)): the sidecar then does not start. `RenderStreamAsync` streams the shell first and each Suspense boundary as it resolves, and throws before it returns if the shell fails; `WaitForAll` asks for the complete document (crawlers, export), and `RenderId` is set when the payload has deferred values, which `ResolveAsync` delivers. An empty `error` in `ResolveAsync` is a failure whose message is withheld: pass it on as it is, so that the browser rejects the value with its own stand-in, marked `withheld`.

### SsrRenderException

```csharp
public sealed class SsrRenderException(string message, string? jsStack, Exception? inner = null) : Exception
{
    public string? JsStack { get; }
}
```

Server rendering failed in the Node sidecar, or the sidecar could not be reached or took too long. `JsStack` holds the JavaScript stack when there is one; error pages show it in development.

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

What app code and tests read from the endpoints to find the app's pages and their loaders, as `netjes routes` does, and the settings `CachePage` was given. The report's output caching (`cached` in `--json`) does not come from `CachedPageMetadata`: it is true under any output-cache policy on the endpoint, while `CachedPageMetadata` is there only under `CachePage` ([the route table](../guides/routing.md#the-route-table)). Netjes puts both on the endpoints, and their constructors are internal.

- `PageRouteMetadata` is on every endpoint that serves a page: the `GET` and `HEAD` endpoint of a page file or of `MapPageLoader`, and the `POST` endpoint of `MapPageAction`. `Pattern` is the page's URL as its file names it (`/blog/[slug]`), and for a page package's page its URL where the package is mounted (`/help/articles/[slug]`), as `netjes routes` lists it; it leaves out the prefix of a route group the endpoint is mapped in, which the endpoint's own route pattern includes. `IsLoader` is true on the endpoint `MapPageLoader` maps, and false on a page file's own endpoint (a page without a loader) and on a page action's. No other endpoint carries it: not the not-found fallback, a server action, a minimal API that returns `Page.Render`, or the endpoints Netjes maps, such as `/_netjes/image`, and `/sitemap.xml` from `MapSitemap`.
- `CachedPageMetadata` is on every endpoint `CachePage` is put on (a page loader, each file page under `MapPages().CachePage(...)`, a minimal API that returns `Page.Render`, the endpoints of a route group), with the `duration` and the `tags` it was given, in the order given. An endpoint output-cached without `CachePage` (`CacheOutput`, `[OutputCache]`, a base policy) carries none. A `CacheOutput(...)` after `CachePage` on the same endpoint replaces the policy `CachePage` set, and the metadata still holds what `CachePage` was given ([caching](../guides/caching.md#under-any-output-caching)).
- `OfflinePageMetadata` is on every endpoint [`AvailableOffline()`](#availableoffline) is put on, the endpoints of a route group, a mount or `MapPages()` included. It has no members.

Read them from `Endpoint.Metadata` once the app has started, in a test through the [factory](../guides/testing.md#the-app-over-http) and in the app through an injected `EndpointDataSource`:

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

A page with a page action has two endpoints with the same `Pattern`, its `GET` one and the action's `POST` one, so a walk that counts pages takes the endpoints whose `IHttpMethodMetadata` lists `GET`. The endpoints' display names, such as `Page /blog/[slug]`, are not part of the API.

## Route errors

```csharp
namespace Netjes.Routing;

public sealed class RouteConflictException(string message) : Exception;
public sealed class InvalidPageFileException(string message) : Exception;
```

Netjes throws these when the files in `app/` break the file conventions. The message names the files and what to change.

- `RouteConflictException`: two pages of one shape, such as `app/[lang]/about/page.tsx` and `app/[slug]/about/page.tsx`, or two files for one convention in one folder, such as `page.tsx` and `page.jsx`. Pages that only overlap, such as `[id]` next to `[...rest]`, get a [route warning](../guides/routing.md#two-pages-that-match-the-same-urls) instead. With [page packages](#page-packages) mounted, it is also an app page of the same shape as a package's page (thrown by `MapPages()`), two packages' pages of one shape, two sources' files for one convention in one folder, folders of two sources that differ only in case, and an `Override` that fits no page of the package ([PagePackageBuilder](#pagepackagebuilder)).
- `InvalidPageFileException`: a file name the conventions do not allow, such as a catch-all that is not the last segment, a `global-error` file below the app root, or a `route.ts` file. `UseNetjes` also throws it for page files in a `pages/` folder, which Netjes does not route ([Routing](../guides/routing.md#what-is-not-there)).

`MapPages` reads the routes as the app starts, from `app/` in development and from the client build's manifest in production, so either exception stops the app there, and a test that starts the app can catch it by type. When a file changes while the development server runs, Netjes logs the error instead and keeps the previous routes.

The route table that Netjes builds from `app/` is not part of the API. A tool that needs the routes runs `netjes routes --json` ([the netjes command](cli.md#netjes-routes)); app code and tests read the pages from their endpoints ([endpoint metadata](#endpoint-metadata)).
