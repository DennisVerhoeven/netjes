# Data loading

This guide is for app developers. It covers how pages and layouts get their data: C# loaders that run in the request, shared props, public configuration, TypeScript types and zod schemas generated from C# types, typed endpoint URLs and server state with TanStack Query. Netjes has no React Server Components. A C# loader does the work a server component would, and React renders what it receives. See [ADR 0010](../decisions/0010-app-router-with-csharp-layout-loaders.md).

## A page loader

A page loader is a minimal API handler for a page's URL. Map it with `MapPageLoader` and the page's pattern as its file path spells it, then return `Page.Props(...)`:

```csharp
// Features/Posts/PostPages.cs
namespace Blog.Features.Posts;

public static class PostPages
{
    public sealed record PostDetail(string Slug, string Title, IReadOnlyList<string> Body, DateOnly PublishedOn);

    public sealed record PostProps(PostDetail Post);

    public static void MapPostPages(this IEndpointRouteBuilder app)
    {
        app.MapPageLoader("/blog/[slug]", (string slug, PostStore store) =>
            store.Find(slug) is { } post
                ? Page.Props(new PostProps(new PostDetail(post.Slug, post.Title, post.Body, post.PublishedOn)))
                    .WithMetadata(new PageMetadata { Title = post.Title, Description = post.Summary })
                : Page.NotFound());
    }
}
```

```csharp
// Program.cs
app.UseNetjes();
app.UseAntiforgery();

app.MapPostPages();
app.MapPages(); // every other page file, plus the 404 fallback
```

Map loaders before `app.MapPages()`. `MapPageLoader` fails at startup when no page file matches the pattern, and lists the pages there are. Put each feature's loaders and actions in one static class under `Features/`, as the template and examples do.

Under `npm run dev`, `dotnet watch` applies a change inside a loader to the running app. A new `MapPageLoader` runs once at startup, so it needs a restart (Ctrl+R in the terminal that runs it). Until then the page renders without the new loader's props.

The same endpoint answers the first document and every client navigation to the page: HTML for a document, the page's payload as JSON for the client router.

## Reading props in a page

