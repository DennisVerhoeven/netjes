# Static export

This guide is for app developers who want to publish a Netjes app, or part of one, as static files on a host without .NET: what `netjes export` writes, how dynamic pages list their URLs, what cannot be exported, the sitemap, `robots.txt` and other files from endpoints, and how exported pages behave in the browser, Content-Security-Policy included. It is the counterpart of Next.js's `output: 'export'`. The command's options are in the [CLI reference](../reference/cli.md#netjes-export).

## What the export does

```bash
npx netjes export          # builds, then writes out/
npx netjes export site     # into site/ instead
npx netjes export --no-build
```

`netjes export` builds the app (as `netjes build` does), runs it once in Production, and requests every page through it over HTTP: the same pipeline a visitor hits, so loaders, layout loaders, middleware and output caching apply as usual. It writes:

- `out/index.html` for `/`, and `out/<path>/index.html` for every other page,
- `out/404.html`, the not-found page,
- `out/sitemap.xml` and `out/robots.txt` when the app maps `MapSitemap` and `MapRobotsTxt`, the sitemap listing only pages the export writes ([below](#sitemap-and-robotstxt)),
- a file at its URL for each endpoint marked `.IncludeInExport()`, such as `out/llms.txt` ([below](#other-endpoints-as-files-includeinexport)),
- [social image files](#social-image-files) at the URLs the exported pages use,
- a copy of the client build (`dist/client`, excluding Vite's `.vite/` folder and the source copies of social images), which holds the [icon and manifest files](metadata.md#icons-and-the-manifest) from the root of `app/`, so the exported pages link and the static host serves them.

As with Next.js, the loaders run once, at export time. The pages then hydrate in the browser as usual.

## Social image files

The export writes the [static](metadata.md#social-image-files) and [generated](metadata.md#generated-social-images) social images that apply to its pages. A generated image runs its own C# image loader, if mapped, and the Node sidecar. The image endpoint inherits the page's authorization and must be available to an anonymous request. For a dynamic page it uses the concrete URLs from `.StaticParams(...)`, so a generated image for `/blog/hello` goes under `out/blog/hello/` with the same filename the page links, even if it is inherited. Shared static images are written once. The export includes the route folder files even when a page overrides one in its metadata. The request must return 200 with the expected image type, or the export fails.

The image's hash query is not part of its filename. The export does not copy the alt text file or the source path with route groups and parameter names. Under a base path, it requests the images there, but writes them from the root of the output, just as it writes the HTML.

The export follows live routing for generated image URLs. If an app endpoint wins a card URL for an exported page, the export fetches its PNG even without `.IncludeInExport()`. An included endpoint that already writes the URL supplies the file. The export stops before replacing output if routing is ambiguous at a planned PNG URL, or if an included endpoint loses the URL to a generated image or to the static social image middleware. This applies even when the page is excluded or its route value is absent from `.StaticParams(...)`. Resolve a routing tie by changing an endpoint's path or order. If an included endpoint loses the URL, give it another path or exclude it from export.

## Dynamic pages: StaticParams

A page with route parameters is exported once for each set of values its loader lists with `.StaticParams(...)`, like `generateStaticParams`:

```csharp
app.MapPageLoader("/blog/[slug]", (string slug, PostStore store) => /* ... */)
    .StaticParams<PostStore>(store => store.All.Select(post => new { slug = post.Slug }));

app.MapPageLoader("/docs/[...path]", (string path, DocsStore docs) => /* ... */)
    .StaticParams<DocsStore>(docs => docs.All.Select(doc => new { path = doc.Path.Split('/') }));
```

- One object per page, with a property for each route parameter. A catch-all takes an array of segments (or a string with `/` between them); an optional catch-all may leave it out.
- `.StaticParams<TService>(service => ...)` resolves the service for you; `.StaticParams(services => ...)` takes the `IServiceProvider`, in a scope of its own.
- Each value becomes a directory name, so it must not be empty, `.` or `..`, or contain `/`, `\`, `:` or a NUL character. The export refuses it otherwise.
- `MapSitemap` uses the same lists for the dynamic pages in `sitemap.xml` (see [metadata](metadata.md)).

With [locale routing](routing.md#locales), the export fills `[lang]` from `SupportedCultures` and includes each locale URL that routes to the intended page pattern. A page such as `app/[lang]/about/page.tsx` needs no `.StaticParams(...)`. For `app/[lang]/posts/[slug]/page.tsx`, give each row a `slug` to export it in every culture, or give it a `slug` and a `lang` to export it in that culture only.

Every listed page must answer 200. A loader that returns `Page.NotFound()` for a listed value fails the export, naming the URL.

## What cannot be exported

`.ExcludeFromExport()` leaves a page out, on its loader, its page action or `MapPages()`. On a layout loader, it leaves out every page below the layout:

```csharp
app.MapPageLoader("/guestbook", (GuestbookStore store) => /* ... */).ExcludeFromExport(); // needs a server
```

Without it, the export stops before it writes anything, naming each problem, when a page:

- has route parameters and has no `.StaticParams(...)`. With locale routing enabled, the locale parameter is filled automatically,
- has a page action (`MapPageAction`), since form posts need a server,
- requires authorization, through `RequireAuthorization()` on it or a layout loader above it, a policy or requirements (`IAuthorizationRequirementData`) in its metadata, or a fallback policy (unless the page is `.AllowAnonymous()`),
- would write the same file as another page on some file system: paths that differ only in case, Unicode normalisation or trailing dots and spaces, or a `.StaticParams` value that lands on another page's URL,
- would write the same file as `404.html`, the export's own `.netjes-export` marker or an endpoint written as a file ([below](#other-endpoints-as-files-includeinexport)), or needs a directory where one of those is a file,
- has a path segment that Windows reserves for a device (`con`, `nul.txt`, `com1`).

The pages of a mounted [page package](page-packages.md) are planned by the same rules, inside the app's layouts and the package's. A package with a page action, a page that needs a signed-in user or a dynamic page without static parameters stops the export, so an app that exports its site leaves such a package's pages out on its mount, which covers the package's file pages and the pages its loaders serve:

```csharp
app.MapHelpCenter("/help").ExcludeFromExport();
```

That leaves the app's own pages under the prefix alone: they are written, or need `.ExcludeFromExport()` of their own. The exported `404.html` is the not-found page the app renders for a URL that no page serves: the root `not-found.tsx`, unless a mount takes that URL, as a mount at the root URL does in an app without a root `not-found.tsx`, and a mount at a single value, such as `/[tenant]`, does in any app, so the package's not-found is written. It is rendered as a visitor without a user sees it: a layout loader whose authorization refuses that visitor, its own or `MapPages()`'s, does not run, and the page renders inside the layouts above that loader's layout. The package's chunks are in the client build all the same, and so in the export's copy of it.

Server actions, minimal APIs that are not marked `.IncludeInExport()`, `/_netjes/antiforgery`, web vitals collection and the image endpoint have no static counterpart: an exported page that calls them gets the static host's 404. `<Image>` points its `src` and `srcset` at the image endpoint, so give images on exported pages `unoptimized`, which uses the file as it is.

### Loaders that read the query string

The export requests each URL without a query string, and a static host serves the file it wrote for every query string: `/blog?tag=react` gets `blog/index.html`, which the loader rendered with no tag. A page whose loader reads the query string is still exported, as the page without one, and the export logs a warning in the category `Netjes.Export.QueryString` for that loader. It does the same for a layout loader that reads the query string above a page it writes, naming the pages below the layout. The warning does not change the exit code (a loader that requires the value fails the export, as below):

```text
warn: Netjes.Export.QueryString[0]
      app/blog/page.tsx reads 'tag' from the query string, but netjes export writes /blog without one, and a static host serves that file for every query string. To export a page for each value, make it a route parameter with .StaticParams(...); to keep the page on a server, exclude it with .ExcludeFromExport().
```

There are two fixes:

- Make the value a route parameter and list its values with `.StaticParams(...)`: `/blog/tags/[tag]` instead of `/blog?tag=`, exported once for each tag.
- Keep the page on a server: `.ExcludeFromExport()` on its loader, or on the layout loader for every page below the layout.

If the page without a query string is what the static site should show, keep it, and set the category's log level to `Error` (`Logging:LogLevel:Netjes.Export.QueryString`, see [logs](deployment.md#logs)) to silence the warning. That silences it for every loader and every endpoint marked `.IncludeInExport()`, including those added later; the export's own messages, in `Netjes.Export.StaticExportService`, still appear.

A loader that requires the value cannot be exported as it is. A parameter with no default value and a type that is not nullable, such as `int page`, or `string q` with nullable reference types on, has to have one: minimal APIs answer 400 to the export's request without it, so the export fails on that page, and a layout loader that requires one fails every page below it. The warning then says so, names only the keys the loader requires, and adds a third fix: give the parameter a default value or a nullable type (`int page = 1`, `string? q`) to export the page without one. An array never requires a value: without one, it binds an empty array.

A parameter counts when minimal API binding takes its value from the query string: one marked `[FromQuery]`, which the warning names by the attribute's `Name` when it has one, or one without a binding attribute that is a string or a type with `TryParse` whose name is no route parameter's, or an array of those or `StringValues`, whatever its name, since a route value binds only to a single value (see [route warnings](routing.md#a-loader-parameter-that-reads-the-query-string-instead-of-a-route-value)). Members of an `[AsParameters]` type count as parameters. The check cannot see a loader that reads `HttpContext.Request.Query` itself, or a parameter whose type binds itself with `BindAsync`. A layout loader's warning names the pages below the layout and never `404.html`, which the export renders under the root layout too, so a root layout loader that reads the query string renders that file without one as well. Nor can it see code in the browser, where `useSearchParams()` sees no query string on an exported page either (see [In the browser](#in-the-browser)).

## Sitemap and robots.txt

An app that maps `MapSitemap` and `MapRobotsTxt` ([metadata](metadata.md#sitemap-and-robots)) gets both files in the export. The export requests them from the app after the pages, as it requests the pages, and writes what the app answers:

- `sitemap.xml` lists the pages the export writes in the order it writes them, including localized pages and those from `.StaticParams(...)`. `.ExcludeFromSitemap()` removes pages from both the exported and served sitemap, including a page package's pages when applied to its mount. `.ExcludeFromExport()` removes a page from the export and its sitemap.
- `robots.txt` is the file the app serves: its `Disallow` or `Allow` lines and its `Sitemap:` line.

The generated alternate links in exported pages and the sitemap point to locales present in the export. With `PrefixDefaultLocale = false`, the default culture's unprefixed page supplies `x-default` when the export writes it. In prefix mode, the static host has no locale redirect, so the exported pages and sitemap omit `x-default`. For an export hosted under a subdirectory, the public site URL and the app's base path together give the URL prefix.

Both build their URLs from the `siteUrl` that the app passes to `MapSitemap` and `MapRobotsTxt` when it runs in the Production environment, which is the environment the export runs in unless `ASPNETCORE_ENVIRONMENT` says otherwise ([environment variables](../reference/cli.md#environment-variables)). Pass the static host's URL there, for example from configuration, with the app reading `app.Configuration["SiteUrl"]`:

```bash
SiteUrl=https://www.example.com npx netjes export
```

When that URL is a loopback address, such as the `http://localhost:5080` that the [metadata guide's example](metadata.md#sitemap-and-robots) falls back to, the export still writes both files, and logs a warning for each in `Netjes.Export.StaticExportService`, since their links would point at the machine of whoever opens them:

```text
warn: Netjes.Export.StaticExportService[0]
      /sitemap.xml is written with the site URL http://localhost:5080, a loopback address, so its links point at the machine of whoever opens them. Pass the static host's URL to MapSitemap and MapRobotsTxt in the Production environment that netjes export runs in, for example through configuration.
```

With `Netjes:SiteUrl` set, `app.MapSitemap()` and `app.MapRobotsTxt()` take it, and the pages' relative metadata URLs resolve against it too ([the metadata base](metadata.md#the-metadata-base)): `Netjes__SiteUrl=https://www.example.com npx netjes export` sets it for the export. When it is a loopback address the export warns once more, for the pages:

```text
warn: Netjes.Export.StaticExportService[0]
      The pages are written with the site URL http://localhost:5080 (Netjes:SiteUrl), a loopback address, so their absolute metadata URLs point at the machine of whoever opens them. Set Netjes:SiteUrl to the static host's URL in the Production environment that netjes export runs in.
```

To leave either file out of the export, add `.ExcludeFromExport()` to its Map call: `app.MapSitemap(siteUrl).ExcludeFromExport()`. `robots.txt` always has a `Sitemap:` line, so when you leave the sitemap out, leave `MapRobotsTxt` out too, or its `Sitemap:` line names a file the static host does not have.

A `robots.txt` or `sitemap.xml` in `public/`, which the build copies into the client build, or one that a Vite plugin writes there, next to the matching Map call fails the export before it writes anything. The app serves the client build ahead of routing, so that file is what a server answers at the URL, and the endpoint never runs there. Remove the file or the Map call, or keep the file and add `.ExcludeFromExport()` to the Map call.

## Other endpoints as files: IncludeInExport

`.IncludeInExport()` writes a `GET` endpoint of the app into the export as a file at its URL, like a Next.js route handler with `dynamic = 'force-static'`. `MapSitemap` and `MapRobotsTxt` carry it already:

```csharp
app.MapGet("/llms.txt", (DocsStore docs) => Results.Text(docs.Index(), "text/plain")).IncludeInExport();
app.MapGroup("/feeds").MapGet("news.xml", (PostStore posts) => Results.Text(posts.Rss(), "application/rss+xml")).IncludeInExport();
```

The export requests each one after the pages and `404.html`, with a `GET` and no query string, and writes the body of a 200 byte for byte: `out/llms.txt` and `out/feeds/news.xml`, since a route group's prefix is part of the URL. Only the body is written. The response's headers, `Content-Type` and `Cache-Control` among them, are not, and the static host sends its own; most choose the type from the file's extension. Any other status, a redirect included, fails the export, naming the URL. `.ExcludeFromExport()` wins over `.IncludeInExport()` on the same endpoint, and `.IncludeInExport()` on a page's loader or on `MapPages()` changes nothing, since pages are exported anyway.

The export stops before it writes anything, naming the endpoint, when one marked `.IncludeInExport()`:

- does not answer `GET`, as one mapped with `MapPost` alone; `MapMethods` with `GET` among its methods counts, and so does `Map`, which answers every method,
- has route parameters, such as `/feeds/{name}.xml`, since the export writes each endpoint once,
- has a path segment that cannot be a file or directory name: `.`, `..`, or one with `\`, `:` or a NUL character,
- has a URL whose last segment has no file extension (`/feed` rather than `/feed.xml`), which a static host needs to send the file with its type,
- requires authorization, through `RequireAuthorization()` on it or on its route group, a policy or requirements (`IAuthorizationRequirementData`) in its metadata, or a fallback policy (unless it is `.AllowAnonymous()`),
- has the path of a file in the client build, such as one copied from `public/` ([above](#sitemap-and-robotstxt)), where paths that differ only in case, Unicode normalisation or trailing dots and spaces count as one, as Windows and macOS treat them,
- would write the same file as a page, `404.html`, the `.netjes-export` marker or another such endpoint, compared the same way, or would be a file where one of those needs a directory, or the other way round (`/notes.txt` next to `app/notes.txt/page.tsx`),
- has a path segment that Windows reserves for a device (`con.txt`).

An endpoint that reads the query string is written as it answers without one, and the export warns about it in `Netjes.Export.QueryString`, by the rules for page loaders ([above](#loaders-that-read-the-query-string)):

```text
warn: Netjes.Export.QueryString[0]
      GET /feed.xml reads 'tag' from the query string, but netjes export writes /feed.xml once, without one, and a static host serves that file for every query string. To keep it on a server, exclude it with .ExcludeFromExport().
```

One that requires a value there, through a parameter with no default value and a type that is not nullable, answers 400 to the export's request, so the export fails on it, and its warning says so.

## Where the output goes

The output directory is replaced as a whole, so it is checked before anything is written to it. It must be inside the app, and must not overlap `app/`, `public/`, `dist/` or the folder of the generated types. An existing directory is replaced only when it is empty or a previous export, which the export marks with a `.netjes-export` file. A folder name that starts with two dots, such as `..site`, is an ordinary name; only `..` itself means the folder above.

`netjes export` checks the first rule before it builds, against the project folder: the folder it runs in, with the app's `.csproj`, or the one `--cwd` names. On macOS and Linux it takes that folder by its real path, with any symlink resolved, as the app sees its own folder, and resolves a relative output folder against it. A folder outside the project folder, or the project folder itself, ends the command with exit code 1 before anything is built. On macOS and Windows that check ignores letter case, as .NET does. After the build, the app checks every rule before it renders a page, against `Netjes:Root`, which is the project folder unless it is set.

`netjes export --no-build` skips what `netjes build` does (the types and both Vite bundles) and the command's own check of the folder, and leaves every rule to the app. It still resolves a relative output folder against the project folder, by its real path on macOS and Linux, as above. So an app whose `Netjes:Root` is a folder above the project folder can export to a folder inside that one, such as `../site`; and a folder the app refuses costs a compile and a start before the export stops.

## Under a base path

An app mounted under a path, with `app.UsePathBase("/docs")` and `netjes({ basePath: '/docs' })` ([deployment](deployment.md#proxies-and-base-paths)), exports for a static host that serves the output at that path, `https://www.example.com/docs/`. `npm run build` records the plugin's `basePath` in the client build (`dist/client/.vite/base-path.json`), and the export requests every page, `404.html` and every file under it, `/docs/about` for `out/about/index.html`, so `UsePathBase` sees it as it does on a server. The pages' scripts and stylesheets, their icon and manifest links, their redirects and their links' base path, and the URLs in `sitemap.xml` and `robots.txt`, carry `/docs`, as the server writes them. The files are still written from the root of the output: `out/about/index.html`, not `out/docs/about/index.html`.

Set the same path on both sides: the export does not compare them. A client built with a `basePath` that the app does not mount usually gets 404 for the export's requests, and the export fails, naming each URL. But where something else of the app answers under that path (an endpoint at `/docs`, say), the export writes that answer instead and succeeds. A client built without one is exported at the root, whatever the app mounts. Build the client again after changing it: `netjes export` does, unless it runs with `--no-build`.

## Redirects

A page whose loader returns `Page.Redirect(url)` is written as a small page that refreshes to the target, with a link to it, the target written exactly as the loader sent it. Other redirects fail the export, naming the URL:

- a redirect the page did not make itself: a login redirect, HTTPS redirection, a URL rewriter rule,
- one that points at the export server's own address (use a relative URL),
- a target that is neither a path on the site nor an http(s) URL,
- a target that starts with a quote, which a meta refresh would drop.

## In the browser

Exported pages carry no antiforgery token, since there is no server to check it. They hydrate as usual, and links and `router.push` work, but every navigation is a full page load: the client router asks for the next page's data, gets a static HTML file instead, and loads it as a document. Assets are linked from the site root, or from the [base path](#under-a-base-path) the client was built for, so serve the export there.

Query strings reach no loader, since the loaders ran at export time (see [above](#loaders-that-read-the-query-string)), and no hook either. On an exported page, `useSearchParams()` reads the URL the page was exported for, which has no query string, whatever the address bar shows: it returns an empty `URLSearchParams`, and with a schema, what the schema makes of no values. For the same reason, `<Link>` never marks a link with a query parameter as the current page there. Until the router reads the address itself, read `window.location.search` in an effect, and parse it with the schema you would give `useSearchParams`:

```tsx
import { useEffect, useState } from 'react';
import { z } from 'zod';

const filters = z.object({ tag: z.string().optional() });

// On an exported page: the query string in the address bar, once the page has hydrated.
function useExportedSearch() {
  const [search, setSearch] = useState<z.infer<typeof filters>>({});
  useEffect(() => {
    const parsed = filters.safeParse(Object.fromEntries(new URLSearchParams(window.location.search)));
    if (parsed.success) setSearch(parsed.data);
  }, []);
  return search;
}
```

The first render matches the exported HTML, as hydration needs, and the effect then renders the page again with the values. Every navigation on an exported site loads a document, so the effect runs for each URL. `Object.fromEntries` keeps the last value of a key that repeats; `getAll(key)` on the `URLSearchParams` reads every value.

The redirect of another spelling of a page's URL ([One URL per page](routing.md#one-url-per-page)) is the server's, and the export writes none. It requests each page at its file's spelling and writes it where it always has, `out/about/index.html` for `/about`, whatever `RedirectLiteralCase` and `TrailingSlash` say. What `/About` or `/about/` answers on a static host is up to that host.

## Deferred values and Suspense

Each page is exported as a complete document, the one crawlers get (see [rendering](rendering-and-streaming.md#complete-documents)). The export waits for the page's `Page.Defer` values, up to `StreamTimeout`, and writes what they render in place of their Suspense fallback (`loading.tsx`, or a `<Suspense>` in the page), with no script to reveal it. So an exported page shows its deferred content without JavaScript, and under a static host's Content-Security-Policy that runs no inline script.

The values also follow in inline scripts, for the client to hydrate that content. Under a policy that blocks those scripts, the content shows on load but its boundary does not hydrate: the first update that renders the boundary again (a state change in the page around it) replaces it with the fallback, for good. Two ways out:

- keep `Page.Defer` out of exported pages that update around their deferred content, or
- list the scripts' hashes in the host's policy, next to `CSP_SCRIPT_HASHES` from `netjes`, the hashes of the inline scripts that every document carries with the same text, such as the bootstrap (`NetjesContentSecurityPolicy.ScriptHashes` in C#; see [security](security.md#hash-based)). In an exported file those scripts are fixed text, and change only when a value does, so their hashes change only when you export again with other data.

A value that fails, or misses `StreamTimeout`, leaves its fallback in the file, and the nearest `error.tsx` replaces it once JavaScript runs. The export logs a warning and still succeeds.
