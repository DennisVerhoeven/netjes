# Static export

`netjes export` publishes a Netjes app, or part of one, as static files for a host without .NET. It is the counterpart of Next.js's `output: 'export'`. The command's options are in the [CLI reference](../reference/cli.md#netjes-export).

## What the export does

```bash
npx netjes export          # builds, then writes out/
npx netjes export site     # into site/ instead
npx netjes export --no-build
```

`netjes export` builds the app as `netjes build` does and runs it once in Production. It then requests every page over HTTP through the same pipeline a visitor hits, so loaders, layout loaders, middleware and output caching apply as usual. It writes:

- `out/index.html` for `/`, and `out/<path>/index.html` for every other page.
- `out/404.html`, the not-found page.
- `out/sitemap.xml` and `out/robots.txt` when the app maps `MapSitemap` and `MapRobotsTxt`. The sitemap lists only the pages the export writes ([below](#sitemap-and-robotstxt)).
- A file at its URL for each endpoint marked `.IncludeInExport()`, such as `out/llms.txt` ([below](#other-endpoints-as-files-includeinexport)).
- [Social image files](#social-image-files) at the URLs the exported pages use.
- A copy of the client build (`dist/client`), without Vite's `.vite/` folder and the source copies of social images. The copy holds the [icon and manifest files](metadata.md#icons-and-the-manifest) from the root of `app/`, so the exported pages link them and the static host serves them.

The loaders run once, at export time. The pages then hydrate in the browser.

## Social image files

The export writes the [static](metadata.md#social-image-files) and [generated](metadata.md#generated-social-images) social images that apply to its pages.

- A generated image runs its own C# image loader, if mapped, and the Node sidecar.
- The image endpoint inherits the page's authorization and must answer an anonymous request.
- A dynamic page uses the concrete URLs from `.StaticParams(...)`. A generated image for `/blog/hello` goes under `out/blog/hello/`, with the filename the page links, even if the image is inherited.
- Shared static images are written once.
- The files of a route folder are exported even when a page overrides one in its metadata.
- Each request must return 200 with the expected image type, or the export fails.
- The image's hash query is not part of its filename.
- The alt text file and the source path, with route groups and parameter names, are not copied.
- Under a base path, the export requests the images there but writes them from the root of the output, as it writes the HTML.

The export follows live routing for generated image URLs. If an app endpoint wins a card URL for an exported page, the export fetches its PNG even without `.IncludeInExport()`. An included endpoint that already writes the URL supplies the file.

The export stops before it replaces any output in two cases:

- Routing is ambiguous at a planned PNG URL. Change an endpoint's path or order to resolve the tie.
- An included endpoint loses its URL to a generated image or to the static social image middleware. Give the endpoint another path or exclude it from the export.

Both cases hold even when the page is excluded or its route value is absent from `.StaticParams(...)`.

## Dynamic pages: StaticParams

A page with route parameters is exported once for each set of values that `.StaticParams(...)` lists, like `generateStaticParams`:

```csharp
app.MapPageLoader("/blog/[slug]", (string slug, PostStore store) => /* ... */)
    .StaticParams<PostStore>(store => store.All.Select(post => new { slug = post.Slug }));

app.MapPageLoader("/docs/[...path]", (string path, DocsStore docs) => /* ... */)
    .StaticParams<DocsStore>(docs => docs.All.Select(doc => new { path = doc.Path.Split('/') }));
```

- Return one object per page, with a property for each route parameter.
- A catch-all takes an array of segments, or a string with `/` between them. An optional catch-all can be left out.
- `.StaticParams<TService>(service => ...)` resolves the service. `.StaticParams(services => ...)` takes the `IServiceProvider`, in a scope of its own.
- Each value becomes a directory name. The export refuses one that is empty, `.` or `..`, or that contains `/`, `\`, `:` or a NUL character.
- `MapSitemap` uses the same lists for the dynamic pages in `sitemap.xml`, see [metadata](metadata.md).

With [locale routing](routing.md#locales), the export fills `[lang]` from `SupportedCultures` and includes each locale URL that routes to the intended page pattern. A page such as `app/[lang]/about/page.tsx` needs no `.StaticParams(...)`. For `app/[lang]/posts/[slug]/page.tsx`, give each row a `slug` to export the page in every culture. Give it a `slug` and a `lang` to export it in that culture only.

Every listed page must answer 200. A loader that returns `Page.NotFound()` for a listed value fails the export and names the URL.

## What cannot be exported

`.ExcludeFromExport()` leaves a page out, on its loader, its page action or `MapPages()`. On a layout loader, it leaves out every page below the layout:

```csharp
app.MapPageLoader("/guestbook", (GuestbookStore store) => /* ... */).ExcludeFromExport(); // needs a server
```

Without it, the export stops before it writes anything and names each problem, when a page:

- Has route parameters and no `.StaticParams(...)`. With locale routing enabled, the locale parameter is filled automatically.
- Has a page action (`MapPageAction`), since form posts need a server.
- Requires authorization. That means `RequireAuthorization()` on the page or on a layout loader above it, a policy or requirements (`IAuthorizationRequirementData`) in its metadata, or a fallback policy. A page with `.AllowAnonymous()` is exempt from the fallback policy.
- Would write the same file as another page on some file system. That covers paths that differ only in case, Unicode normalisation or trailing dots and spaces, and a `.StaticParams` value that lands on another page's URL.
- Would write the same file as `404.html`, the export's own `.netjes-export` marker or an endpoint written as a file ([below](#other-endpoints-as-files-includeinexport)), or needs a directory where one of those is a file.
- Has a path segment that Windows reserves for a device (`con`, `nul.txt`, `com1`).

The pages of a mounted [page package](page-packages.md) follow the same rules, inside the app's layouts and the package's. A package with a page action, a page that needs a signed-in user or a dynamic page without static parameters stops the export. Leave such a package out on its mount. That covers the package's file pages and the pages its loaders serve:

```csharp
app.MapHelpCenter("/help").ExcludeFromExport();
```

The app's own pages under the prefix stay. They are written, or need their own `.ExcludeFromExport()`.

`404.html` is the not-found page the app renders for a URL that no page serves. That is the root `not-found.tsx`, with two exceptions where a mount takes the URL and the package's not-found is written instead:

- A mount at the root URL, in an app without a root `not-found.tsx`.
- A mount at a single value, such as `/[tenant]`, in any app.

The page renders as a visitor without a user sees it. A layout loader whose authorization refuses that visitor, its own or `MapPages()`'s, does not run, and the page renders inside the layouts above that loader's layout. The package's chunks are in the client build all the same, so they are in the export's copy of it.

These have no static counterpart: server actions, minimal APIs not marked `.IncludeInExport()`, `/_netjes/antiforgery`, web vitals collection and the image endpoint. An exported page that calls one gets the static host's 404. `<Image>` points its `src` and `srcset` at the image endpoint, so give images on exported pages `unoptimized`, which uses the file as it is.

### Loaders that read the query string

The export requests each URL without a query string. A static host serves the same file for every query string. `/blog?tag=react` gets `blog/index.html`, rendered with no tag.

A page whose loader reads the query string is still exported, as the page without one. The export logs a warning in the category `Netjes.Export.QueryString` for that loader, and for a layout loader that reads the query string above a page it writes, and names the pages below the layout. The warning does not change the exit code. A loader that requires the value fails the export (see below).

```text
warn: Netjes.Export.QueryString[0]
      app/blog/page.tsx reads 'tag' from the query string, but netjes export writes /blog without one, and a static host serves that file for every query string. To export a page for each value, make it a route parameter with .StaticParams(...); to keep the page on a server, exclude it with .ExcludeFromExport().
```

There are two fixes:

- Make the value a route parameter and list its values with `.StaticParams(...)`: `/blog/tags/[tag]` instead of `/blog?tag=`, exported once for each tag.
- Keep the page on a server: `.ExcludeFromExport()` on its loader, or on the layout loader for every page below the layout.

If the page without a query string is what the static site should show, keep it and set the category's log level to `Error` (`Logging:LogLevel:Netjes.Export.QueryString`, see [logs](deployment.md#logs)). That silences the warning for every loader and every endpoint marked `.IncludeInExport()`, including ones added later. The export's own messages, in `Netjes.Export.StaticExportService`, still appear.

A loader that requires the value cannot be exported as it is. Minimal APIs answer 400 to the export's request without it, so the export fails on that page. A layout loader that requires one fails every page below it.

A parameter requires a value when it has no default and its type is not nullable. Examples are `int page`, and `string q` with nullable reference types on. The warning then says so, names only the required keys, and adds a third fix: give the parameter a default value or a nullable type (`int page = 1`, `string? q`) to export the page without one. An array never requires a value. Without one, it binds an empty array.

A parameter counts when minimal API binding takes its value from the query string:

- One marked `[FromQuery]`. The warning names it by the attribute's `Name` when it has one.
- One without a binding attribute that is a string or a type with `TryParse`, when its name is no route parameter's.
- An array of those, or `StringValues`, whatever its name. A route value binds only to a single value, see [route warnings](routing.md#a-loader-parameter-that-reads-the-query-string-instead-of-a-route-value).

Members of an `[AsParameters]` type count as parameters.

The check cannot see a loader that reads `HttpContext.Request.Query` itself, a parameter whose type binds itself with `BindAsync`, or code in the browser, where `useSearchParams()` sees no query string on an exported page, see [In the browser](#in-the-browser).

A layout loader's warning names the pages below the layout and never `404.html`. The export renders `404.html` under the root layout too, so a root layout loader that reads the query string renders that file without one as well.

## Sitemap and robots.txt

An app that maps `MapSitemap` and `MapRobotsTxt` ([metadata](metadata.md#sitemap-and-robots)) gets both files in the export. The export requests them after the pages and writes what the app answers:

- `sitemap.xml` lists the pages the export writes, in the order it writes them. That includes localized pages and those from `.StaticParams(...)`. `.ExcludeFromSitemap()` removes pages from the exported and the served sitemap, and from a page package's pages when applied to its mount. `.ExcludeFromExport()` removes a page from the export and its sitemap.
- `robots.txt` is the file the app serves: its `Disallow` or `Allow` lines and its `Sitemap:` line.

The generated alternate links in exported pages and in the sitemap point to locales present in the export. With `PrefixDefaultLocale = false`, the default culture's unprefixed page supplies `x-default` when the export writes it. In prefix mode the static host has no locale redirect, so the exported pages and the sitemap omit `x-default`. For an export hosted under a subdirectory, the public site URL and the app's base path together give the URL prefix.

Both files build their URLs from the `siteUrl` that the app passes to `MapSitemap` and `MapRobotsTxt` in the Production environment. The export runs in Production unless `ASPNETCORE_ENVIRONMENT` says otherwise ([environment variables](../reference/cli.md#environment-variables)). Pass the static host's URL from configuration, with the app reading `app.Configuration["SiteUrl"]`:

```bash
SiteUrl=https://www.example.com npx netjes export
```

If that URL is a loopback address, the export still writes both files and logs a warning for each in `Netjes.Export.StaticExportService`. The [metadata guide's example](metadata.md#sitemap-and-robots) falls back to `http://localhost:5080`, which is one. The links would point at the machine of whoever opens the file:

```text
warn: Netjes.Export.StaticExportService[0]
      /sitemap.xml is written with the site URL http://localhost:5080, a loopback address, so its links point at the machine of whoever opens them. Pass the static host's URL to MapSitemap and MapRobotsTxt in the Production environment that netjes export runs in, for example through configuration.
```

With `Netjes:SiteUrl` set, `app.MapSitemap()` and `app.MapRobotsTxt()` take it, and the pages' relative metadata URLs resolve against it too ([the metadata base](metadata.md#the-metadata-base)). `Netjes__SiteUrl=https://www.example.com npx netjes export` sets it for the export. If it is a loopback address, the export warns once more, for the pages:

```text
warn: Netjes.Export.StaticExportService[0]
      The pages are written with the site URL http://localhost:5080 (Netjes:SiteUrl), a loopback address, so their absolute metadata URLs point at the machine of whoever opens them. Set Netjes:SiteUrl to the static host's URL in the Production environment that netjes export runs in.
```

To leave either file out of the export, add `.ExcludeFromExport()` to its Map call: `app.MapSitemap(siteUrl).ExcludeFromExport()`. `robots.txt` always has a `Sitemap:` line. When you leave the sitemap out, leave `MapRobotsTxt` out too, or its `Sitemap:` line names a file the static host does not have.

A `robots.txt` or `sitemap.xml` next to the matching Map call fails the export before it writes anything. The file can be in `public/`, which the build copies into the client build, or written there by a Vite plugin. The app serves the client build ahead of routing, so a server answers that file at the URL and the endpoint never runs. Remove the file or the Map call, or keep the file and add `.ExcludeFromExport()` to the Map call.

## Other endpoints as files: IncludeInExport

`.IncludeInExport()` writes a `GET` endpoint of the app into the export as a file at its URL, like a Next.js route handler with `dynamic = 'force-static'`. `MapSitemap` and `MapRobotsTxt` carry it already:

```csharp
app.MapGet("/llms.txt", (DocsStore docs) => Results.Text(docs.Index(), "text/plain")).IncludeInExport();
app.MapGroup("/feeds").MapGet("news.xml", (PostStore posts) => Results.Text(posts.Rss(), "application/rss+xml")).IncludeInExport();
```

The export requests each one after the pages and `404.html`, with a `GET` and no query string. It writes the body of a 200 byte for byte: `out/llms.txt` and `out/feeds/news.xml`, since a route group's prefix is part of the URL. Only the body is written. The response's headers, `Content-Type` and `Cache-Control` among them, are not, and the static host sends its own. Most hosts choose the type from the file's extension.

Any other status, a redirect included, fails the export and names the URL. `.ExcludeFromExport()` wins over `.IncludeInExport()` on the same endpoint. `.IncludeInExport()` on a page's loader or on `MapPages()` changes nothing, since pages are exported anyway.

The export stops before it writes anything and names the endpoint, when one marked `.IncludeInExport()`:

- Does not answer `GET`, such as one mapped with `MapPost` alone. `MapMethods` with `GET` among its methods counts, and so does `Map`, which answers every method.
- Has route parameters, such as `/feeds/{name}.xml`, since the export writes each endpoint once.
- Has a path segment that cannot be a file or directory name: `.`, `..`, or one with `\`, `:` or a NUL character.
- Has a URL whose last segment has no file extension (`/feed` rather than `/feed.xml`). A static host needs the extension to send the file with its type.
- Requires authorization. That means `RequireAuthorization()` on it or on its route group, a policy or requirements (`IAuthorizationRequirementData`) in its metadata, or a fallback policy. An endpoint with `.AllowAnonymous()` is exempt from the fallback policy.
- Has the path of a file in the client build, such as one copied from `public/` ([above](#sitemap-and-robotstxt)). Paths that differ only in case, Unicode normalisation or trailing dots and spaces count as one, as Windows and macOS treat them.
- Would write the same file as a page, `404.html`, the `.netjes-export` marker or another such endpoint, compared the same way. It also fails when it would be a file where one of those needs a directory, or the other way round (`/notes.txt` next to `app/notes.txt/page.tsx`).
- Has a path segment that Windows reserves for a device (`con.txt`).

An endpoint that reads the query string is written as it answers without one. The export warns about it in `Netjes.Export.QueryString`, by the rules for page loaders ([above](#loaders-that-read-the-query-string)):

```text
warn: Netjes.Export.QueryString[0]
      GET /feed.xml reads 'tag' from the query string, but netjes export writes /feed.xml once, without one, and a static host serves that file for every query string. To keep it on a server, exclude it with .ExcludeFromExport().
```

An endpoint that requires a value there, through a parameter with no default value and a type that is not nullable, answers 400 to the export's request. The export fails on it, and its warning says so.

## Where the output goes

The export replaces the output directory as a whole, so it checks it before it writes anything:

- The directory is inside the app.
- It does not overlap `app/`, `public/`, `dist/` or the folder of the generated types.
- An existing directory is replaced only when it is empty or a previous export. The export marks its output with a `.netjes-export` file.

A folder name that starts with two dots, such as `..site`, is an ordinary name. Only `..` itself means the folder above.

`netjes export` checks the first rule before it builds, against the project folder. That is the folder it runs in, with the app's `.csproj`, or the one `--cwd` names. On macOS and Linux it takes that folder by its real path, with any symlink resolved, as the app sees its own folder. It resolves a relative output folder against it. A folder outside the project folder, or the project folder itself, ends the command with exit code 1 before anything is built. On macOS and Windows that check ignores letter case, as .NET does.

After the build, the app checks every rule before it renders a page, against `Netjes:Root`. That is the project folder unless it is set.

`netjes export --no-build` skips what `netjes build` does (the types and both Vite bundles) and the command's own check of the folder. The app alone applies the rules. The command still resolves a relative output folder against the project folder, by its real path on macOS and Linux, as above. So an app whose `Netjes:Root` is a folder above the project folder can export to a folder inside that one, such as `../site`. A folder the app refuses costs a compile and a start before the export stops.

## Under a base path

An app mounted under a path, with `app.UsePathBase("/docs")` and `netjes({ basePath: '/docs' })` ([deployment](deployment.md#proxies-and-base-paths)), exports for a static host that serves the output at that path, `https://www.example.com/docs/`.

`npm run build` records the plugin's `basePath` in the client build (`dist/client/.vite/base-path.json`). The export requests every page, `404.html` and every file under it, so `UsePathBase` sees it as it does on a server: `/docs/about` for `out/about/index.html`. These carry `/docs`, as the server writes them:

- The pages' scripts and stylesheets.
- Their icon and manifest links.
- Their redirects and their links' base path.
- The URLs in `sitemap.xml` and `robots.txt`.

The files are still written from the root of the output: `out/about/index.html`, not `out/docs/about/index.html`.

Set the same path on both sides. The export does not compare them:

- A client built with a `basePath` that the app does not mount gets 404 for the export's requests. The export fails and names each URL.
- If something else in the app answers under that path, an endpoint at `/docs` for example, the export writes that answer instead and succeeds.
- A client built without a `basePath` is exported at the root, whatever the app mounts.

Build the client again after changing the base path. `netjes export` does, unless it runs with `--no-build`.

## Redirects

A page whose loader returns `Page.Redirect(url)` is written as a small page that refreshes to the target, with a link to it. The target is written exactly as the loader sent it. Other redirects fail the export and name the URL:

- A redirect the page did not make itself: a login redirect, HTTPS redirection, a URL rewriter rule.
- One that points at the export server's own address. Use a relative URL.
- A target that is neither a path on the site nor an http(s) URL.
- A target that starts with a quote, which a meta refresh would drop.

## In the browser

Exported pages carry no antiforgery token, since there is no server to check it. They hydrate as usual, and links and `router.push` work. Every navigation is a full page load: the client router asks for the next page's data, gets a static HTML file instead, and loads it as a document. Assets are linked from the site root, or from the [base path](#under-a-base-path) the client was built for, so serve the export there.

Query strings reach no loader, since the loaders ran at export time ([above](#loaders-that-read-the-query-string)), and no hook either. On an exported page, `useSearchParams()` reads the URL the page was exported for, which has no query string, whatever the address bar shows. It returns an empty `URLSearchParams`, or with a schema, what the schema makes of no values. For the same reason, `<Link>` never marks a link with a query parameter as the current page there.

Read `window.location.search` in an effect and parse it with the schema you would give `useSearchParams`:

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

The first render matches the exported HTML, as hydration needs. The effect then renders the page again with the values. `Object.fromEntries` keeps the last value of a key that repeats. `getAll(key)` on the `URLSearchParams` reads every value.

The redirect of another spelling of a page's URL ([One URL per page](routing.md#one-url-per-page)) belongs to the server, and the export writes none. It requests each page at its file's spelling and writes it where it always has: `out/about/index.html` for `/about`, whatever `RedirectLiteralCase` and `TrailingSlash` say. What `/About` or `/about/` answers on a static host depends on that host.

## Deferred values and Suspense

Each page is exported as a complete document, the one crawlers get ([rendering](rendering-and-streaming.md#complete-documents)). The export waits for the page's `Page.Defer` values, up to `StreamTimeout`. It writes what they render in place of their Suspense fallback (`loading.tsx`, or a `<Suspense>` in the page), with no script to reveal it. An exported page shows its deferred content without JavaScript, and under a static host's Content-Security-Policy that runs no inline script.

The values also follow in inline scripts, for the client to hydrate that content. Under a policy that blocks those scripts, the content shows on load but its boundary does not hydrate. The first update that renders the boundary again, such as a state change in the page around it, replaces it with the fallback for good. There are two ways out:

- Keep `Page.Defer` out of exported pages that update around their deferred content.
- List the scripts' hashes in the host's policy, next to `CSP_SCRIPT_HASHES` from `netjes`. These are the hashes of the inline scripts that every document carries with the same text, such as the bootstrap (`NetjesContentSecurityPolicy.ScriptHashes` in C#; see [security](security.md#hash-based)). In an exported file those scripts are fixed text. They change only when a value does, so their hashes change only when you export again with other data.

A value that fails, or misses `StreamTimeout`, leaves its fallback in the file, and the nearest `error.tsx` replaces it once JavaScript runs. The export logs a warning and still succeeds.