[`definePage`](../reference/react-api.md#definepage) takes the page's schema from the generated file, and the component. It validates the props before rendering, so the component receives parsed, typed props:

```tsx
// app/blog/[slug]/page.tsx
import { Link, definePage } from 'netjes';
import { pages, route } from '../../../generated/netjes.ts';

export default definePage(pages['/blog/[slug]'], function Post({ post }) {
  return (
    <article>
      <Link href={route('/blog')}>All posts</Link>
      <h1>{post.title}</h1>
      {post.body.map((paragraph) => <p key={paragraph}>{paragraph}</p>)}
    </article>
  );
});
```

`pages['/blog/[slug]']` is the zod schema of `PostProps`, written from the loader's return type. Props the schema rejects throw `Invalid props: ...` to the nearest error boundary. Dates arrive as ISO strings (`z.iso.date()`, `z.iso.datetime()`), as System.Text.Json writes them.

`definePage` accepts any [Standard Schema](https://standardschema.dev) library, so a hand-written valibot or arktype schema works. Extend a generated schema where no C# type fits: `pages['/blog/[slug]'].extend({ canonical: Href })` adds a link to a type the app cannot change.

A page without a loader renders with no props. Its schema is `z.object({})`.

## What a loader returns

| Result | What it does |
|---|---|
| `Page.Props(props)` | Render the page with these props. Returns `PageResult<T>`, which names the props type for the generated schema. |
| `Page.Props()` | Render the page with no props. |
| `Page.NotFound()` | Render the nearest `not-found.tsx` with status 404: the one in the page's folder or above it, inside the layouts above that file. Without one, render the root 404 page. |
| `Page.Forbidden()` | Render the nearest `forbidden.tsx` (else the error page) with status 403. |
| `Page.Unauthorized()` | Render the nearest `unauthorized.tsx` (else the error page) with status 401. |
| `Page.Redirect(url, permanent: false)` | Redirect with 307, or 308 when permanent, for a GET, and 303 after a form post. The client router follows it without a full page load. A URL of the app that no page answers, such as a file, loads once as a document ([When the router hands over to the browser](routing.md#when-the-router-hands-over-to-the-browser)). |
| `Page.LocalRedirect(url, permanent: false)` | Like `Redirect`, but throws unless the URL is a path on this site. Use it for a `returnUrl` from the request. |
| `Page.Render(pattern, props)` | Render the page for `pattern` from any endpoint, such as a minimal API that is no page loader. A page package renders its own page by a pattern below its mount with `mount.Render(path, props)` ([page packages](page-packages.md#the-c-half)). |

A `PageResult` has these methods:

| Method | What it does |
|---|---|
| `.WithStatus(code)` | Render with another status, such as 422 for a form shown again with errors. |
| `.WithMetadata(new PageMetadata { ... })` | Set title, description, Open Graph and other head tags from C# ([Metadata](metadata.md#metadata-from-c)). |
| `.WithCacheTags(tags)` | On a props result, name the data this response depends on, such as `$"post:{post.Id}"`. The response can then be evicted without dropping unrelated entries ([Tags from loaders](caching.md#tags-from-loaders)). |
| `.WithQuery(key, data)` | Seed the page's TanStack Query cache ([Server state](#server-state-with-tanstack-query)). |
| `.Props` | On `PageResult<T>` only: the props, for a unit test of the loader. Null for a redirect or a not-found. |

Every untyped result converts to `PageResult<T>`, so one lambda can return `Page.Props(...)` and `Page.NotFound()`. C# infers `PageResult<PostProps>`, and the generator reads the props type from it.

`Page.Redirect` accepts relative URLs and http(s) URLs. It throws for any other scheme. It also throws for a `%` before the first `:` or `/`, because that could hide a scheme (`javascript%3A`). Start a relative URL with `/` or `./`. Root-relative URLs get the app's base path.

`Page.IsLocalUrl(url)` checks a URL by the same rules as `LocalRedirect`. Use it for a fallback instead of an exception:

```csharp
private static PageResult<AuthPageProps> AuthPage(string? returnUrl, ClaimsPrincipal user)
{
    var target = Page.IsLocalUrl(returnUrl) ? returnUrl : null;
    return SignedInUser.From(user) is null
        ? Page.Props(new AuthPageProps(target))
        : Page.LocalRedirect(target ?? "/projects");
}
```

## Binding

A page loader binds like a minimal API GET handler. Its parameters are:

- route values, by name in any case: `string slug` for `[slug]`, and the parameters of a route group the loader is mapped in (`app.MapGroup("/{tenant}")`);
- the query string, for simple parameters that are not route values: `string? q`, `int? page`, `string[] tags`;
- services from DI: a store, a `DbContext`, `TimeProvider`;
- `HttpContext`, `ClaimsPrincipal`, `CancellationToken`;
- anything with a binding attribute: `[FromQuery]`, `[FromHeader]`, `[FromRoute(Name = "slug")]`, `[FromServices]`, `[AsParameters]`.

```csharp
app.MapPageLoader("/projects/[id]", async (
    string id, string? q, string? priority, bool? mine, int? done, ClaimsPrincipal user, TaskBoardDb db, CancellationToken cancellationToken) =>
{
    // ...
});
```

A route value binds only to a single value. A catch-all's value is its segments joined by `/` (`"getting-started/routing"`), and an optional catch-all without segments is `null`. A parameter whose name matches no route value binds from the query string, so `(string id)` on `/blog/[slug]` reads `?id=`. Netjes warns about that at startup ([Route warnings](routing.md#route-warnings)).

A loader reads no request body: minimal APIs refuse an inferred body on a GET endpoint. A complex type that is not a registered service needs `[AsParameters]`, which binds its properties from the route and the query string, or a static `BindAsync` method:

```csharp
public sealed record TaskFilter(string? Q, string? Priority);

// Binds filter.Q and filter.Priority from ?q=login&priority=high.
app.MapPageLoader("/projects/[id]", (string id, [AsParameters] TaskFilter filter, TaskBoardDb db) => ...);
```

Without `[AsParameters]`, minimal APIs take `TaskFilter` from the request body. `MapPageLoader` then stops the app at startup with an `InvalidOperationException`. It names the page, the parameter, its type and the fixes that fit:

```text
The loader of app/projects/[id]/page.tsx (/projects/[id]) cannot bind parameter 'filter' of type TaskFilter: it is not a registered service, has no binding attribute and does not bind itself, so minimal APIs would read it from the request body, which loaders do not read. Mark the parameter [AsParameters] to bind the properties of TaskFilter from the route and the query string, give TaskFilter a static BindAsync method to bind it yourself, or register TaskFilter as a service.
```

`netjes generate` and `netjes routes` start the app too, so they print the message and exit with a non-zero code. See [the netjes command](../reference/cli.md#netjes-generate).

These parameters stop the app at startup as well:

- **An interface that was never registered as a service.** The message is like the one above.
- **A list.** Take an array instead: `int[] ids`, not `List<int> ids`. It binds from repeated query string values.
- **`IEnumerable<int> ids`.** The message is its own. The service container supplies any `IEnumerable<T>`, an empty one when nothing is registered, so minimal APIs would bind it from services and never read the query string. Take `int[] ids` or `[FromQuery] int[] ids`. Mark the parameter `[FromServices]` when a service is meant.
- **A parameter that reads the body explicitly.** The message names it. These are `[FromBody]`, `[FromForm]` and a file, files or the form (`IFormFile`, `IFormFileCollection`, `IFormCollection`), as a parameter or as a member of an `[AsParameters]` type. Minimal APIs would bind them on a GET endpoint too, but a navigation carries no body, so every request for the page would fail. Read the value from the route, the query string or a service, and posted data in a [page action](actions-and-forms.md#page-actions) or a [server action](actions-and-forms.md#a-server-action).
- **A type that binds itself and adds accepts metadata for a request body.** The message names the parameter. `IAcceptsMetadata` comes through `IEndpointParameterMetadataProvider` or `IEndpointMetadataProvider`, as in a type that reads a JSON body on a POST endpoint. Routing would then match the page only for requests with that Content-Type, so every navigation, which has none, would get the not-found page.
- **Any other parameter minimal APIs refuse**, such as a `[FromRoute]` that names no route value. The app stops with minimal APIs' own reason.

Accepts metadata on the endpoint itself does the same, and startup does not catch it. It comes from `.Accepts<T>()` on the builder `MapPageLoader` returns, or `[Consumes]` on the loader. Leave both off a page loader.

`MapPageLoader` returns a `RouteHandlerBuilder`, so endpoint conventions work as usual:

- `.RequireAuthorization()`
- `.CachePage(...)` ([Caching](caching.md))
- `.AddEndpointFilter(...)`
- `.StaticParams(...)` and `.ExcludeFromExport()` ([Static export](static-export.md))
- `.ExcludeFromSitemap()` ([Metadata](metadata.md#sitemap-and-robots))

## Layout loaders

A layout loader is the C# loader of a `layout.tsx`. Map it by the layout's URL, or by its folder when route groups put several layouts at one URL:

```csharp
// app/docs/layout.tsx: the table of contents.
app.MapLayoutLoader("/docs", (DocsStore docs) =>
    Page.Props(new DocsLayoutProps([.. docs.All.Select(d => new DocLink(d.Path, d.Title))])));

// app/(app)/layout.tsx: (app) and (marketing) both sit at "/".
app.MapLayoutLoader("app/(app)", async (ClaimsPrincipal user, TaskBoardDb db, CancellationToken cancellationToken) =>
        Page.Props(new ShellProps(await SidebarProjectsAsync(db, user.UserId(), cancellationToken))))
    .RequireAuthorization();
```

The layout declares its props with `defineLayout` and the generated `layouts` schema, keyed by folder. The component gets them next to `children` and `params`:

```tsx
// app/docs/layout.tsx
import { Link, defineLayout } from 'netjes';
import { layouts } from '../../generated/netjes.ts';

export default defineLayout(layouts['app/docs'], function DocsLayout({ toc, children }) {
  return (
    <div className="grid md:grid-cols-[14rem_1fr]">
      <nav aria-label="Documentation">
        {toc.map((entry) => <Link key={entry.path} href={`/docs/${entry.path}`}>{entry.title}</Link>)}
      </nav>
      <div>{children}</div>
    </div>
  );
});
```

A layout loader returns a `PageResult`, as a page loader does:

- `Page.Props(...)` gives the layout its props. `.WithQuery(...)` seeds the query cache from here too.
- `Page.NotFound()`, `Page.Forbidden()` and `Page.Unauthorized()` render the nearest boundary above the layout, outside it. The TaskBoard project layout returns `Forbidden` for non-members, and `app/(app)/projects/forbidden.tsx` renders it in the app shell.
- `Page.Redirect(...)` redirects the page.

Authorization conventions on a layout loader apply to every page below it. `.RequireAuthorization()` on the loader of `app/(app)/layout.tsx` protects every page in `(app)` before any loader runs. A user who fails it gets the section's own `unauthorized.tsx` or `forbidden.tsx`, or the nearest one above, inside the layouts above the section. Its loader never runs.

The layout loader is also authorized when a page renders inside its layout for a visitor no page endpoint has let in. Examples:

- The 404 for an unknown URL.
- A server action's 401 page.
- A page's `unauthorized.tsx`.
- A rate limiter's 429 ahead of `UseAuthorization()`.

The check runs before the loader, as for the pages in the layout's folder, those with a loader of their own included. A visitor it refuses gets that page inside the layouts above, with the page's own status. An unknown URL stays a 404 unless a fallback policy challenges it. See [Security](security.md#layout-loaders-around-404-and-error-pages).

`MapLayoutLoader` throws at startup when no `layout.tsx` serves the URL or folder, when several do (pass the folder instead), and when a layout already has a loader.

### What a layout loader binds

A layout loader binds like a page loader, with two limits:

- **Only the route values of its own URL.** The loader of `app/projects/[id]/layout.tsx` binds `id`, never the `taskId` of `/projects/[id]/tasks/[taskId]`. A Next.js layout likewise gets the params of its own segment and those above it. A `[FromRoute(Name = "taskId")]` on it, as a parameter or an `[AsParameters]` member, stops the app at startup and names the layout and the parameter. A plain `(string taskId)` binds `?taskId=` from the query string, and the route warnings point it out.
- **No request body.** A navigation is a GET without a body, and a page action's render posts a form. Arrays bind from the query string. A complex type binds only as a registered service, with `[AsParameters]`, or by itself (`BindAsync`). Any other complex type stops the app at startup, naming the layout file and its URL, as on a page loader ([Binding](#binding)). So does a parameter that reads the body explicitly: `[FromBody]`, `[FromForm]`, `IFormFile`, `IFormFileCollection` or `IFormCollection`. A type that binds itself and adds accepts metadata for itself binds as usual, because a layout loader is called while the page renders and routing never matches it.

### Partial navigation

On a client navigation the router sends the keys of the layouts it holds. The server skips each loader whose key is unchanged, and the client keeps that layout's props. Moving between docs pages loads only the page, and the table of contents stays.

A key is an HMAC of these, signed with `NetjesOptions.SegmentKeySecret`:

- the layout's folder
- the client build
- the user: authentication type, name, identifier and roles
- the route values of the layout's own URL

A layout loader runs again when one of those changes, and is skipped otherwise. Documents, form posts, `router.refresh()` and the refresh after a server action load every layout in full.

A layout loader must not depend on anything its key does not hold: the query string, cookies, other route values, anything read through `HttpContext`. A loader that reads them keeps its first result while the client navigates within its section.

`SegmentKeySecret` is random per process unless you set it (at least 32 bytes). Instances behind a load balancer then reject each other's keys and load layouts in full, so set the same secret on every instance ([Deployment](deployment.md)).

### Sending layouts first

```csharp
app.MapPageLoader("/articles", (ArticleStore store) => Page.Props(new { Items = store.Recent() }))
    .AnswerInParts();
```

On an eligible client request the layout loaders run one after another, outermost first, then the page loader. Each layout must check access to its own data before returning it. A layout that refuses access stops the chain before the page loader runs. Keep the page's checks too. Documents, cached pages and requests without the parts header keep the usual order. A layout with deferred props and all layouts below it wait for the page payload, which owns the deferred values.

A page marked `.AvailableOffline()` always answers whole, and other pages in an offline-enabled app send the visitor’s scope before the first part or answer whole if the scope is unknown.

Before opting in, finish all header work before the first layout line. Check the page loader, inner layout loaders and middleware. A loader that checks `Response.HasStarted` can silently skip a cookie. A middleware callback registered with `OnStarting` can run before the loader supplies the value it needs. Neither case gives the server a write to detect. Middleware that kept a response collection before the endpoint started can catch and suppress a rejected write through that collection. The endpoint cannot detect this either. Leave such pages on whole responses.

When the server detects a late write, it asks the browser to fetch the page once more without parts. The loader can run twice, so keep reads safe to repeat. That server instance remembers the pattern and sends whole responses thereafter. Development logs identify the route and the write.

### Access checks belong in the page loader too

Put checks that must see every change in authorization conventions, which run on every request, or in the page loader. A layout loader cannot, for three reasons:

- It is skipped while its key holds. A change the key does not hold, such as a membership revoked in the database, goes unseen until the user or the route values change.
- It sees only its own URL's route values, so it cannot check a deeper value, such as the task in `/projects/[id]/tasks/[taskId]`. Reading that value through `HttpContext` or a self-binding type is not caught at startup, and the check is skipped on navigations within the section.
- For a whole response the page's loader runs before its layouts' loaders. A layout that returns `Forbidden` keeps the page's props from the browser, but the page loader has already done its work.

TaskBoard checks membership in the project layout and again in each page loader below it:

```csharp
app.MapPageLoader("/projects/[id]/tasks/[taskId]", async (
    string id, string taskId, ClaimsPrincipal user, TaskBoardDb db, IDbContextFactory<TaskBoardDb> contexts, HttpContext http) =>
{
    var access = await db.AccessAsync(id, user.UserId(), http.RequestAborted);
    if (access is null)
    {
        return Page.NotFound();
    }

    if (!access.IsMember)
    {
        return Page.Forbidden();
    }

    // ...
});
```

## Protecting pages

Authorization is ASP.NET Core's, set on the endpoints:

```csharp
app.MapPageLoader("/account", ...).RequireAuthorization();          // one page with a loader
app.MapLayoutLoader("/dashboard", ...).RequireAuthorization();      // every page below app/dashboard/
app.MapPages().RequireAuthorization();                              // every page without a loader of its own
```

Call `app.UseAuthentication()` and `app.UseAuthorization()` after `app.UseNetjes()`, and `app.UseAntiforgery()` after them. Authorization runs before any loader.

A fallback policy (`AddAuthorizationBuilder().SetFallbackPolicy(...)`) covers every endpoint without authorization metadata, the not-found fallback included. It challenges a visitor it refuses on an unknown URL too. `.AllowAnonymous()` makes an exception.

`MapPages()`'s authorization and the fallback policy guard the layout loaders as well as the pages. A visitor they refuse gets the 401 or 403 page without running any layout loader, the root layout's included. The same holds under `MapPages()`'s authorization for the 404 on an unknown URL.

An empty 401 or 403 from authorization renders `unauthorized.tsx` or `forbidden.tsx` ([Routing](routing.md#error-not-found-forbidden-and-unauthorized-pages)). With cookie authentication you have two options:

- Answer those statuses from `OnRedirectToLogin` and `OnRedirectToAccessDenied` instead of redirecting.
- Send the visitor to a sign-in page from `OnRedirectToLogin` with `Page.RedirectToSignIn` ([Sending a visitor to sign in](security.md#sending-a-visitor-to-sign-in)).

Checks that depend on data go in the loader, which returns `Page.Forbidden()` or `Page.NotFound()`.

## Shared props

Shared props reach every page and layout, with the first document and every navigation: the signed-in user, the site's name, the main navigation. Set them with `UseSharedProps`, which also records their type for the generated `sharedProps` schema:

```csharp
builder.Services.AddNetjes(options =>
    options.UseSharedProps(http => ValueTask.FromResult(new SharedProps(SignedInUser.From(http.User)))));
```

```tsx
import { useSharedProps } from 'netjes';
import { sharedProps } from '../generated/netjes.ts';

const { user } = useSharedProps(sharedProps);
```

Everything in them is sent to the browser. An output-cached page stores them with the page and serves them to every visitor. Derive them from the user, never from cookies or other per-visitor state. A signed-in user bypasses the output cache. See [Caching](caching.md#shared-props-and-cookies). `NetjesOptions.SharedProps` is the untyped form, and the generated `sharedProps` is then `z.unknown()`.

## Public configuration

`Netjes:PublicConfig` is a configuration section sent to the browser with the first document. Set it in `appsettings.json`, an environment variable (`Netjes__PublicConfig__ApiUrl`) or any other configuration source. It changes per environment without a client rebuild ([ADR 0009](../decisions/0009-public-config-at-runtime.md)):

```json
{
  "Netjes": {
    "PublicConfig": {
      "ApiUrl": "https://api.example.com",
      "Features": { "NewEditor": "true" }
    }
  }
}
```

```tsx
import { usePublicConfig } from 'netjes';
import { z } from 'zod';

const PublicConfig = z.object({
  apiUrl: z.url(),
  features: z.object({ newEditor: z.stringbool() }),
});

const config = usePublicConfig(PublicConfig);
```

Keys follow the app's JSON naming policy (camelCase by default). Nested sections become objects, and sections keyed `0`, `1`, `2` become arrays. Values are strings, as configuration values are, so use coercing schemas (`z.coerce.number()`, `z.stringbool()`). Everything in the section is public: keep secrets in other configuration.

## Generated types

`generated/netjes.ts` holds zod schemas, and the TypeScript types inferred from them, for everything C# sends the browser:

| Export | What it is |
|---|---|
| A schema and a type per C# type | `export const PostProps = z.object({ ... })` and `export type PostProps` |
| `pages` | Each page's props by pattern: `pages['/blog/[slug]']` |
| `layouts` | Each layout loader's props by folder: `layouts['app/docs']` |
| `sharedProps` | The type given to `UseSharedProps<T>` |
| `api` | Request and response schemas of JSON minimal APIs, by method and route: `api['GET /api/projects/{slug}/stats']` |
| `endpointUrl()`, `EndpointParams`, `EndpointKey` | The URL of each endpoint that is not a page, JSON or not, and of each `POST` endpoint that reads a form. Typed from its route and the query values its handler binds, keyed by method and route as in `api`: `endpointUrl('GET /api/projects/{slug}/stats', { slug })` ([Endpoint URLs](#endpoint-urls)) |
| `forms` | The `[FromForm]` type of each page action, by pattern: `forms['/guestbook']`. An action that reads the `IFormCollection` itself gets `z.record(z.string(), z.string())`. |
| `serverActions` | A typed reference to each `MapAction` ([Actions and forms](actions-and-forms.md#calling-an-action-from-react)) |
| `route()`, `Route`, `Href`, `isHref()`, `RouteParams`, `RoutePattern`, `routePatterns` | Typed routes, from the page files ([Typed links](#typed-links)) |

The schemas follow the System.Text.Json contract the app serializes with (`ConfigureHttpJsonOptions`), so they match the JSON on the wire:

- Property names, nullability, ignored properties and number handling follow the contract. Enums are strings with `JsonStringEnumConverter`, numbers without.
- `[JsonDerivedType]` becomes a union.
- Recursive types become zod getters.
- A C# type whose name the file already uses (`Record`, `Route`, `EndpointParams`) gets another name.
- A property of type `Netjes.Href` is written as the file's own `Href` schema, which the file declares before the schemas of the C# types. See [Links from C#](#links-from-c).
- Server action inputs are typed by what System.Text.Json reads: nullable and defaulted properties are optional, computed ones are left out. See [ADR 0006](../decisions/0006-types-and-zod-from-csharp-contracts.md).

#### Naming a type

A type is named by its own name, so a nested record `AuditFilters.Values` is written as `Values`. The declaring type's name, then the namespace's, come in only where two types would share a name.

To name a type yourself, put `[TypeScriptName("AuditFilterValues")]` on it. Its schema and its type are then `AuditFilterValues`. It works on a class, record, struct, enum or interface. No type is renamed without it. The rules:

- The name is an identifier of ASCII letters, digits, `_` and `$`.
- It is no reserved word of a JavaScript module, and none of the file's own names (`pages`, `Href`, `z`, ...).
- Two types that ask for one name stop the generator, which names both. A type that would have had the name by its own name takes another.
- A type of a page package's export that is given the name of one of the app's own types takes another name in the app's file. It keeps the given one in the package's.

See [C# API](../reference/csharp-api.md#typescriptnameattribute) and [ADR 0061](../decisions/0061-typegen-names-a-type-by-attribute-reads-a-form-as-a-record-and-keeps-an-export-in-the-apps-file.md).

#### Derived types added at startup

The union of a polymorphic type is read from the System.Text.Json contract of the app's JSON options, resolver modifiers included, not from attributes alone. A package or an app that adds derived types to a base it does not own does it where it configures the options. The generated file holds them:

```csharp
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver =
    (o.SerializerOptions.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()).WithAddedModifier(info =>
    {
        if (info.Type == typeof(Block))
        {
            info.PolymorphismOptions!.DerivedTypes.Add(new JsonDerivedType(typeof(Photo), "photo"));
        }
    }));
```

`WithAddedModifier` keeps the resolver the options already have, such as an app's source-generated context and its own modifiers. Assigning a new `DefaultJsonTypeInfoResolver` would drop them.

`Block` needs `[JsonPolymorphic]` (a discriminator name, or the default `$type`), and the modifier adds its derived types. `Block` is then written as `z.discriminatedUnion("kind", [...])` with every member. The modifier runs before the file is written, so a type added this way is in the union as one with `[JsonDerivedType]` is. For the types of a page package that no loader of the app returns, use `AddTypeScriptExport`. See [Schemas the app reads too](page-packages.md#schemas-the-app-reads-too).

When the file is written:

- The app writes it when it starts in development mode, and the content changed. Development mode is `Netjes:Mode` set to `Development`, the default in the Development environment and in a test host that sets it. A running `npm run dev` picks up a C# change on its next restart.
- `npx netjes generate` writes it on demand, also while `npm run dev` runs.
- `npx netjes generate --check` exits 1 when it is out of date. Run it in CI. See [the netjes command](../reference/cli.md#netjes-generate).

Commit the file and never edit it by hand. `NetjesOptions.TypesFile` moves it, and `null` turns generation off.

`netjes generate` and `netjes routes` run the app once in command mode. It binds only a throwaway loopback port, starts no Node sidecar, needs no build, writes its result and exits. Skip startup work those commands do not need, such as migrating a database:

```csharp
if (app.Environment.IsDevelopment() && app.GetNetjesCommand() is null)
{
    await Database.MigrateAndSeedAsync(app.Services);
}
```

### Typed links

The generated file registers the app's routes with `netjes`, so `<Link>` and `router.push` type their `href` against them. A path no page serves, or a missing parameter, is a type error:

```tsx
import { Link } from 'netjes';
import { Href, route } from '../generated/netjes.ts';

<Link href={route('/projects/[id]', { id: project.slug })}>{project.name}</Link>
<Link href={`/projects/${project.slug}`}>{project.name}</Link>   // a template literal matches /projects/${string}
<Link href={Href.parse(item.href)}>{item.label}</Link>            // a URL from data, checked at the boundary
```

- `Route` is the union of URLs the pages serve (`` '/about' | `/blog/${string}` ``).
- `Href` adds a query or fragment (`?…` and `#…` on their own) and `http(s):`, `mailto:` and `tel:` URLs to `Route`.
- `route(pattern, params, search, { hash })` builds an encoded URL. `search` is the query. `hash` is the id of an element on the page, added as a fragment ([Links](routing.md#links)).
- `isHref(value)` and the `Href` zod schema check a string that comes from data, such as a CMS. They accept a root-relative URL that one of the pages serves, and the other forms `Href` allows.
- They refuse a URL that holds an ASCII control character or starts or ends with a space, because browsers drop those characters (`/\t/evil.example` goes to `evil.example`).

#### Links from C#

Declare a link that C# sends to one of the app's pages as a `Netjes.Href` in the props type. The generated schema holds it as the `Href` schema, so the props parse checks it against the pages. The component passes it to `<Link>` unchanged:

```csharp
public sealed record NavLink(Href Href, string Label);
public sealed record SiteProps(string SiteName, IReadOnlyList<NavLink> Navigation);

options.UseSharedProps(_ => ValueTask.FromResult(new SiteProps("Shop", [new(new Href("/products"), "Products"), new(new Href("/about"), "About")])));
```

```tsx
const { navigation } = useSharedProps(sharedProps);

{navigation.map((item) => <Link key={item.href} href={item.href}>{item.label}</Link>)}
```

- **Creating one.** `new Href(url)` throws `ArgumentException` unless the URL starts with `/`, `?`, `#`, `http:`, `https:`, `mailto:` or `tel:`. A `/` must not be followed by `/` or `\`, which browsers read as another host. It holds no ASCII control character and no space at either end. `Href.TryCreate(url, out var href)` returns `false` instead. `Href?`, lists, dictionaries and `Deferred<Href>` work as for any other type ([`Href`](../reference/csharp-api.md#href)).
- **What C# checks.** C# checks the shape of the URL, not whether a page serves it. A root-relative `Href` that no page serves fails the props parse with `Invalid props: …`. A layout's props say `Invalid layout props: …` and the shared props `Invalid shared props: …`. The failure takes the rest of the props with it and renders the nearest error boundary.
  - If the component that parses is outside every Suspense boundary, the server answers 500.
  - Under a boundary, such as a `loading.tsx`, React sends that boundary's fallback in a document with the loader's status, usually 200. The error page shows once the parse fails in the browser, as it does after a client navigation.
- **What to make an `Href` of.** Only a URL the code knows to be a page, such as one built from a page's pattern. A link to an endpoint or a file, such as `/llms.txt`, stays a `string`. Render it with `<a href={useHref(url)}>`, or build it with `endpointUrl('GET /llms.txt')` ([Endpoint URLs](#endpoint-urls)). A link from a CMS stays a `string` too. Check it with `isHref` or `Href.parse` where it is rendered, so one bad entry does not take the page down.
- **Building the URL.** Build it as `route()` does: root-relative, in the file's spelling, with each value encoded, as in `new Href($"/blog/{Uri.EscapeDataString(slug)}")`. Leave the base path out. The router adds it, as for every link. The props parse compares literal segments with their case, so `new Href("/About")` fails for `app/about/page.tsx`, although the server redirects `/About` to `/about` ([One URL per page](routing.md#one-url-per-page)). The `LinkGenerator` overloads that take an `HttpContext` add the request's base path, so pass them `pathBase: PathString.Empty`.
- **Binding.** No query value or route value binds to an `Href`, also through `[AsParameters]`. A URL from the request, such as a `returnUrl`, stays a `string`, checked with `Page.IsLocalUrl` ([What a loader returns](#what-a-loader-returns)).
  - An action input reads an `Href` from JSON, as a server action called with an object sends it, checked for its shape only.
  - Form binding fills one only from a field named after the constructor's parameter (`next.url` for a property `Next`), also checked for its shape only. The field `next` that a form posts never binds: it leaves an `init` property `null` and fails a positional record's post with 400.
  - So a `[FromForm]` input takes a `string` and makes the `Href` with `Href.TryCreate`.

### Page packages

A [page package](page-packages.md) mounted in the app adds its pages to the app's routes. `routePatterns`, `Route`, `RouteParams`, `route()` and `Href` hold each page at its mounted URL, with the prefix's values first. The app links to them as to its own:

```ts
route('/[tenant]/help/articles/[slug]', { tenant, slug })
```

The maps (`pages`, `layouts`, `forms`, `api`, `EndpointParams`, `serverActions`) hold only what the app maps itself, its own pages under the prefix included.

A package's loaders, actions and endpoints are typed in the generated file the package ships. It is keyed below the mount, so it is the same wherever an app mounts the package. The app the package is developed in writes it with `.WriteTypes(path)` on the mount ([A page package's file](../reference/react-api.md#a-page-packages-file)). A page the app replaces with `.Override` renders with the package's loader, so it reads its props schema from the package's file: `import { pages } from '@acme/help-center/generated'`.

After updating a package, run `npx netjes generate`. The app's file lists the package's pages, so a release that adds or renames one changes it. A schema that the app's code and a package both read by key is an export the package adds through its mount. Both files hold it ([Schemas the app reads too](page-packages.md#schemas-the-app-reads-too)).

## JSON endpoints

An API is a minimal API endpoint next to the pages. Return `TypedResults` (or declare `Results<...>`) and the endpoint gets request and response schemas in the generated `api` map, keyed by method and route template as written:

```csharp
app.MapGet("/api/projects/{slug}/stats", async Task<Results<Ok<ProjectStats>, NotFound, ForbidHttpResult>> (
        string slug, ClaimsPrincipal user, TaskBoardDb db, CancellationToken cancellationToken) =>
    await db.AccessAsync(slug, user.UserId(), cancellationToken) switch
    {
        null => TypedResults.NotFound(),
        { IsMember: false } => TypedResults.Forbid(),
        var access => TypedResults.Ok(await StatsAsync(db, access.ProjectId, cancellationToken)),
    })
    .RequireAuthorization();
```

```ts
import { useQuery } from '@tanstack/react-query';
import { useHref } from 'netjes';
import { api, endpointUrl } from '../generated/netjes.ts';

async function fetchStats(url: string) {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`Stats request failed with ${response.status}`);
  return api['GET /api/projects/{slug}/stats'].response.parse(await response.json());
}

export function useProjectStats(slug: string) {
  const url = useHref(endpointUrl('GET /api/projects/{slug}/stats', { slug }));
  return useQuery({ queryKey: ['projects', slug, 'stats'], queryFn: () => fetchStats(url) });
}
```

`endpointUrl` fills the route with the encoded `slug`. `useHref` puts the URL under the base path, which a hand-written `` fetch(`/api/projects/${slug}/stats`) `` misses when the app has one ([Endpoint URLs](#endpoint-urls)).

A route group's `"/"` keeps its slash in the key: `app.MapGroup("/api/posts/{slug}/likes").MapGet("/", ...)` is `api['GET /api/posts/{slug}/likes/']`. A JSON endpoint that browsers post to must require a JSON body, so a cross-site form post cannot reach it.

`MapGet` answers `GET` only. A `HEAD` to its URL goes to whatever else matches it, often the not-found page. To answer `HEAD` too, map it with `MapMethods(pattern, [HttpMethods.Get, HttpMethods.Head], handler)`. Its key stays `GET` and the route, as for `MapGet` ([HEAD requests](routing.md#head-requests)).

## Endpoint URLs

`endpointUrl(key, params, search)` from the generated file builds the URL of one of the app's endpoints, with its values encoded. The key is written as in `api`: the method, then the route as the app wrote it. A value that would make a `.`, `..` or empty segment throws. The browser and `fetch` would resolve such a URL to another endpoint, or under `/{**path}` to another site.

```tsx
import { useHref } from 'netjes';
import { endpointUrl } from '../generated/netjes.ts';

endpointUrl('GET /api/posts/{slug}/likes/', { slug: 'hello' });                // '/api/posts/hello/likes'
endpointUrl('GET /api/search', { q: 'net core', take: 10 }, { ref: 'nav' });    // '/api/search?q=net+core&take=10&ref=nav'
<a href={useHref(endpointUrl('GET /llms.txt'))}>llms.txt</a>
```

Every endpoint the app maps that is not a page or an action has keys, JSON or not:

- A JSON endpoint has one key for each of its methods except `HEAD`.
- Any other endpoint, such as a file, a feed, text or a redirect, has a `GET` key if it answers `GET`. It has a `POST` key if it accepts a posted form, that is, it binds a `[FromForm]` parameter, an `IFormFile`, an `IFormFileCollection` or an `IFormCollection`.
- A `POST` endpoint that reads no form, such as a webhook, has no key. Neither has another method of a form endpoint, since a form posts with `get` or `post` ([a form that downloads](actions-and-forms.md#a-form-that-downloads)).

- **Second argument.** `EndpointParams[key]` types it from the endpoint's C# side. It holds each parameter of the route template, typed from the handler parameter that binds it (a `string` when none does). Then it holds each query string value the handler binds, named as binding reads it. `[FromQuery(Name = "v")] int version` is `v`. A member of an `[AsParameters]` type keeps its C# name, such as `Page`, which binding reads in any case. A name the endpoint does not bind is a type error. Parameters that read nothing from the URL are left out: headers, the body, services, `HttpContext`, `CancellationToken`, `ClaimsPrincipal`, and a type with `BindAsync`, which reads the request itself.
- **Third argument.** Its values go in the query string after the typed ones, for keys the endpoint does not bind, such as `utm_source`, or that a `BindAsync` type reads. Its type is `SearchParamsInput`, as for `route()`.
- **Types**, as binding accepts them:
  - A number is a `number`, a `bool` a `boolean`.
  - A string, or another type with `TryParse` (`Guid`, `DateOnly`), is a `string`.
  - An array is a `readonly` list, and `StringValues` a `string` or a list.
  - An enum takes its C# names and its values, `'Open' | 'InProgress' | 0 | 1`. The query string binds those, whatever names the JSON writes with `JsonStringEnumConverter`. A `[Flags]` enum takes any `string` or `number`.
- **Required route values.** A route value is required unless routing fills in a default (`{page=1}`). It is also optional when the template makes it optional (`{id?}`, a catch-all such as `{**path}`) and the handler parameter that binds it can be left out.
  - `{id?}` bound by `int id` is required, since binding answers 400 without a value. Bound by `int? id` it is optional.
  - `{slug}` is required even when the handler takes a `string? slug`, since the template needs it.
  - An optional value that is a whole segment is required when a segment that has to be there follows it. `/a/{x?}/b` does not match `/a/b`, so `x` is required.
  - A query value can be left out when its parameter has a default or a nullable type, and a list always.
- **Leaving values out.**
  - `null` and `undefined` leave a value out. `''` leaves out a route value, while a query value of `''` is written empty (`?q=`), as in `route()`.
  - An optional route value left out drops its segment, or its part of a segment with the `.` before it (`{name}.{ext?}`). A query value left out drops its key.
  - A route value with a default is filled in with the default, unless it is a whole segment at the end of the URL, which is left out.
  - A required route value throws `netjes: endpoint '<key>' needs the route value '<name>'`. So does an optional one left out before a value that is given: for `/a/{x?}/{y?}`, `y` alone would be read as `x`.
- **Encoding.** Route values are encoded with `encodeURIComponent`, except that a `{**path}` value keeps its slashes. A `{*path}` value has them encoded. `URLSearchParams` writes the query string, with a space as `+`. The URL routes to the same endpoint as the one `LinkGenerator` writes, but the text can differ: a value equal to its default is kept, for example.
- **Base path.** The URL is root-relative and has no base path. Pass it through `useHref` for a `fetch` or an `<a href>`, as above, so it works under `UsePathBase` ([Base path](routing.md#base-path)). `<Link>` refuses it as a type error. An endpoint is not a page, and a client navigation to it asks the server for a page first ([Endpoints next to pages](routing.md#endpoints-next-to-pages)).
- **Page package endpoints.** The endpoints a [page package](page-packages.md) maps through its mount have no keys in the app's file. That file holds the app's own endpoints only, below a mount's URL too. The package's own file has them, keyed by their route below the mount (`POST /messages`). Its `endpointUrl()` gives a URL below the mount, without the prefix's values. Pass it through the `useHref` that file exports, which puts the mount and the base path in front (`/help/messages`).
- **Endpoints without keys.**
  - Netjes's own endpoints: `/_netjes/image`, `/_netjes/antiforgery` and the vitals beacon, which `MapPages()` maps, and the locale redirect (`MapLocaleRedirect`).
  - Server actions and page actions, which `serverActions` and `<Form>` call.
  - Endpoints that name no HTTP method (`app.Map`, `MapHealthChecks`, `MapFallback`).
  - Static assets (`MapStaticAssets`).
  - MVC conventional routes, whose actions share one route.
- **Endpoints with keys.** `MapSitemap` and `MapRobotsTxt` have keys (`GET /sitemap.xml`, `GET /robots.txt`). So does an endpoint marked `ExcludeFromDescription`, which leaves it out of OpenAPI only. An MVC attribute route has a key, with its route values as strings and no query values, because MVC reports no binding for an action's parameters.
- **Regenerating.** The keys and types follow the C# side at generation. Run `npx netjes generate` after changing an endpoint, and a renamed route or parameter is a type error where the old one is used. Once any component calls `endpointUrl`, every template reaches the browser in the chunk that holds the file. Pages share that chunk, also those that never call it ([Security](security.md#errors-and-configuration)).

## Server-sent events beside the pages

For updates the server pushes, such as a build log or notifications, map an endpoint that returns .NET's `TypedResults.ServerSentEvents`. Read it in the browser with `EventSource`:

```csharp
app.MapGet("/api/notifications", (NotificationFeed feed, CancellationToken cancellation) =>
    TypedResults.ServerSentEvents(feed.FollowAsync(cancellation), eventType: "notification"));
```

```tsx
import { useEffect, useState } from 'react';
import { useHref } from 'netjes';
import { endpointUrl } from '../generated/netjes.ts';

export function useLatestNotification() {
  const url = useHref(endpointUrl('GET /api/notifications'));
  const [latest, setLatest] = useState<string>();
  useEffect(() => {
    const events = new EventSource(url);
    events.addEventListener('notification', (event) => setLatest(event.data));
    return () => events.close();
  }, [url]);
  return latest;
}
```

An event stream is not JSON, so it has no entry in `api`. It has an `endpointUrl` key, and `useHref` puts the base path in front. Netjes tells proxies not to buffer it and keeps it out of the output cache. A stream that writes its events by hand declares its type with `.Produces(200, contentType: "text/event-stream")`. Idle timeouts, request timeouts and compression are in [Streamed responses through proxies](deployment.md#streamed-responses-through-proxies).

## Server state with TanStack Query

Netjes provides a TanStack Query `QueryClient`: one per render on the server, and one per page load in the browser, which lasts across client navigations. No provider is needed. A loader seeds it with `.WithQuery(key, data)`. A component that calls `useQuery` with the same key renders that data on the server and on the first client render, without waiting for a fetch:

```csharp
app.MapPageLoader("/blog/[slug]", (string slug, PostStore store) =>
    store.Find(slug) is { } post
        ? Page.Props(new PostProps(ToDetail(post)))
            .WithQuery(["likes", slug], new LikesResponse(slug, store.LikesOf(slug)))
        : Page.NotFound());
```

```tsx
import { useQuery } from '@tanstack/react-query';

const likes = useQuery({ queryKey: ['likes', slug], queryFn: () => fetchLikes(slug) });
// likes.data is there on the first render
```

Define each query key in one place per side (a function in C#, a key factory in TypeScript) so the seed and the query match. Layout loaders seed queries too.

- Seeded data is fresh for the client's `staleTime`, one minute by default, then fetched again. Data the browser fetched more recently is kept: an older payload, such as an output-cached page or a page shown again on back, does not replace it. Netjes moves the server's timestamps onto the browser's clock first, so a wrong clock does not skew freshness.
- `staleTime` and `Cache-Control` belong to different caches, and neither reads the other.
  - `staleTime` is how long the page's TanStack Query cache counts a query's data as fresh. While data is fresh, a mount or a window focus does not call the `queryFn`, whatever `Cache-Control` the earlier answer came with. An endpoint that answers `no-cache` is not asked again until the query is stale.
  - A refetch of a stale query, or of one that `.Invalidate(key)` names, does call the `queryFn`. A `fetch` in it goes through the browser's HTTP cache. The cache answers when the earlier answer is still fresh by its `Cache-Control` (`max-age`). Otherwise the request goes to the server.
  - A `staleTime` of 0 leaves a query to the HTTP cache. The query is stale at once, so every mount and window focus refetches it, and the endpoint's `Cache-Control` decides how often that reaches the network. A seeded query is then fetched again as it mounts.
  - Headers of an endpoint that is not a page: [Caching](caching.md#endpoints-that-are-not-pages).
- After a server action, `.Invalidate(key)` refetches the queries under a key and `.WithQuery(key, data)` sets one, without a refetch ([Actions and forms](actions-and-forms.md#revalidation)).
- An action or form post that signs someone in or out clears the client, seeded queries included, in every tab of the app ([Signing in and out](actions-and-forms.md#signing-in-and-out)).
- A query whose fetch fails is tried three more times, after 1, 2 and 4 seconds, before it shows the error. A failed mutation is not tried again. These are TanStack Query's defaults.
  - `netjes({ query: { defaultOptions: { queries: { retry: 1, retryDelay: 500 } } } })` sets other numbers for the whole app. There they can only be plain values, since they are written into the bundle ([Vite plugin](../reference/vite-plugin.md#options)).
  - A function, such as a `retry` that inspects the error, goes on the query: `useQuery({ retry })`.
  - Component tests try a failed query as often as the app does, without the waits ([Testing](testing.md#queries-that-fail)).
- Configure the client in `vite.config.ts` with `netjes({ query: { defaultOptions } })`, or remove it with `netjes({ query: false })` ([Vite plugin](../reference/vite-plugin.md)).

## Slow data: `Page.Defer`

A slow, non-essential value such as comments or an activity feed follows the page instead of holding it up. Make the prop a `Deferred<T>` and fill it with `Page.Defer(...)`:

```csharp
public sealed record TaskPageProps(TaskDetail Task, Deferred<IReadOnlyList<ActivityItem>> Activity);

// A task of its own: give it its own DbContext, never the request's.
Page.Props(new TaskPageProps(task, Page.Defer(ActivityAsync(contexts, projectId, number, http.RequestAborted))));

// Or let Netjes run the work in a DI scope of its own, started once the page's payload is written:
// a scoped DbContext from that scope is not shared with the request's loaders.
Page.Props(new TaskPageProps(task, Page.Defer(services =>
    LoadActivityAsync(services.GetRequiredService<TaskBoardDb>(), projectId, number, http.RequestAborted))));
```

The generated schema types the prop with `deferred(...)` from `netjes/zod`, as a promise whose value is validated when it arrives. Read it with React's `use()` inside a Suspense boundary, or let the folder's `loading.tsx` be the fallback:

```tsx
function ActivityFeed({ activity }: { activity: PromiseLike<ActivityItem[]> }) {
  const items = use(activity);
  return <ol>{items.map((item) => <li key={item.id}>{item.summary}</li>)}</ol>;
}

<Suspense fallback={<p>Loading activity…</p>}>
  <ActivityFeed activity={activity} />
</Suspense>
```

The page goes out first, and each value streams in when its task completes, on documents and client navigations alike. [Rendering and streaming](rendering-and-streaming.md) covers what crawlers, the static export and browsers without JavaScript get, timeouts and errors.
