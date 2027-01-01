# Routing

This guide is for app developers. It covers how files in `app/` become URLs, how pages link to each other and navigate, and how a component reads the URL. The conventions are the Next.js App Router's; [Coming from Next.js](../coming-from-nextjs.md) lists the differences. C# loaders supply the data for pages and layouts; see [Data loading](data-loading.md).

## Pages

A page is a `page.tsx` file whose default export is a React component. Its folder path under `app/` is its URL:

```text
app/
  layout.tsx                  wraps every page
  page.tsx                    /
  about/page.tsx              /about
  blog/page.tsx               /blog
  blog/[slug]/page.tsx        /blog/hello-world
  docs/[...path]/page.tsx     /docs/getting-started/routing
```

```tsx
// app/about/page.tsx
import type { Metadata } from 'netjes';

export const metadata: Metadata = { title: 'About' };

export default function About() {
  return <h1>About</h1>;
}
```

A page without a C# loader renders with no props. A page with one reads its props through `definePage` and the generated schema. See [Data loading](data-loading.md#reading-props-in-a-page).

Page files are `.tsx` or `.jsx`. Tests next to them (`page.test.tsx`, `page.spec.jsx`) are not pages. Any other file in a folder is an ordinary module you can import.

Each page file becomes an ASP.NET Core endpoint with a route template:

- `blog/[slug]` is `/blog/{slug}`.
- `docs/[...path]` is `/docs/{**path:minlength(1)}`.
- `shop/[[...filters]]` is `/shop/{**filters}`.

`app.MapPages()` maps every page that has no loader of its own, plus a fallback that renders the 404 page. `app.MapPageLoader(pattern, ...)` maps a page with a loader. Pages are endpoints, so the ASP.NET Core matcher decides precedence, and conventions such as `.RequireAuthorization()` work as on any minimal API. The browser never matches routes itself: it asks the server for every page. [ADR 0002](../decisions/0002-server-owns-routing.md) records why.

## Layouts, boundaries and other special files

A folder can hold these files next to its `page.tsx`:

| File | What it does |
|---|---|
| `layout.tsx` | Wraps every page in and below the folder. It stays mounted while the user navigates between those pages, so its state survives. |
| `template.tsx` | Like a layout, but mounted again on every navigation to another path. |
| `loading.tsx` | The [navigation fallback](#while-a-page-loads) and the Suspense fallback for deferred values or code. |
| `error.tsx` | The error boundary for the pages below the folder's layout. |
| `not-found.tsx` | Rendered when the loader of a page in or below the folder returns `Page.NotFound()`. The root one also renders for unknown URLs, except below a [page package's](#page-packages) mount, which renders its own. |
| `forbidden.tsx` | Rendered for `Page.Forbidden()` and for an empty 403 from authorization. |
| `unauthorized.tsx` | Rendered for `Page.Unauthorized()` and for an empty 401 from authorization. |
| `global-error.tsx` | In `app/` only: rendered without any layout when even the error page fails. |
| `default.tsx` | In a `@slot` folder only: what a [parallel route](#parallel-routes) renders when no page in it matches. |

Within one folder they nest as in the App Router: layout, template, error boundary, the `loading.tsx` Suspense boundary, then the folder below or the page.

### Layouts

A layout gets `children` and the page's `params` (`LayoutProps`). The root layout, `app/layout.tsx`, wraps every page. Import the global stylesheet there and set the site's title template:

```tsx
// app/layout.tsx
import { Link, type LayoutProps, type Metadata, useSharedProps } from 'netjes';
import { sharedProps } from '../generated/netjes.ts';
import '../styles/global.css';

export const metadata: Metadata = { title: { default: 'My App', template: '%s · My App' } };

export default function RootLayout({ children }: LayoutProps) {
  const site = useSharedProps(sharedProps);
  return (
    <div>
      <header>
        <Link href="/">{site.siteName}</Link>
      </header>
      <main>{children}</main>
    </div>
  );
}
```

React renders the whole document, as [ADR 0003](../decisions/0003-react-renders-the-whole-document.md) records. Netjes writes `<html>`, `<head>` and `<body>` around the root layout, so a layout returns what goes inside the body. Tags such as `<title>` and `<link rel="icon">` that a layout or page renders end up in the head.

A layout cannot put attributes on `<html>` or `<body>`. A script can, before React hydrates the document. Examples are a theme script written as a [`beforeInteractive` `<Script>`](metadata.md#code-that-runs-before-the-first-paint), a browser extension and a translator.

Netjes renders both elements with `suppressHydrationWarning`. Without it, React in development logs a hydration error for each attribute the element's props lack, such as one a script added. React does not check attributes in production. With the prop, React logs nothing for the attributes of these two elements, `lang` included. When it hydrates the page, it leaves an attribute as the script set it.

In production, a page the browser renders itself because no sidecar was ready loses such attributes: React replaces the attributes of both elements with its own. See [When no sidecar is ready](rendering-and-streaming.md#when-no-sidecar-is-ready).

The `lang` of `<html>` is Netjes's to set: `NetjesOptions.Lang`, or a loader's `PageMetadata.Lang`. See [The `lang` attribute](metadata.md#the-lang-attribute).

The prop also covers text directly in `<body>`, with no element or `<Suspense>` boundary around it. This is text a root layout returns next to `{children}`, or text a page returns outside any element when its layouts add none. React does not compare that text with the server's, in development or in production. When the two differ, nothing is reported and the page keeps the server's text until that text changes.

Put top-level text that can differ between server and browser, such as a time, in an element. Text inside an element is compared as usual.

A mismatch in the head, or in any element in the body, is reported as before; [ADR 0026](../decisions/0026-netjes-html-and-body-skip-reacts-attribute-check.md) records why. The one exception is the text of the `<style>` elements that hold a page's CSS in development, which Vite's client owns once it runs. See [ADR 0035](../decisions/0035-development-styles-are-inlined-from-the-client-build.md).

A layout that needs data gets it from a C# layout loader, `app.MapLayoutLoader(...)`, and declares it with `defineLayout`. See [Layout loaders](data-loading.md#layout-loaders). The loader's conventions, such as `.RequireAuthorization()`, cover every page below it.

### Error, not-found, forbidden and unauthorized pages

An `error.tsx` gets `{ error, reset }` (`ErrorPageProps`):

- `error.status` is the HTTP status of a server answer behind the error, such as the status the server rendered the page with.
- `error.withheld` is true when the message is a stand-in that Netjes wrote for one it does not show. An example is the reason phrase the server sends for an exception while error details are off. Show the message only when it is not withheld.
- `reset()` renders the segment again after an error a segment's boundary caught. On an error page the server rendered, it loads the page from the server again with `router.refresh()`.

```tsx
// app/error.tsx
import type { ErrorPageProps } from 'netjes';

export default function ErrorPage({ error, reset }: ErrorPageProps) {
  return (
    <section role="alert">
      <h1>Something went wrong</h1>
      {/* In development the message can take several lines: a syntax error comes with a code frame. */}
      {!error.withheld && <p style={{ whiteSpace: 'pre-wrap' }}>{error.message}</p>}
      <button type="button" onClick={reset}>Try again</button>
    </section>
  );
}
```

An error thrown in the browser reaches the page as thrown, with its own class, message and stack. This holds also when only the router's own boundary caught it and passed it to the root `app/error.tsx`. Only a failed server action's `ServerActionError` has a `status`, so `error.status ?? 500` shows 500 for the others.

On the page the router's own boundary shows, `reset()` does nothing. That boundary clears only when the page changes, so retry there with a link or a full reload. The [React API reference](../reference/react-api.md#errorpageprops) lists what the error holds for each kind of failure.

An error boundary sits inside its folder's layout. It catches errors in the pages and folders below, not in that layout. To catch an error in a layout, put an `error.tsx` in the folder above. On the server, an exception in a loader or a render gets the nearest `error.tsx` above the failing segment, with status 500 (or the status of a `BadHttpRequestException`).

`Page.NotFound()`, `Page.Forbidden()` and `Page.Unauthorized()` from a page loader render the nearest `not-found.tsx`, `forbidden.tsx` or `unauthorized.tsx`, with status 404, 403 or 401. The file is in the page's folder or one above it, and renders inside the layouts above that file. Without a `forbidden.tsx` or `unauthorized.tsx`, the error page renders instead.

Authorization that answers an empty 401 or 403 gets the same pages. With cookie authentication, answer those statuses instead of redirecting to a login page, as the TaskBoard example does:

```csharp
options.Events.OnRedirectToLogin = context =>
{
    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    return Task.CompletedTask;
};
```

To send the visitor to a sign-in page instead, with the URL to come back to, answer `OnRedirectToLogin` with `Page.RedirectToSignIn(context.HttpContext, "/sign-in")`. A document gets a redirect, a client navigation gets a redirect payload the router follows, and a server action's call keeps its 401. See [Sending a visitor to sign in](security.md#sending-a-visitor-to-sign-in).

An unknown URL renders the root `not-found.tsx` inside the root layout, with status 404. Its endpoint is the fallback that `MapPages()` adds. It serves no page and carries none of the layout loaders' conventions. So Netjes first authorizes the layout loaders on the way, each as the pages in its folder would be:

- With its own conventions and those of the loaders above it, which every page there carries.
- For a file page, also with `MapPages()`'s conventions, or the fallback policy.

A visitor a loader refuses gets the not-found page inside the layouts above that loader's layout, still with 404. `MapPages()`'s conventions never challenge an unknown URL. With `app.MapLayoutLoader("/", ...).RequireAuthorization()`, or with `app.MapPages().RequireAuthorization()` and any root layout loader, a signed-out visitor of `/nope` gets `app/not-found.tsx` without the root layout.

[Security](security.md#layout-loaders-around-404-and-error-pages) covers these pages. They render the same way, each with its own status:

- The pages of other endpoints that serve no page, such as a server action's empty 401 or a minimal API's `Page.NotFound()`.
- A page's `unauthorized.tsx` and `forbidden.tsx`.
- A page's status and error pages from before its authorization ran, such as a rate limiter's 429.

A fallback policy is different. It covers the fallback as it covers every endpoint without authorization metadata. A visitor it refuses gets its challenge for an unknown URL, a 401 or a login redirect, before any page renders.

Below a page package's mount, `ConfigureNotFound(...)` gives unknown URLs an endpoint with conventions of their own, such as `AllowAnonymous()`. See [Page packages](page-packages.md#404-and-error-pages-under-a-mount).

An app with no `not-found.tsx` or `error.tsx` gets Netjes's built-in 404 and error pages. Special pages export `metadata` like any page, and the layouts' title templates apply to them. See [Metadata](metadata.md).

### Redirects for missing addresses

`app.MapNotFoundHandler(...)` moves or retires an old URL without touching any working page. On `GET` and `HEAD`, the handler runs when:

- the request reaches a Netjes not-found endpoint, or the end of the pipeline without a matching endpoint;
- a page loader returns `Page.NotFound()` and endpoint filters leave it not-found.

A live page, a served static file, an authorization denial and anything under `/_netjes` bypass the handler.

```csharp
app.MapNotFoundHandler(http => ValueTask.FromResult<NotFoundResponse?>(http.Request.Path.Value switch
{
    "/old-guide" => NotFoundResponse.Redirect("/guide", StatusCodes.Status301MovedPermanently),
    "/retired-guide" => NotFoundResponse.Gone(),
    _ => null,
}));
```

Handlers run in registration order. Return `null` to let the next handler try, or to let Netjes send the usual 404. The request keeps the visitor's path and query, including any page-package mount or locale prefix. Under a base path, read `Request.PathBase` too. Take the destination from your own redirect rules, never from visitor input.

Netjes follows the chain of its own spelling and locale redirects from the destination, through same-origin hops. It skips a redirect when a chain leads back to the same path and query, or reaches eight hops. The next handler can still answer. For example, with `TrailingSlash.Never`, `/posts/old//` can match `/posts/[...rest]` and redirect to `/posts/old/`. That matches `/posts/[slug]` and redirects back to `/posts/old`. A different slug, such as `/posts/Old` when `/posts/old` is missing, is still allowed.

The destination can negotiate a different locale than the request did. Netjes checks it with no cookie: with the request's own language, with none (which gives the default), and once for each supported locale as the language. A handler cannot redirect a missing `/en` to a root that negotiates back to `/en`, even when the current request prefers `nl`.

See [Error handling](../error-handling.md) for what runs before the handler, how client navigations follow its redirect and when a cache can keep its answer.

## Dynamic segments

| Folder | Matches | `params` in React | What a loader binds |
|---|---|---|---|
| `[slug]` | one segment: `/blog/hello` | `{ slug: 'hello' }` | `string slug` = `"hello"` |
| `[...path]` | one or more segments: `/docs/a/b` | `{ path: ['a', 'b'] }` | `string path` = `"a/b"` |
| `[[...path]]` | none or more: `/docs`, `/docs/a/b` | `{ path: [] }`, `{ path: ['a', 'b'] }` | `string? path` = `null`, `"a/b"` |

A catch-all must be the last segment. Parameter names are letters, digits and underscores, and do not start with a digit. Each name appears once in a route, in any case. Literal segments match in any case, as in ASP.NET Core routes, and a request in another case is redirected to the file's spelling, as [One URL per page](#one-url-per-page) explains. Route values reach loaders and `params` as the URL spelled them.

Build URLs with `route()` from the generated file. It encodes each value and takes catch-all values as arrays. A value or a catch-all entry of `.`, `..` or `''` throws, because the browser would resolve the URL to another path. The third argument is the query, and `{ hash }` in the fourth is the fragment:

```tsx
import { route } from '../generated/netjes.ts';

route('/blog/[slug]', { slug: post.slug });          // '/blog/hello-world'
route('/docs/[...path]', { path: ['guides', 'a b'] }); // '/docs/guides/a%20b'
route('/projects/[id]', { id }, { done: 2 });          // '/projects/web?done=2'
route('/docs/[...path]', { path: ['guides', 'caching'] }, undefined, { hash: 'keys' }); // '/docs/guides/caching#keys'
```

## One URL per page

A page has one URL: the spelling its file names. ASP.NET Core matches literal segments in any case and ignores one trailing slash, so `/about`, `/About` and `/ABOUT/` would all answer. A crawler and the output cache would treat each as a separate page, and a `<Link>` is marked current only on the spelling it names. Two options fix the spelling:

| Option | Default | What it does |
|---|---|---|
| `RedirectLiteralCase` (`Netjes:RedirectLiteralCase`) | `true` | `/About` and `/ABOUT` answer 308 with `Location: /about`, the spelling of `app/about/page.tsx`. `false` answers every case, as ASP.NET Core does. |
| `TrailingSlash` (`Netjes:TrailingSlash`) | `Ignore` | `Ignore` answers `/about` and `/about/` alike. `Never` answers `/about/` with a 308 to `/about`. |

```csharp
builder.Services.AddNetjes(options => options.TrailingSlash = TrailingSlash.Never);
```

What a redirect changes, and what it keeps as sent:

- Only the literal segments, the ones the file names, change case. `/Blog/Hello-World` goes to `/blog/Hello-World`, and the loader of `app/blog/[slug]` gets `Hello-World` either way.
- The query string and the base path go along as sent. `/About?Tab=Team` goes to `/about?Tab=Team`. `/Docs/About` goes to `/Docs/about` under `UsePathBase("/docs")`.
- Values go out encoded as they came: `/Blog/caf%C3%A9` goes to `/blog/caf%C3%A9`, and `%2F` stays `%2F`.
- Under `Ignore`, a trailing slash stays: `/About/` goes to `/about/`. Under `Never` it goes, a catch-all's included: `/docs/a/b/` goes to `/docs/a/b`, so `[...path]` gets `a/b`, not `a/b/`. `/` stays `/`, at the root and under a base path.
- A client navigation to another spelling (a `<Link>` or `router.push`) gets a redirect payload, and the router shows the file's spelling. A `HEAD` gets the 308 as a `GET` does.
- `/robots.txt` and `/sitemap.xml`, from `MapRobotsTxt` and `MapSitemap`, answer one spelling too, with a plain 308.

What it leaves alone:

- Requests with another method. A form that posts to `/About/` gets its answer at that URL.
- The app's own endpoints, a minimal API that renders a page (`Page.Render`) and the not-found page.
- A request that a rewrite or a re-execution changed: `UseRewriter`, `UseStatusCodePagesWithReExecute`, `UseExceptionHandler`, and the page Netjes renders for a failed form post. The redirect reads the request target the client sent. It acts only when that target spells the path routing matched. See [rewrites](redirects-rewrites-headers.md#rewrites).
- A request target that browsers do not send. This covers `.` or `..` segments such as `/./About`, which the server resolves before routing. It also covers the absolute form such as `GET http://example.com/About`, which clients send only to a proxy. It is answered as before. Under output caching its page can be stored under `/About`. See [caching](caching.md#how-entries-are-keyed).
- TestServer, which `WebApplicationFactory` tests run on. It does not pass on the request target, so nothing is redirected there. See [testing](testing.md#the-app-over-http).
- The case of the base path and of route values. In a `[lang]` folder, `/EN/about` is still a URL of its own next to `/en/about`.
- A URL whose redirect could lead off the site or to another page, such as `//other.example/` under a root catch-all with `Never`. It is answered as sent. See [security](security.md#redirects).

Drop a loader's own check of the spelling of the URL's literal segments. A check of a route value's case, such as a slug, stays the loader's.

Browsers keep a 308 and follow it again without asking the server. If you rename a folder to another case (`about` to `About`), a visitor whose browser followed the old redirect from `/About` to `/about` loops until the browser forgets it. Behind a proxy or CDN that adds a trailing slash to URLs, `Never` loops at once: turn off one of the two.

Next.js matches a route in its file's case only, so `/About` is a 404 there. By default (`trailingSlash: false`) it answers `/about/` with a 308 to `/about`, as `TrailingSlash.Never` does. Netjes keeps a link in another case working, and leaves a trailing slash as ASP.NET Core has it unless you choose `Never`. [ADR 0039](../decisions/0039-a-page-url-has-one-spelling.md) records the decision.

## Route groups and private folders

A folder in parentheses, such as `(marketing)`, adds nothing to the URL. Use it to give some pages a layout of their own: `app/(marketing)/layout.tsx` and `app/(app)/layout.tsx` can both sit at `/`, each wrapping its own pages. If two groups put layouts at one URL, a layout loader names the folder, not the URL:

```csharp
app.MapLayoutLoader("app/(app)", ...);
```

A folder whose name starts with `_`, such as `_components`, is not routed, so components can live next to the pages that use them.

A group can hold the site's chrome, so pages outside it do not get it. Keep `app/layout.tsx` to the providers and the skip link. Put the header and footer in `app/(site)/layout.tsx`, with the site's pages in `app/(site)/`. The URLs stay as they were, and the client router moves between groups without loading a new document. An app that mounts a [page package](#page-packages) that draws its own shell does this, so the package's pages do not render inside the site's header.

## Parallel routes

A folder named `@slot` is a slot of the layout in the folder above it. The layout gets each slot as a prop named after the folder, without the `@`:

```text
app/dashboard/
  layout.tsx              gets { children, team, activity }
  page.tsx                /dashboard
  settings/page.tsx       /dashboard/settings
  @team/page.tsx          the team slot at /dashboard
  @team/default.tsx       the team slot at /dashboard/settings
  @activity/page.tsx      the activity slot at /dashboard; at /dashboard/settings it renders nothing
```

```tsx
// app/dashboard/layout.tsx
import type { LayoutProps } from 'netjes';
import type { ReactNode } from 'react';

export default function DashboardLayout({ children, team, activity }: LayoutProps & { team: ReactNode; activity: ReactNode }) {
  return (
    <div className="grid grid-cols-3">
      <main className="col-span-2">{children}</main>
      <aside>{team}{activity}</aside>
    </div>
  );
}
```

On every request and every client navigation, the server picks what each slot renders, in this order:

1. The slot's page whose path below the layout matches the current page. Parameters match by position, `[...x]` covers any depth, and the most specific page wins.
2. The slot's `default.tsx`.
3. Nothing: the prop is `null`.

A slot page gets its own route values as `params`, under its own parameter names. Inside a slot folder only `page` and `default` files count.

## Intercepting routes

An intercepting route shows another page inside a slot, the way a photo opens in a modal over a feed. It is a folder inside a slot, named with a prefix and then the path it intercepts. The prefix is:

- `(.)` for the slot's own level;
- `(..)` for one level up, and `(..)(..)` for two;
- `(...)` for the root.

```text
app/
  layout.tsx                        renders the modal slot next to children
  feed/page.tsx                     /feed
  photo/[id]/page.tsx               /photo/7: the full page
  @modal/default.tsx                renders nothing
  @modal/(.)photo/[id]/page.tsx     /photo/7 in the modal slot
```

A client navigation to `/photo/7` from a page inside the slot's layout keeps that page on screen, with its state, and renders the intercepting page in the slot. The intercepting page gets the props of the real page's loader and its own `params`. Back closes it. `router.refresh()` keeps it open over the page it opened on. A document request, such as a reload or a shared link, always shows the real page. Intercepting folders work only inside a slot.

## Page packages

A page package ships pages, layouts, boundaries, loaders and actions as an npm package and a NuGet package of one version. The app mounts it at a prefix:

1. Call the package's C# extension, which calls `MapPagePackage`, before `app.MapPages()`.
2. Add the package's name to `netjes({ packages })`.

[Page packages](page-packages.md) covers mounting and writing one. This section covers what a mount changes in the route table.

```csharp
app.MapHelpCenter("/help");                     // the package's app/contact/page.tsx answers /help/contact
app.MapHelpCenter("/(marketing)/help");         // the same URL, inside app/(marketing)/layout.tsx
app.MapHelpCenter("/[tenant]/help");            // /acme/help/contact, with tenant a route value
app.MapPages();
```

The prefix uses folder syntax: literal segments, `[name]` values and `(group)` groups. The package's folder of pages goes under the prefix's folders and merges with the app's `app/` folder, folder by folder, route groups included:

- The package's `layout.tsx` at the mount wraps the app's own pages in `app/help/`.
- The package's `(center)` group wraps the app's pages in `app/help/(center)/`.
- The app's layouts above the mount wrap the package's pages.

Each file keeps an id that names its package, such as `@acme/help-center/app/contact/page.tsx`. Errors, `netjes routes` and telemetry use it. The app's `route()` and `Href` cover the package's pages at their URLs, prefix values first: `route('/[tenant]/help/contact', { tenant })`.

An app can also put [some of a package's pages at a second prefix](page-packages.md#some-of-the-pages-at-a-second-prefix).

An app page of the same shape as a package's page stops `MapPages()`, and the error names both files. `.Override(pattern)` on the mount names the app page that replaces the package's page:

```csharp
// Renders app/help/contact/page.tsx in place of the package's page, with the package's loader and page action.
app.MapHelpCenter("/help").Override("/help/contact");
```

Two packages' pages of one shape stop the app too. So do two segment files for one folder from the app and a package. Layouts and boundaries cannot be replaced. See [Replacing a page](page-packages.md#replacing-a-page).

Conventions on the mount, such as `.RequireAuthorization()`, apply to the package's own pages and endpoints. They do not apply to the app's pages under the prefix, which the layout loaders above them protect as before.

An unknown URL below the mount renders the package's `not-found.tsx`. It sits inside the package's layouts and the app's layouts above the mount. It renders after the layout loaders on the way and `MapPages()`'s authorization have authorized the visitor. See [404 and error pages under a mount](page-packages.md#404-and-error-pages-under-a-mount).

Three [route warnings](#route-warnings) concern packages:

- a package that draws its own shell inside the app's chrome;
- a package in the build that is not mounted;
- a package whose pages stream under a policy without a nonce.

## Linking and navigating

### Links

[`<Link>`](../reference/react-api.md#link) renders an `<a>` and navigates in the browser. It asks the server for the next page's props as JSON, loads the page's code, and swaps it in while the layouts above stay mounted.

```tsx
import { Link } from 'netjes';
import { route } from '../generated/netjes.ts';

<Link href={route('/blog/[slug]', { slug: post.slug })}>{post.title}</Link>
<Link href={route('/docs/[...path]', { path: ['guides', 'caching'] }, undefined, { hash: 'keys' })}>Cache keys</Link>
<Link href="/about" className="aria-[current=page]:font-bold">About</Link>
```

- **Typed `href`.** After `netjes generate` writes `generated/netjes.ts`, a path no page serves is a type error. `Href.parse(value)` from the generated file checks a URL from data, such as a CMS. See [Typed links](data-loading.md#typed-links). A `Netjes.Href` from a C# loader or the shared props was checked when the props were parsed, so it goes to `href` as it is. See [Links from C#](data-loading.md#links-from-c).
- **The current page.** The link gets `aria-current="page"` when it goes to the page on screen. Screen readers announce it and styles can target it. Both must hold:
  - The link's path is the page's, with `/docs` and `/docs/` counted as one.
  - The page has the same values for every query parameter the link names, in any order. Parameters the link leaves out do not count.

  On `/blog?tag=react&utm_source=nl`, the links `/blog?tag=react` and `/blog` are marked and `/blog?tag=vue` is not. Names and values compare with their case, as `useSearchParams()` reads them. On `/blog?Tag=react`, a loader's `tag` parameter gets `react`, because ASP.NET Core binds query names in any case, but the link `/blog?tag=react` is not marked. A link with a `#`, such as `/#features`, points into a page and is never marked. Neither is a URL with its own scheme or host, such as `https://…` or `mailto:`.
- **`exactQuery`.** The link is marked only when the page's query equals the link's: the same parameters with the same values, in any order. A list's paging and sort links need it. On `/orders?page=2&sort=name`, the Previous link `/orders?sort=name` goes to page 1. Without `exactQuery` it is marked as the page on screen. With it, only `/orders?page=2&sort=name` is marked. A parameter the link does not carry, `utm_source` included, takes the mark off, so leave `exactQuery` off navigation links. See [ADR 0067](../decisions/0067-a-link-can-compare-the-whole-query-to-mark-the-current-page.md).
- **Your own `aria-current`.** A prop of your own wins. `aria-current={undefined}` leaves the attribute off, as an "All" filter (`/blog`) needs on `/blog?tag=react`. `aria-current="true"` marks a link to a section. See [The current section](#the-current-section).
- **Prefetching.** `<Link>` prefetches the next page on hover, focus and touch. `prefetch="none"` turns that off. A prefetched page is kept for 30 seconds, and every server action or form post drops the pages kept so far.
- **Links to a place in a page.** Pass the `id` of an element there as `hash` in the fourth argument of `route()`, as the second link above does. The third argument is the query: pass `undefined` when the link has none. `route()` drops one leading `#` from `hash` and percent-encodes the rest. With nothing left, it adds no fragment. Browsers and the router decode a fragment to find the element, so `hash: 'über-uns'` gives `#%C3%BCber-uns` and finds `<h2 id="über-uns">`. Such a link is never marked as the current page.
- **History state.** `historyState={{ name: value }}` starts the entry the link opens with those [`useHistoryState`](#state-per-history-entry) values, such as the list a record was opened from.
- **Scroll and focus.** After navigating, the page scrolls to the top, or to the element the `#fragment` names, which also takes the focus. A link to another page starts the focus over at the top of the document. See [Focus and announcements](#focus-and-announcements). `scroll={false}` keeps the scroll position and keeps the focus on the link while it has it. `replace` replaces the history entry instead of adding one.
- **Left to the browser.** These go to the browser, as for a plain `<a>`: Ctrl-, Cmd-, Shift- and Alt-clicks, other mouse buttons, a `target` other than `_self`, a `download` attribute and URLs on another origin. `reloadDocument` loads the URL with a full page load, for an app page that must load in full or a page on another site.
- **Endpoints.** An endpoint of the app, such as a feed or a file, is not a page. `href` refuses the `string` that the generated `endpointUrl()` returns for it. Link it with a plain `<a>` under the base path. See [Endpoint URLs](data-loading.md#endpoint-urls).

  ```tsx
  <a href={useHref(endpointUrl('GET /feed.xml'))}>Feed</a>
  ```
- **`ref`.** A `ref` gets the `<a>` element. `<Form>`, `<SubmitButton>` and `<Image>` take a `ref` the same way, for the `<form>`, `<button>` and `<img>` they render.

### The current section

`<Link>` marks only a link to the page on screen. A link that stands for a whole section, such as Docs in a header shown on every page under `/docs`, sets `aria-current` itself: `"page"` on the section's own page and `"true"` on the pages below it.

```tsx
import { Link, useSelectedLayoutSegments } from 'netjes';

// In the root layout the segments are the whole path: ['docs'] on /docs, ['docs', 'intro'] on /docs/intro.
export function DocsLink() {
  const [section, ...below] = useSelectedLayoutSegments();
  const current = section !== 'docs' ? undefined : below.length > 0 ? 'true' : 'page';
  return (
    <Link href="/docs" aria-current={current}>
      Docs
    </Link>
  );
}
```

A selector on `[aria-current]` styles both values. `usePathname()` also works, as `pathname.startsWith('/docs/')`, but the segments count `/docs/` as `/docs`, like `<Link>`. In the section's own layout, `useSelectedLayoutSegment()` is `null` on the section's page and names the segment below it on the others. See [Reading the URL](#reading-the-url).

### Back and forward

Once a preview adds a history entry, Back brings the covered page back, but while the address waits, Back follows the browser’s history and can leave the document.

The router remembers the last 50 pages it showed, one per history entry. On back and forward it shows them again without asking the server and restores the scroll position. Signing in or out through a Netjes action or form clears that memory. Other open tabs get the message when `BroadcastChannel` is available. See [Signing in and out](actions-and-forms.md#signing-in-and-out). When such a page does not come, the router steps back to the entry of the page on screen, which stays. See [When a navigation fails](#when-a-navigation-fails).

The router cannot see a cookie changed by your own endpoint or another program. After such a change, load a new document in each affected tab, for example with `window.location.reload()`. A router refresh alone leaves other history entries in memory.

A fragment link to the same page (`#comments`) changes the history entry, scrolls to the element and focuses it, without a request. When it adds an entry, Back scrolls to where the page was, also for a link followed while the page was hydrating.

### State per history entry

`useHistoryState(name, initial)` is `useState` with the value kept in the history entry. Back, Forward and a reload bring back the value the entry had. A list keeps what the reader ticked, and a record knows which list opened it:

```tsx
// app/orders/page.tsx: the ticks come back with this visit of the list.
const [ticked, setTicked] = useHistoryState<string[]>('ticked', []);
// Each row's link carries the list's address and filters into the record's entry.
const pathname = usePathname();
const query = useSearchParams().toString();
const here = query ? `${pathname}?${query}` : pathname;

<Link href={route('/orders/[id]', { id: order.id })} historyState={{ list: here }}>
  {order.number}
</Link>;
```

```tsx
// app/orders/[id]/page.tsx: the way back survives a reload. The schema checks the entry.
import { Href } from '../../../generated/netjes.ts';

const listHref = Href.nullable();

const [list] = useHistoryState('list', null, listHref);
<Link href={list ?? '/orders'}>Back to the orders</Link>;
```

- **Each entry has its own values.** A new entry starts from `initial`, or from what the navigation that opened it carried: `historyState` on `<Link>`, `router.push(href, { historyState })` or `router.replace(href, { historyState })`. Two visits to one list are two entries. A record opened from its URL has no list in its entry.
- **A page that stays keeps them.** These navigations keep the page on screen:
  - another query (a filter, a tab, `?page=2`);
  - a fragment, from a link or from a plain `<a href="#…">` the browser follows itself;
  - `router.refresh()`;
  - a form post that stays.

  The entry such a navigation adds or replaces gets the values the page has, as the page keeps its React state. What the navigation carries is set on top. A navigation to another page starts over, layouts included. Back to an earlier entry gives that entry's values, as they were when it was left.
- **Server rendering.** The value is `initial` on the server and in the render that hydrates the page, so the HTML and the first render match. The router shows the entry's values in the same commit, before the browser paints. A value that changes the server's output, such as a link's `href`, is in the HTML as `initial`.
- **Small values.** The browser copies values with `structuredClone`, so keep to ids, names, numbers and arrays or objects of them. A function or an element cannot be copied, and the setter or the navigation throws. A class instance comes back as a plain object. Browsers limit an entry's size, so keep rows and pages of data in their loader. The router copies what a navigation carries when it starts, so changing the object afterwards has no effect.
- **One set of names per entry.** The page, its layouts and the components of a page package share the entry's names, so a page package prefixes its own (`'help:query'`).
- **A schema** is the third argument, at module level. It parses what the entry holds, and a value it rejects gives `initial`. After a deploy, a reload brings back what the older build put there, and the schema rejects what no longer fits.
- **A setter follows its page, as `useState`'s does.** It writes into the entry on screen. It stays the same function through a navigation that keeps the page and its values: `router.refresh()`, another query, or a server action that refreshes the page. A setter from before such a navigation still sets the value, so a list clears its ticks once the action on them is done:

  ```tsx
  await deleteTicked(ticked); // a server action that revalidates: the page is loaded again before it resolves
  setTicked([]);
  ```

  While a navigation is pending, the current page and its shared layouts can still update their own entry. If the browser already shows another address, the router keeps those changes in memory until it can write them on return. Writes pause while the browser steps back after a guard or a failure. Once another entry takes over on screen, the old setter stops working.
- **Other keys stay.** The router keeps its entry key, the entry's place in the tab's history and these values under keys of its own in `history.state`. It keeps what an app or a library put there when it replaces the entry. A navigation that loads a document (another origin, `reloadDocument`, a new build) carries no values. For the entry's place, see [Holding a navigation](#holding-a-navigation).

### Refreshing a page Back shows

Back and Forward show a page as the router remembered it when the reader left it. When something changed what that page shows, such as a record's state on a list, `useHistoryRestore(callback)` calls back each time the page on screen was shown from memory. Use it to reload the page:

```tsx
import { useHistoryRestore, useRouter } from 'netjes';

const router = useRouter();
useHistoryRestore(() => void router.refresh());
```

It also calls back when the browser shows the whole document again from its back-forward cache, after the reader left for another site and came back. It does not call back when the router loads the page from the server. That covers a link, a refresh, and Back to an entry the router does not remember, such as one from before a reload. Back over a fragment link does not call it either, because the page stays as it was.

`router.refresh()` keeps the entry, its values and the scroll position. TaskBoard's board refreshes itself this way, and its task page goes back to the board as it was filtered. See [`e2e/history.spec.ts`](../../examples/TaskBoard/e2e/history.spec.ts).

### Holding a navigation

A form with unsaved changes loses them when the reader leaves. `useNavigationGuard({ when, onAttempt })` holds every client navigation while `when` is true and calls `onAttempt` first. The navigation waits until `proceed()` on the attempt lets it go on or `stay()` keeps the page. The page draws the question itself:

```tsx
import { Form, type NavigationAttempt, useAction, useNavigationGuard } from 'netjes';
import { useEffect, useState } from 'react';
import { serverActions } from '../../generated/netjes.ts';

export function EditOrder() {
  const [state, formAction] = useAction(serverActions['orders.update']);
  const [changed, setChanged] = useState(false);
  const [leaving, setLeaving] = useState<NavigationAttempt | null>(null);
  // Saved: nothing to lose until the next change.
  useEffect(() => {
    if (state?.ok) setChanged(false);
  }, [state]);
  useNavigationGuard({ when: changed, onAttempt: setLeaving });

  return (
    <>
      <Form action={formAction} onChange={() => setChanged(true)}>{/* the fields */}</Form>
      {leaving && (
        <div role="alertdialog" aria-labelledby="leave-question">
          <h2 id="leave-question">Leave without saving?</h2>
          <button type="button" autoFocus onClick={() => (leaving.stay(), setLeaving(null))}>
            Keep editing
          </button>
          <button type="button" onClick={() => (leaving.proceed(), setLeaving(null))}>
            Leave without saving
          </button>
        </div>
      )}
    </>
  );
}
```

- **What it holds.** Links, `<Form method="get">`, `router.push`, `router.replace`, `router.back`, `router.forward`, and the browser's Back and Forward, a page package's links and router included. The attempt has two fields:
  - `to`: where the navigation goes, as the path, query and fragment without the base path, as `usePathname()` reads them.
  - `type`: how it goes, `'push'`, `'replace'`, `'back'` or `'forward'`.

  `onAttempt` can let some navigations go at once. This lets a tab or a page of a list through, which keep the page on screen:

  ```tsx
  if (new URL(attempt.to, location.href).pathname === pathname) attempt.proceed();
  ```
- **Back and Forward.** The browser moves to the other entry before the page hears of it, so the router puts the entry back, then asks. It keeps each entry's place in the tab's history in `history.state` and takes the same number of steps back. Once the browser is on the page's entry again, the router calls `onAttempt`. The address bar shows the other URL for a moment.
  - `proceed()` goes to the entry the browser went to, several steps at once after a long press on Back.
  - `stay()` leaves the reader where they were.
  - A fragment the browser moves to itself gets its place too: a plain `<a href="#…">` (Markdown content, a skip link) or the address bar.
  - An entry that an app or library adds or replaces with `history.pushState`, `history.replaceState` or `location.replace` has no place the router knows. The router lets a step to it through rather than guessing, and lets through the steps from the entries pushed after it. A step over it can be counted wrong. Navigate with the router instead.
- **Reloading and closing the tab.** While it holds, the guard sets `beforeunload`, so the browser asks its own question before unloading. That covers a reload, closing the tab, typing an address, a link to another site, a `reloadDocument` link and `router.push` to another origin. Browsers word that question themselves and ask only after the reader has used the page. A navigation the guards let go, which the router then loads in full, is not asked about twice. A page from a new build after a deploy is an example. The listener exists only while a guard holds, because such a listener has kept pages out of some browsers' back-forward cache.
- **What it does not hold.**
  - A link to a fragment of the page on screen, and Back or Forward over one. These keep the page.
  - A form post, a server action and `router.refresh()`.
  - The page they lead to when the server answers with a redirect to another page of the app. The router shows it without asking, which is what the form's own save wants.

  The router cannot tell that redirect from the redirect after another action on the page, such as a sign-out button. It cannot tell it from a refresh that redirects to the sign-in page (`Page.RedirectToSignIn`) once the session has expired, either. That happens after another tab signed in or out, and to a refresh that `useHistoryRestore` starts. A redirect to another origin, or to a URL no page answers, loads a document, and the browser asks. A form whose changes must outlast such a redirect keeps a draft of them, in `sessionStorage` for instance.
- **It never traps the reader.** `proceed()` works whenever it is called, also once `when` is false. A "Save and leave" button saves first, which ends the hold, then calls `proceed()`. A navigation that comes while the question is open takes the place of the one waiting, and the waiting one's answers do nothing. A second Back is asked about in its place. A link followed once a save has ended the hold goes at once, so a late `proceed()` does not take the reader away from where they went. What loads or unloads the document only ever gets the browser's question.
- **Several guards.** A form and an upload on one page can each hold. The router asks each in turn, the one that started to hold last first. `proceed()` passes the navigation to the next guard, and the first `stay()` ends it. `onAttempt` is the latest render's.

TaskBoard's task form holds while a field differs from the task as stored, and asks "Leave without saving?". See [`components/task-page.tsx`](../../examples/TaskBoard/components/task-page.tsx), [`e2e/guard.spec.ts`](../../examples/TaskBoard/e2e/guard.spec.ts) and [ADR 0070](../decisions/0070-a-page-can-hold-a-navigation-and-ask-back-and-forward-included.md).

### Focus and announcements

A page load tells a screen reader which page has opened and starts the keyboard focus over at the top of the document. A client navigation does neither, so the router does both. See [ADR 0033](../decisions/0033-client-navigations-announce-the-page-and-start-the-focus-over.md).

After a navigation to another path or query, a live region gets the new page's name. The router renders the region after the app's content, with `aria-live="polite"`, visually hidden. The name is the page's `document.title`, or else the text of its first `h1`, or else its path. The region speaks only when that name differs from the previous page's. Give each page a title of its own, with `metadata` or with `PageMetadata` from C#, because two pages with one title sound like one page. See [Titles](metadata.md#titles).

The router does not announce a refresh, a form post that stays on its page, or a link to a fragment of the page on screen. It does not announce a page that an intercepting route shows in a modal. The page under a modal keeps its title, so the modal names itself, as a labelled dialog does.

The region renders in the browser only, once the page has hydrated, so the server's HTML does not contain it. It has no role, so a test that looks for a `status` or an `alert` does not find it. An end-to-end test reads it as `page.locator('[data-netjes-route-announcer]')`.

Once it has scrolled, the router moves the focus by the first of these rules that applies:

1. **A `#fragment`.** When the router scrolls to a `#fragment`, as after a link, `router.push` or `router.replace` to a URL with one, the element it names takes the focus. That is on the page on screen or on the page the navigation opens. An element that takes no focus of its own, such as a heading or `main`, gets `tabindex="-1"` until it loses the focus again.
2. **The same page.** The focus stays where it is. This covers:
   - a navigation that changes only the query;
   - `router.refresh()`;
   - a form post that stays on its page;
   - a modal that an intercepting route opens over the page or that Back closes.
3. **The focus moved during the navigation.** It stays where it went: on the new page's `autoFocus` element, or wherever the user or the app's code put it. A menu that gives the focus back to its button as it closes is an example. The `onClick` of the followed `<Link>` and the `onSubmit` of the submitted `<Form>` count as code that runs during the navigation.
4. **The focused element survives.** The element that had the focus as the navigation started keeps it if it still has it and either of these holds:
   - The navigation keeps the scroll position. A link with `scroll={false}` does, and so does `router.refresh()`, also when the server redirects it to another page.
   - The element is a field the user types into: a text field, a `select` or editable content. An example is a search box in a layout that navigates as the user types.
5. **Otherwise** the focus starts over at the top of the document, as after a page load: the next Tab goes to the first element that takes the focus. The router focuses `body` for this. It gives `body` `tabindex="-1"` for that moment only, and leaves a `tabindex` of the app's own on `body` as it was.

No focus call scrolls, so the scroll position the router set stays. Back and Forward restore the scroll position saved for the entry instead of scrolling to a fragment. Rule 1 does not apply to them, so the element a `#fragment` names does not take the focus. Rules 2 to 5 apply as after a link. After Back to another page, the next Tab starts from the top of that page, not from the link the user followed.

A page that wants the focus elsewhere, on its heading say, moves it in an effect. The page's `useEffect` runs after the router has moved the focus. The router leaves the focus where the page's layout effects put it (rule 3).

In practice:

- **Skip links.** After each navigation to another page, Tab goes through everything above the page again, such as the header. Start the root layout with a skip link, as the layout of a new app does:

  ```tsx
  <Link href="#content" prefetch="none" className="sr-only focus:not-sr-only">
    Skip to content
  </Link>
  {/* the header and its navigation */}
  <main id="content">{children}</main>
  ```

  It links a place on the page on screen, which needs no prefetch. Following it focuses `main` (rule 1), so the next Tab goes into the page's content, as it does without JavaScript.
- **Menus.** A menu or a drawer that closes as one of its links is followed can give the focus back to its button. Do it in the link's `onClick` or as the menu closes, and the router leaves it there (rule 3). A handler that navigates with `router.push` can give the focus back after that call, because the router notes the focus as the call starts.

  If the menu closes later, in an effect after the navigation, give the focus back only while the focus is still inside the menu. By then the router has moved the focus, and the button would take it from the top of the new page.
- **Modals.** When a modal that an intercepting route shows closes, give the focus back to the link that opened it, as a dialog does. The router leaves the focus alone when the modal opens or closes, since the page under it stays (rule 2).
- **Tabs and pagination.** A link that changes only the query, such as `?page=2`, keeps the focus, since the page stays. A link that changes the path replaces the page, and a tab or pagination link inside it goes too, so the focus starts over at the top, even with `scroll={false}`. Tabs in a layout stay mounted and keep the focus with `scroll={false}` (rule 4).
- **End-to-end tests.** After a navigation to another page the focus is on `body`, so a test that types right after one focuses its field first, as `locator.fill()` does. A test that reads the text of a whole container, such as `body`, also gets the region's text. Read the element you mean instead.

### `useRouter`

```tsx
import { useRouter } from 'netjes';

const router = useRouter();
await router.push('/projects');               // navigate, adding a history entry
await router.replace(route('/login', {}, { returnUrl }), { scroll: false });
router.prefetch('/projects/web');             // load ahead, as a link does on hover
await router.refresh();                       // run this page's loaders again
router.back();
router.forward();
```

`refresh()` loads the page on screen from the server in place. Every loader runs again, layout loaders included. The history entry and the URL's fragment stay, and the page does not scroll. A refresh that fails keeps the page as it is and does not reject. `useNavigation()` reports it: see [When a navigation fails](#when-a-navigation-fails).

`push`, `replace` and `refresh` return a promise. It resolves when the router has handed the new page to React, or when the navigation ended another way:

- Another navigation took its place.
- The browser loads the URL with a full page load.
- The router refused the URL.

When the promise resolves, the old page can still be on screen until React commits the new one. Inside a transition of the app's own, such as a form action, that happens only when the transition ends. See [ADR 0034](../decisions/0034-navigation-promises-resolve-when-react-has-the-page.md). To run code on the new page, put it in an effect of that page, or in an effect that depends on `usePathname()` and `useSearchParams()`. A link to a fragment moves the focus to its element without any code.

### While a page loads

After a click the router gives the answer 100 ms. A ready prefetch can go straight to the page. Otherwise the router looks for the first `loading.tsx` below the layouts the two pages share, moving toward the target page. Failing that it tries the deepest shared folder's own. The component takes no props. Keep it safe for any visitor because the browser guesses from file names before it knows which page the server will return.

When a link adds a history entry, the address normally changes with the fallback. If Forward has a page to return to, or the router cannot tell, the address changes only when the page arrives. This keeps the Forward entry safe if the visit fails. See [Back and forward](#back-and-forward). Reload opens the address in the browser. If the address changed before a failure, Forward can revisit that address. The shared layouts stay visible. A control that stays visible, such as a button in a shared layout, keeps focus. If the focused element disappears or the document body has focus, the busy region takes focus. The router announces the page only when it arrives. If the covered page is still available, a failure brings it back with its address, scroll position, focus and typed text.

With instant loading enabled and a `loading.tsx` or `loading.jsx` anywhere in the app, layouts that inspect the type or props of `children` can find a React wrapper around the page or nested layout even before a click, so pass the information they need through context or set `NetjesOptions.InstantLoading = false` to restore the previous element structure.

React Activity cleans up effects when the preview hides a page and runs them again if the page returns. A successful navigation can therefore clean up effects earlier than before. Make subscriptions safe to restart and avoid treating effect cleanup as proof that the user left. Query observers reconnect under the query client’s usual refetch rules. The browser hides the covered content from screen readers, keyboard navigation and page search.

A call to `router.replace()` keeps the page visible until the answer arrives, while a click on `<Link replace>` can show a preview. The router skips the loading state and early layouts while any text field, select or editable area has focus, unless submitting its own form started the navigation.

A page with unsaved changes protected by `useNavigationGuard` stays on screen until the next page arrives. The router checks just before showing the preview and again before showing an early layout. A guard in a shared layout also prevents the preview. If you edit after clicking a link, you can still answer a confirmation for a later click. The first request can still finish.

An open dialog or native popover, a focused file input or a pending Netjes form action also keeps the page visible. Use a navigation guard for work the router cannot see, such as a custom upload.

Shared layouts still use the current page’s address for relative links and form submissions. The loading component sees the requested path, search and incoming history state. Values written with `useHistoryState` in an early layout go into the destination entry when the page arrives. A sign-in or sign-out the router detects discards those edits. If the server asks for the whole page again, a matching early layout keeps its typed text. Early layouts get their parameters, locale and mounts from the server. Alternate language links wait for the full page. The current title stays until the new page arrives unless the loading component renders its own `<title>`.

When the router [learns of a cookie change](#back-and-forward), a page still on screen keeps its components, state and action result until the fresh page arrives. If a loading component already covers the page, the router discards the hidden page and any early layouts immediately. Back, Forward and a new navigation fetch the destination again. If the visit ends without a new page, for example after a failure or a download, the router restores the original history entry and loads that address as a document. The browser follows any redirects. The discarded page’s draft is gone.

With instant loading enabled and a `loading.tsx` file, React adds HTML comments for hydration and keeps the same page and layout elements. Set `options.InstantLoading = false` to keep the original markup.

A query change on the same path and a form post skip this feedback. Back and Forward can show it when the router needs the server. Set `options.InstantLoading = false` in `AddNetjes` to disable it app-wide.

Even without a loading file, a child of a link can give immediate feedback.

```tsx
import { Link, useLinkStatus } from 'netjes';

function Label() {
  const { pending } = useLinkStatus();
  return <span>{pending ? 'Opening…' : 'Articles'}</span>;
}

export function ArticlesLink() {
  return <Link href="/articles"><Label /></Link>;
}
```

### Navigation state

`useNavigation()` reports what the router is doing, for a progress bar or a disabled button:

```tsx
import { useNavigation } from 'netjes';

export function ProgressBar() {
  const navigation = useNavigation();
  return <div aria-hidden="true" data-state={navigation.state} className="progress" />;
}
```

`state` is `'idle'`, `'loading'` (a navigation) or `'submitting'` (a form post). While `state` is not idle, `location` is the path and query on their way. After a navigation, a refresh or a form post that ended without a page, `state` is `'idle'` and `error` is set until the next one starts. See [When a navigation fails](#when-a-navigation-fails).

### When a navigation fails

A link, a GET form, `router.push` or `replace`, Back or Forward, `router.refresh()` and a form post can end without a page. This can happen in these cases:

- The server cannot be reached while the browser is online.
- The server answers with a server error that is no Netjes page, such as a proxy's 502 while the app restarts.
- A preview is visible and the page response breaks off or cannot be read. Without a preview the browser loads the address as a document.

The router keeps the page on screen, with its state and what was typed, and `useNavigation()` reports the failure:

```ts
type NavigationError = {
  kind: 'navigate' | 'refresh' | 'submit';
  status: number | null; // null if no usable answer arrived
  location: string; // the path and query it went to, without the base path
};
```

- **What failed.** `kind` names the action:
  - `'navigate'`: a link, a GET form, `push`, `replace`, Back or Forward.
  - `'refresh'`: `router.refresh()`, including the one a server action asks for.
  - `'submit'`: a form post.

  `status` is the status of the server's answer, or `null` when no answer came or the router could not read the page during a preview. It holds no exception: the browser console has the details. A form post that the server answered with a redirect went through, and the form has nothing to send again. If the page the redirect leads to fails, `kind` is `'navigate'` and `location` is that page's.
- **How long.** The error stays until the next navigation, refresh or form post starts, including the one that tries again. A Back or Forward that shows a page from memory clears it, and so does a link to a fragment of the page.
- **`refresh()` does not reject.** Its promise resolves when the refresh has ended, failed or not. After `await router.refresh()`, read the outcome from `useNavigation()` in the next render, not from a `catch`.
- **Back and Forward.** The browser has already moved to the entry the reader chose when the router learns that the page did not come. The router steps back to the entry of the page on screen, restoring its URL in the address bar. A step to or from an entry that an app or a library added itself (`history.pushState`) loads the URL as a document. The router does not know that entry's place.
- **What still loads a document.**
  - The browser says it is offline (`navigator.onLine` is false). The browser's own offline page shows, or a service worker's.
  - The answer is no Netjes page and no server error, as the [next section](#when-the-router-hands-over-to-the-browser) describes.
  - The URL redirects somewhere `fetch` cannot follow, such as an identity provider's sign-in page on another origin. That fails as a lost connection does, so the router asks once more without following redirects before it keeps the page. A redirect it finds there is left to the browser.
- **Prefetched pages.** A prefetch that failed is not used: following the link asks the server again.

TaskBoard's app layout renders the failure above every page (`components/navigation-failed.tsx`):

```tsx
import { useNavigation, useRouter } from 'netjes';

export function NavigationFailed() {
  const navigation = useNavigation();
  const router = useRouter();
  const error = navigation.state === 'idle' ? navigation.error : undefined;
  // A failed form post is the form's to show.
  if (!error || error.kind === 'submit') return null;
  return (
    <div role="alert">
      <p>{error.kind === 'refresh' ? 'This page could not be brought up to date.' : 'That page could not be opened.'}</p>
      <p>{error.status === null ? 'Could not read the page.' : `The server answered ${error.status}.`}</p>
      {error.kind === 'refresh' && (
        <button type="button" onClick={() => void router.refresh()}>
          Try again
        </button>
      )}
    </div>
  );
}
```

A screen that refreshes itself on a timer reads `error?.kind === 'refresh'` to say that it is paused. Its next successful refresh clears the error. While the browser is offline, a refresh loads the page as a document. Such a screen skips its refresh while `navigator.onLine` is false and starts again on the `online` event. A component test renders the failure with `createTestApp({ navigation: { state: 'idle', error } })`. See [Testing](testing.md).

### When the router hands over to the browser

The router loads a URL as a document, with a full page load, in these cases:

- The server's answer is no Netjes page and no server error, such as a file, a page of another framework or a proxy's 404.
- The page comes from another build of the app (after a deploy), or names a page this build does not have.
- A navigation fails while the browser is offline, as [described above](#when-a-navigation-fails).
- A loader or an action redirects to another site.

The router only loads pages from the document's own origin, and never navigates to a URL that is not http or https.

A redirect from a loader, a page action or a server action to a URL of the app that no page answers loads that URL as a document, once. Such URLs are a signed file URL, another endpoint of the app, a minimal API that renders a page with `Page.Render`, and a URL that matches nothing. The router asks for that URL with the `X-Netjes-Redirected` header. The server answers `{ "kind": "document" }` without running the endpoint, so a download starts once and a link that counts its uses is used once.

The browser handles whatever the URL then answers: a file is saved, and a redirect back to a page of the app loads that page, where the router starts again. A form whose page action redirects to a file needs no `reloadDocument`: see [A post that redirects to a file](actions-and-forms.md#a-post-that-redirects-to-a-file). A link to such a URL is no redirect. Link files and endpoints with a plain `<a>`, as [Links](#links) describes.

A navigation also fails when a module of the next page does not load, because its chunk request was dropped or a deploy removed the chunk. The browser then loads that page in full.

On the first page of a document, the router tries a module that fails to load once more, half a second later. If it fails again, the page stays as the server rendered it, without the client router, and the browser console names the module. Its links and forms work as plain HTML, so the next page the visitor opens is a full page load, and that document starts the router again. The [client-rendered fallback](rendering-and-streaming.md#when-no-sidecar-is-ready) has no page HTML to fall back on, so it stays blank.

### Forms that navigate

A `<Form method="get">` builds a query string from its fields and navigates to it. Filters then live in the URL, work without JavaScript and can be shared. TaskBoard's board filters its tasks this way:

```tsx
<Form method="get" aria-label="Filter tasks">
  <input name="q" type="search" defaultValue={search.q ?? ''} />
  <button type="submit">Apply</button>
</Form>
```

Forms that post are covered in [Actions and forms](actions-and-forms.md).

## Reading the URL

| Hook | Returns |
|---|---|
| `usePathname()` | The path, without the base path: `/blog/hello`. |
| `useSearchParams()` | The query string as `URLSearchParams`. |
| `useSearchParams(schema)` | The query string parsed by a schema. |
| `useParams()` | The route values: `{ slug: 'hello' }`, catch-all values as arrays. |
| `useParams(schema)` | The route values parsed by a schema. |
| `useSelectedLayoutSegment()` | In a layout: the segment one level below it, or `null` at the layout's own page. |
| `useSelectedLayoutSegments()` | In a layout: all the segments below it. |

The [React API](../reference/react-api.md#navigation) has their signatures. Visitors type URLs, so parse what you read with a schema:

- `useSearchParams(schema)` gets each value as a string, or an array of strings when a key repeats. It drops the values the schema rejects, so the schema's defaults and optional fields apply and the page does not fail.
- `useParams(schema)` throws to the error page when a value is rejected. Constrain route values in C# instead, for example with a loader that returns `Page.NotFound()`.
- Define schemas at module level: a new schema object on every render parses again.
- On a page that `netjes export` wrote, `useSearchParams()` sees no query string, whatever the address bar shows. [Static export](static-export.md#in-the-browser) says what to read there instead.

```tsx
import { definePage, useParams, useSearchParams } from 'netjes';
import { z } from 'zod';
import { TaskPriority, pages } from '../../../../generated/netjes.ts';

// ?priority=whatever is dropped, so the filter falls back to "any".
const filters = z.object({
  q: z.string().optional(),
  priority: TaskPriority.optional(),
  done: z.coerce.number().int().positive().optional(),
});
const params = z.object({ id: z.string() });

export default definePage(pages['/projects/[id]'], function Board({ columns }) {
  const { id } = useParams(params);
  const search = useSearchParams(filters);
  // ...
});
```

`useSelectedLayoutSegment()` and `useSelectedLayoutSegments()` count from the layout's own folder. They leave route groups out, since groups are not in the URL, and decode each segment. A layout uses them for tabs:

```tsx
// In app/projects/[id]/layout.tsx: 'settings' at /projects/web/settings, null at /projects/web.
const tab = useSelectedLayoutSegment();
```

## Base path

To serve the app under a path, such as `/docs`, set the base path on both sides:

```csharp
app.UsePathBase("/docs"); // before UseNetjes()
app.UseNetjes();
```

```ts
// vite.config.ts
export default defineConfig({ plugins: [netjes({ basePath: '/docs' })] });
```

Write links, form actions, redirects and router calls as if the app were at the root. `route()` builds paths that way. `<Link>`, `<Form>`, `useRouter()`, `Page.Redirect` and `ServerAction.Redirect` add the base path, except to paths that already start with it. `usePathname()` and the locations from `useNavigation()` leave it out.

Add the base path yourself in these places:

- A URL in your own markup, such as a plain `<a href>` or a `<link rel="icon">`: use `useHref(path)`, or prefix `useBasePath()`.
- A `fetch` of one of the app's endpoints: use `useHref` on the URL that the generated `endpointUrl()` builds. See [Endpoint URLs](data-loading.md#endpoint-urls).
- A submit button's `formAction`: use `<SubmitButton formAction>`, which works without JavaScript too.

`<Image>` puts its `public/` paths under the base path itself.

## Locales

Put the pages under a `[lang]` folder (`app/[lang]/page.tsx`, `app/[lang]/about/page.tsx`) and the URL decides the request culture:

```csharp
builder.Services.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]); // the first is the default
// ...
app.UseNetjes();
app.UseNetjesLocalization(); // after UseNetjes: it reads the [lang] route value
app.MapLocaleRedirect();     // "/" and "/about" redirect to the visitor's locale, /nl and /nl/about for nl-BE
```

```tsx
import { useLocale } from 'netjes';

const locale = useLocale(); // 'nl' at /nl/about; null without AddNetjesLocalization
```

- Loaders run with `CultureInfo.CurrentCulture` and `CurrentUICulture` set from the URL, so formatting and `IStringLocalizer<T>` follow it.
- The document's `<html lang>` follows the locale too, after a client navigation as well. A loader's `PageMetadata.Lang` overrides it. See [The `lang` attribute](metadata.md#the-lang-attribute).
- An unsupported locale renders the not-found page in the default culture. Any other endpoint whose route has the locale parameter answers a bare 404 for one. Give a parameter that is not a locale another name.
- A supported locale in another case (`/EN/about`) reaches loaders and `params.lang` as configured (`en`).
- Only the URL decides. Pages outside `[lang]` get the default culture, not one from a cookie or `Accept-Language`, so an output-cached page cannot serve one visitor's language to everyone.
- Parent-culture fallback is off. List `nl-BE` as well as `nl` if both should match a request culture provider you add yourself. `MapLocaleRedirect` still sends an `nl-BE` browser to `/nl`.
- `NetjesLocalizationOptions.RouteParameter` names the route parameter when it is not `lang`.

### The locale redirect

`MapLocaleRedirect` sends a visitor to their locale where the URL names none. The visitor's locale is, in this order:

1. The culture in the cookie that `LocaleCookie` names, when you set one and it holds a supported culture's name. The name matches in any case, and nothing else in the cookie counts.
2. The best supported match for the browser's `Accept-Language`: a supported `nl-BE` for `nl-BE`, else `nl`.
3. The default.

It answers:

- `/`: a 307 to `/nl`, query string kept.
- Every other `GET` or `HEAD` without a locale that a localized page answers once the locale is in front: a 307 there. `/about?tab=team` goes to `/nl/about?tab=team`, under the base path too. A client navigation gets a redirect payload, which the router follows.

It leaves these alone:

- The app's own endpoints (`/api/...`), pages outside `[lang]`, posts and other methods.
- A path with a file extension, and anything below `/_netjes/`.
- A URL that no localized page answers, its route constraints included. It keeps its 404: `/docs` beside `app/[lang]/docs/[...rest]/page.tsx` stays a 404, because the catch-all needs a segment.
- A URL that names a locale, supported or not: `/NL/about` renders in `nl`, and `/xx/about` stays a 404.

Its answers vary on `Accept-Language`, and on `Cookie` with a locale cookie. It never sends a location that could lead off the site, from a path such as `//evil.example`. Without `MapLocaleRedirect`, a URL without a locale is a 404.

Why a path without a locale redirects: [ADR 0074](../decisions/0074-paths-without-a-locale-redirect-to-the-visitors-locale-and-the-default-locale-can-go-without-a-prefix.md).

### The default locale without a prefix

By default every locale is in the URL, the default one too (`/en/about`). `PrefixDefaultLocale = false` puts the default locale's pages at the URL without it:

```csharp
builder.Services.AddNetjesLocalization(o =>
{
    o.SupportedCultures = ["en", "nl"];
    o.PrefixDefaultLocale = false; // /about is English, /nl/about Dutch
});
```

- **The page.** `/about` renders `app/[lang]/about/page.tsx` in the default culture. `useLocale()`, `params.lang`, the loaders and `<html lang>` say `en`. `usePathname()`, the payload's URL, `Request.Path` in a loader or an action and the URL a sign-in redirect comes back to say `/about`.
- **Its endpoints.** `/about` runs the page's own endpoints: its `MapPageLoader` loader and its `MapPageAction` action. Their authorization and every other convention apply as at `/en/about`, including `CachePage`, the conventions `MapPages()` adds and a layout loader's.
- **The prefixed URL.** `/en/about` and `/EN/about`, as a visitor sends them, get a permanent redirect to `/about`, so each page has one URL. A client navigation gets a redirect payload.
- **Where the prefix stays.** The prefix stays where the URL without it would lead elsewhere:
  - `/en/nl`, the default locale's page for the slug `nl`, is not redirected to `/nl`, the Dutch home.
  - `/en/api/ping` is not redirected to an endpoint of the app's at `/api/ping`.
  - `/en/_netjes/...`, in any case, is not redirected below Netjes's own `/_netjes/`.
- **Links.** Write the default locale's links without the locale, since a link with it costs a redirect. The pages above keep it (`/en/nl`), because the URL without it is another page. The generated file lists each localized page's URL without the locale too, so `route('/about')` builds it and `isHref('/about')` takes it.
- **The locale parameter.** It takes only supported cultures. With `app/[lang]/page.tsx` and `app/[lang]/[slug]/page.tsx`:
  - `/` is the default home.
  - `/nl` is the Dutch home.
  - `/pricing` is the slug page in the default culture.
  - `/nl/pricing` is the slug page in Dutch.
- **Conflicts.** A page outside `[lang]` at a localized page's URL without the locale stops startup with a `RouteConflictException` that names both files. Examples: `app/about/page.tsx` beside `app/[lang]/about/page.tsx`, `app/page.tsx` beside `app/[lang]/page.tsx`, and a page package's page mounted below `/[lang]`.
- **Page packages.** A page package mounted below the locale (`/[lang]/help`) is at `/help` for the default locale. Its links go below that.
- **With `MapLocaleRedirect`.** A `GET` or `HEAD` without a locale gets one of two answers:
  - A visitor whose locale is another culture gets a 307 to that culture's URL (`/about` to `/nl/about`), where routing gives that URL to the same page.
  - Any other visitor, a crawler without `Accept-Language` included, gets the default locale's page. So does the first kind of visitor where that culture's URL is another page's or an endpoint of the app's, for example `app.MapGet("/nl/reports", ...)` beside `app/[lang]/reports/page.tsx`.

  Both answers vary on `Accept-Language` and on `Cookie`. `MapLocaleRedirect` maps nothing at `/` in this mode, since `/` is the default home, so it ties with no `app/page.tsx`.
- **Without `MapLocaleRedirect`.** `/about` always renders the default locale, and its answer does not vary on `Accept-Language` or `Cookie`.

The decision: [ADR 0074](../decisions/0074-paths-without-a-locale-redirect-to-the-visitors-locale-and-the-default-locale-can-go-without-a-prefix.md).

### Alternate locale URLs

A successful localized page includes one `hreflang` link for each supported culture whose URL routes to the same page pattern. The links use the page's route values and drop the query string. `x-default` points at:

- With a prefixed default locale: the URL without the prefix, where `MapLocaleRedirect` can redirect it.
- With an unprefixed default locale: the default culture's unprefixed page, where that URL is available.

Set `Netjes:SiteUrl` or a [metadata base](metadata.md#the-metadata-base) for absolute URLs.

An explicit `alternates.languages` in metadata replaces the generated list. Set it to `{}` to suppress the tags for a page. Set `NetjesLocalizationOptions.Alternates = false` to turn off generation for every page and the [sitemap](metadata.md#sitemap-and-robots).

The alternates, the sitemap and the export follow the prefix mode: [ADR 0079](../decisions/0079-locale-alternates-sitemaps-and-exports-follow-the-prefix-mode.md).

### A language switcher

`useAlternateLocales()` returns the current page's alternates and follows client navigations. Each `href` is relative to the app root and follows the prefix mode. Leave out `x-default` when listing languages. With the locale redirect, write the visitor's choice into the `LocaleCookie` cookie, so the redirect follows it on the next visit.

```csharp
builder.Services.AddNetjesLocalization(o =>
{
    o.SupportedCultures = ["en", "nl"];
    o.LocaleCookie = "locale";
});
```

```tsx
'use client';
import { useAlternateLocales, useBasePath, useLocale } from 'netjes';

export function LanguageSwitcher() {
  const current = useLocale();
  const basePath = useBasePath();
  return useAlternateLocales()
    .filter(({ locale }) => locale !== current && locale !== 'x-default')
    .map(({ locale, href }) => (
      <a
        key={locale}
        href={basePath + href}
        onClick={() => { document.cookie = `locale=${locale}; path=/; max-age=31536000; samesite=lax`; }}
      >
        {locale.toUpperCase()}
      </a>
    ));
}
```

Netjes reads the cookie, and a server action can set it too. The hook uses the generated URLs even when metadata supplies its own language links.

To send translated strings to the client, use shared props. See [Internationalized routing](redirects-rewrites-headers.md#internationalized-routing).

## Endpoints next to pages

The app's own endpoints share URLs with its pages. Examples are an API under `/api`, a file such as `/robots.txt`, and a Markdown copy of each docs page at `/docs/routing.md` next to `app/docs/[...path]/page.tsx`. For a request, ASP.NET Core ranks the endpoints whose routes match the URL:

1. **Order**, lowest first. Pages, page actions and the endpoints an app maps with `MapGet`, `MapPost` and the like have order 0. `.WithOrder(-1)` puts an endpoint ahead of them.
2. **Route precedence**, segment by segment from the first. A literal (`search.json`) ranks first, then a parameter with a constraint (`{id:int}`), a parameter without one, a catch-all with a constraint and, last, a catch-all without one. A page's `[slug]` is a parameter without a constraint, `[...slug]` is a catch-all with one, `minlength(1)`, and `[[...slug]]` is a catch-all without one.
3. **HTTP methods, then hosts, then accepted content types.** An endpoint that names its HTTP methods ranks ahead of one that names none. Then one that requires a host (`RequireHost`) ranks ahead of one that does not. Then one that lists the content types it accepts, because it binds a form or a JSON body, ranks ahead of one that takes every content type. Pages answer GET and HEAD, and a page action answers POST.

The first endpoint in that order whose route constraints, host, method and content type fit the request answers it. When two endpoints rank first together and both fit, ASP.NET Core throws an `AmbiguousMatchException` and the request answers 500. Netjes warns at startup about an endpoint that ties with a page or a page action: see [An endpoint that ties with a page](#an-endpoint-that-ties-with-a-page).

`MapPages()` also adds a fallback, last in that order. It answers `GET` and `HEAD` with the not-found page for every URL without a file extension that no other endpoint takes. An `app.MapFallback(handler)` of the app's own takes the same URLs but names no HTTP method, so it ranks after Netjes's fallback. It gets the requests with other methods, such as a `POST`, and never a `GET` or a `HEAD`. To change what an unknown URL shows, write `app/not-found.tsx`.

A file next to a catch-all page is the common case. Its route, a literal and then a catch-all with a constraint, ranks the same as the page's `[...path]`. Give it `.WithOrder(-1)`:

```csharp
// app/docs/[...path]/page.tsx renders /docs/routing; this endpoint answers /docs/routing.md.
app.MapMethods("/docs/{**path:regex(\\.md$)}", [HttpMethods.Get, HttpMethods.Head],
        (string path, DocsStore docs) => docs.Markdown(path[..^".md".Length]) is { } markdown
            ? Results.Text(markdown, "text/markdown; charset=utf-8")
            : Results.NotFound())
    .WithOrder(-1);
```

`MapMethods` with GET and HEAD answers both, as a page does. With `MapGet` alone, the page would get the HEAD requests for the file.

A `<Link>` to such a URL works but costs one more request. The router asks the server for a page, gets the file, and then the browser loads the URL in full. Link it with a plain `<a>` instead. Build its URL with the generated `endpointUrl()` and put it under the base path with `useHref`:

```tsx
<a href={useHref(endpointUrl('GET /docs/{**path:regex(\\.md$)}', { path: 'routing.md' }))}>Markdown</a>
```

`{**path}` keeps the slashes of its value, so `{ path: 'guides/caching.md' }` gives `/docs/guides/caching.md`. See [Endpoint URLs](data-loading.md#endpoint-urls). A plain `<a href="/docs/routing.md">` misses the base path when the app has one: see [Base path](#base-path).

In Next.js, a route handler cannot share a folder with a page. A Markdown URL below `app/docs/[...path]` takes a rewrite in `next.config.js` to a route handler at another path. Here the endpoint's order does the same.

Such an endpoint is not a page to the output cache either: it gets no `Cache-Control` from Netjes, and `RevalidatePath` does not evict it. See [Endpoints that are not pages](caching.md#endpoints-that-are-not-pages).

### HEAD requests

Pages answer `HEAD` as they answer `GET`, without the body. So do the `GET` endpoints Netjes maps:

- `/sitemap.xml` and `/robots.txt` (`MapSitemap` and `MapRobotsTxt`).
- The image endpoint `/_netjes/image`.
- The locale redirect at `/` (`MapLocaleRedirect`).

Files in `public/` (the client build in production) answer `HEAD` too. The exception is `/_netjes/antiforgery`. It answers `GET` only, because it sends the client router a token in its body, and the router asks with `GET`. A `HEAD` there gets the not-found page.

An endpoint you map with `MapGet` answers `GET` only, as in any ASP.NET Core app. A `HEAD` to its URL goes to whatever else matches the URL and takes `HEAD`:

- A dynamic page whose pattern matches, such as `app/[slug]/page.tsx` for `/feed`. The page answers as it answers a `GET` of that URL: 200 with its HTML. It answers with its not-found page when its loader returns `Page.NotFound()`, or when the page is in a `[lang]` folder and that segment is not a supported locale.
- Otherwise, for a path without a file extension, the fallback that `MapPages()` adds. It answers with the not-found page (404, HTML).
- Otherwise nothing: a 404 without a body.

A `POST` to that URL gets 405 with `Allow: GET, HEAD`, although the endpoint does not answer `HEAD`. `Allow` also lists the methods of the not-found fallback, which takes `GET` and `HEAD`. For the same reason, a request whose method no endpoint for its URL takes gets 405 rather than 404, with `GET` and `HEAD` in `Allow`. A `POST` to `/nothing/here` gets it, and so does a `POST` to `/other/z.txt`, a path with a file extension that the fallback never answers.

To answer `HEAD` from an endpoint of your own, such as a feed that crawlers and link checkers request, map it for both methods:

```csharp
app.MapMethods("/feed.xml", [HttpMethods.Get, HttpMethods.Head], (FeedStore feed) =>
    Results.Text(feed.ToXml(), "application/rss+xml"));
```

The handler runs for both, and the server drops the body of the `HEAD` answer. A [JSON endpoint](data-loading.md#json-endpoints) mapped this way has one key in the generated `api` map, `GET` and its route (`api['GET /api/status']`), and none for `HEAD`. `endpointUrl()` takes the same `GET` key, for that endpoint and for one that does not answer JSON. See [Endpoint URLs](data-loading.md#endpoint-urls). Next.js answers `HEAD` for every route handler that exports `GET`. Netjes leaves the app's own endpoints to ASP.NET Core, as it leaves their routing. See [ADR 0002](../decisions/0002-server-owns-routing.md).

Netjes's own endpoints answer `HEAD` themselves, so in a localized app a `HEAD` for `/sitemap.xml` or `/robots.txt` reaches the sitemap or `robots.txt`. If they answered `GET` only, `app/[lang]/page.tsx` would take `sitemap.xml` for a locale it does not support and answer with the not-found page.

## Route warnings

Netjes checks the app for route and action mistakes that fail without an error, or only when a request meets them. It runs the check once the app has started, in every mode, and logs one warning per mistake under the category `Netjes.Routing.RouteDiagnostics`. `netjes routes` prints the same warnings after the route table. They never stop the app or fail a command.

The check names only what is likely wrong, not every near name, overlap or positional record. See [ADR 0015](../decisions/0015-route-warnings-name-what-is-likely-wrong.md) (loader and overlap checks), [ADR 0029](../decisions/0029-an-endpoint-that-ties-with-a-page-is-a-route-warning.md) (endpoints that tie with pages), [ADR 0017](../decisions/0017-a-form-input-without-fields-is-empty-not-null.md) (form inputs) and [ADR 0049](../decisions/0049-page-packages-are-mounted-into-the-route-table.md) (page packages).

### A loader parameter that reads the query string instead of a route value

Loaders bind like minimal APIs. A string or `TryParse` parameter with no binding attribute takes the route value of the same name, in any case, and otherwise the query string. So `(string id)` on `/blog/[slug]` gets `?id=`, never the slug. `(string[] slug)` on `/docs/[...slug]` gets `?slug=`, because a route value binds only to a single value (a catch-all's value is its segments joined by `/`).

```csharp
// Warns: 'id' binds from the query string and route parameter 'slug' is bound by nothing.
app.MapPageLoader("/blog/[slug]", (string id, PostStore posts) => ...);

// Fine: the parameter is named after the route value.
app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) => ...);
```

The warning names the page or layout file, the query parameters and the route parameters nothing binds, once per loader. Special cases:

- **A near name.** When a query parameter has a near name of an unbound route parameter, only that parameter is named, in a warning of its own. Near means two edits or fewer, like `slg` for `slug`, or for an array the route parameter's own name in any case. The other query parameters count as ordinary.
- **Every route parameter bound.** There is no warning when the loader itself, or a layout loader above it, binds every route parameter. `(string id, string? q)` on `/projects/[id]` is fine, and so is `(int? page)` on `/[locale]/blog` when the loader of `app/[locale]/layout.tsx` takes `locale`.
- **A page package's loaders.** They are not held to binding the values of the prefix the package is mounted at. `(string? q)` on a package's page under `/[tenant]/help` gets no warning about `tenant`, which the package cannot know. The app's own loaders below the mount are held to it.
- **A route group with parameters.** A page loader mapped in `app.MapGroup("/{tenant}").MapPageLoader("/projects", ...)` has the group's route parameters too. `(string tenant)` or `[FromRoute] string tenant` binds that value, and a warning names the URL as mapped, `/{tenant}/projects`. The page answers at `/acme/projects`, but the generated `Href` type, `route()` and `isHref` know it by its file's URL, `/projects`. Put a URL segment such as a tenant in the file tree instead: `app/[tenant]/projects/page.tsx`.
- **Parameters never named.** These are parameters with a binding attribute (`[FromQuery]`, `[FromRoute]`, `[FromHeader]`, `[FromServices]`, `[AsParameters]`), services, `HttpContext`, `ClaimsPrincipal`, `CancellationToken` and types that bind themselves (`BindAsync`).
- **A parameter that reads the request body.** A complex type with no binding attribute, or a `[FromBody]` one, is no warning. It stops the app at startup; see [Binding](data-loading.md#binding).

A layout loader binds only the route values of its own URL. A query parameter of a layout loader that has the name of a route parameter of a page below it gets a warning of its own:

```csharp
// Warns: above app/projects/[id]/page.tsx, 'id' gets ?id=, never the project's id.
app.MapLayoutLoader("/projects", (string id) => ...);
```

Read that value in the page's loader. See [Layout loaders](data-loading.md#layout-loaders).

To fix it, name the parameter after the route value, or bind it with `[FromRoute(Name = "slug")]`. Mark it `[FromQuery]` when the query string is what you mean.

### Two pages that match the same URLs

Two pages that match the same URLs get a warning naming both files, the URLs they share and the page ASP.NET Core's route precedence picks:

- `app/[id]/page.tsx` next to `app/[...rest]/page.tsx`: `/x` goes to `[id]`, and the catch-all only gets URLs of two or more segments.
- `app/docs/page.tsx` next to `app/docs/[[...slug]]/page.tsx`: `/docs` goes to the page.
- `app/en/[slug]/page.tsx` next to `app/[lang]/about/page.tsx`: `/en/about` goes to `en/[slug]`.

No warning for:

- Pages that cannot match one URL: literals that differ, or a catch-all next to a page without that segment (`app/docs/page.tsx` and `app/docs/[...slug]/page.tsx`, since `[...slug]` needs at least one segment).
- A page that is another page with literals in place of some parameters, such as `app/blog/new/page.tsx` next to `app/blog/[slug]/page.tsx`. The literal wins, as in Next.js.

The literal exception holds within the app, or within one [page package](#page-packages), but not between the two. The app's `app/help/[section]/page.tsx` next to a package's `settings/page.tsx` at `/help/settings` is warned, both ways round. Otherwise a package update that adds a page would take a URL from the app without a word, or the app would take one from the package. An app page that replaces a package's page counts as the package's.

To fix it, rename or move one of the pages so the patterns do not overlap. For a page next to an optional catch-all, drop the page and handle the empty case in the catch-all, or make the catch-all a required `[...slug]`. Two pages of one shape, such as `app/[lang]/about/page.tsx` and `app/[slug]/about/page.tsx`, are an error that stops the app at startup, not a warning. So are two files for one convention in one folder (`page.tsx` and `page.jsx`).

### An endpoint that ties with a page

An endpoint of the app that ranks the same as a page or a page action for some URLs makes ASP.NET Core answer those requests with 500. See [Endpoints next to pages](#endpoints-next-to-pages). The warning names the endpoint's HTTP methods and route, the page file or the page's action, and the URLs they share:

```text
GET /docs/{**path:regex(\.md$)} and the page app/docs/[...path]/page.tsx both match URLs like /docs/[...path] with the same order and route precedence, so ASP.NET Core cannot choose between them and answers those requests with 500 (AmbiguousMatchException). Give the endpoint .WithOrder(-1) if it should answer them, or change its route.
```

An endpoint is warned when all of these hold for it and the page or its action:

- They share an HTTP method.
- They have the same order and the same route precedence.
- They have the same literals, in any case.
- They share a host, as written, or neither requires a host.
- Both list accepted content types, or neither does.

Warned:

- `app.MapGet("/About")` next to `app/about/page.tsx`.
- `app.MapGet("/blog/{id}")` next to `app/blog/[slug]/page.tsx`.
- `app.MapPost("/contact", Submit)` next to a page action of `app/contact/page.tsx` that binds no form input.
- `app.MapLocaleRedirect()` next to `app/page.tsx`.

Two endpoints that both list content types tie for a request without a body, which has no content type, even when they accept different ones. Next to a page action that binds a form, a `MapPost` that binds JSON gets the JSON posts and the page action the form posts. A POST without a body answers 500.

An endpoint that ranks ahead of the page or after it, or that no request reaches together with it, is not warned:

- A literal such as `/docs/search.json` next to `[...path]`.
- An endpoint with `.WithOrder(-1)`.
- An endpoint with other HTTP methods than the page.
- An endpoint that requires a host where the pages require none, or the reverse.
- An endpoint whose host differs from the pages' only in case, which ASP.NET Core keeps apart.
- An endpoint that answers every method (`app.Map`). It ranks after the page for GET and HEAD, so the page answers those.

Hosts are compared as written, so a host wildcard next to one it covers (`*.example.com` and `*.shop.example.com`) can tie and is not warned.

Some warnings name endpoints that never fail:

- Route constraints are not compared. `/{org:alpha}/projects` is warned next to a page loader mapped in `app.MapGroup("/{tenant:int}")`, though no URL fits both.
- A matcher policy of the app's own, as API versioning has, can tell an endpoint apart from a page.
- Two endpoints that list different content types fail no request when a third endpoint for the URL takes every content type, such as the app's `MapFallback`. The third endpoint gets the posts without a body.

To fix it, give the endpoint `.WithOrder(-1)` if it should answer those URLs, or change its route. If the page should answer them, give the endpoint an order above 0, such as `.WithOrder(1)`.

### A form input that refuses a post without a checkbox

A browser leaves out of its post an unchecked checkbox and a list with nothing checked or chosen (checkboxes of one name, a `<select multiple>`). ASP.NET Core's form binding builds a positional record only from every one of its constructor's fields, so it refuses such a post with 400 before the action runs.

A server action or page action that binds a `[FromForm]` positional record whose constructor takes a `bool`, a `bool?` or a list gets a warning. The warning names the action (the page file, for a page action), the type and those fields:

```csharp
// Warns: a post without 'Pinned', as for an unchecked box, is refused.
public sealed record PinInput([Required] string? Text, bool Pinned);

// Fine: a missing field keeps its default.
public sealed record PinInput
{
    [Required] public string? Text { get; init; }
    public bool Pinned { get; init; }
}
```

A positional record of text fields only gets no warning, since a browser posts a text field even when empty. Neither does a JSON input. To fix it, give the type `init` properties, or bind the checkbox as a parameter of its own, `[FromForm] bool? stay`. See [Validation](actions-and-forms.md#validation).

### A page package that draws its own shell, inside the app's chrome

A [page package](#page-packages) whose layout draws a whole page around its pages, with a header and navigation of its own, says so with `PagePackage.DrawsItsOwnShell`. In an app whose root layout draws the site's header and footer, its pages would show both.

The warning names the root layout and the package. It appears when such a package is mounted, the app has an `app/layout.tsx`, and no route group layout sits directly below it, such as `app/(site)/layout.tsx`. To fix it, keep the root layout to what every page needs and move the site's chrome into a group. See [Route groups and private folders](#route-groups-and-private-folders) and [The app's root layout](page-packages.md#the-apps-root-layout). Netjes cannot see what a layout draws, so an app that has such a group gets no warning, wherever the package is mounted.

### A page package in the build that is not mounted

In production, a package listed in `netjes({ packages })` is in the client build, and its pages ship with it. When the app mounts no such package, no URL serves them, and the warning names the package. Mount it with its extension, or take it out of `packages` and build again. Development and the commands read the packages from `node_modules`, not from a build, so they do not report it.

### A page package whose pages stream, under a policy without a nonce

A package whose pages stream, with `Page.Defer` or a Suspense boundary still waiting when the shell goes out, says so with `PagePackage.RequiresNonce`. The warning names the package and the policy when such a package is mounted and `NetjesOptions.ContentSecurityPolicy` has no `{nonce}` and refuses inline scripts, as a [hash-based policy](security.md#hash-based) does. Browsers then block what its pages stream. To fix it, use a policy with a nonce. A policy the app writes itself, rather than through the option, is not checked.

### A metadata file that is neither served nor linked

Netjes reads [metadata files](metadata.md#icons-and-the-manifest) only at the root of the app directory. The warning appears for a file named like one (`favicon.ico`, `icon*`, `apple-icon*`, a web app manifest or a social image file) in any of these places:

- **A folder below the app directory's root.** Move the file to the root to link it from every page, or rename it.
- **A parallel route slot.** Move a social image to the route folder outside the slot.
- **A mounted page package.** Leave the file out of the package. The app adds its own at the root of its app directory.

The check reads the files, so it runs in development and in the commands, not in production.

### Hiding the warnings

There is no option to turn the check off. To hide the warnings, raise the category's log level in `appsettings.json`. Do this for an overlap you keep on purpose, a route value only middleware reads, or an endpoint that a matcher policy of your own tells apart from a page:

```json
{
  "Logging": {
    "LogLevel": {
      "Netjes.Routing.RouteDiagnostics": "Error"
    }
  }
}
```

That hides every kind, and the warning logged when the check itself cannot run. The check sees the routes as they are at startup, so a page added while the development server runs is checked on its next start.

## The route table

`netjes routes` (or `npm run routes` in an app made with `netjes new`) prints the pages as ASP.NET Core maps them. Each page shows its pattern, file, loader, page action, props type, output caching and authorization. The other endpoints and the route warnings follow. With a page package mounted, a Package column names the package of each page and of each endpoint its mount maps. A list of the mounted packages follows, with their versions, prefixes and overrides. `--json` prints the same as JSON. See [the netjes command](../reference/cli.md#netjes-routes).

App code and tests read the same from the endpoints, without running the command. Every endpoint that serves a page carries `PageRouteMetadata`:

- Its `Pattern` is the page's pattern in the report.
- The report's loader is the `IsLoader` of the page's `GET` endpoint. It is true when `MapPageLoader` maps it.
- The report's output caching is true when that endpoint carries an output-cache policy, from `CachePage`, `.CacheOutput(...)` or an `[OutputCache]` attribute.
- `CachedPageMetadata`, with the duration and tags, is only on the endpoints `CachePage` is put on.

A base policy, `options.AddBasePolicy(...)`, applies to requests and is on no endpoint, so a page that only a base policy caches is listed as not cached. See [endpoint metadata](../reference/csharp-api.md#endpoint-metadata).

## In development and production

In development Netjes reads the page files from `app/` and reads them again when they change. A new page answers on the next request, and the browser picks up edits through Vite's hot module replacement. In production the routes come from the Vite build's manifest, so a page file that was not built does not exist.

A mounted page package's pages come from `node_modules` in development. A page added to a package that a workspace links in answers without a restart. In production they come from the client build's record of the packages (`dist/client/.vite/netjes.json`).

## What is not there

- **Route handlers.** A `route.ts` file in `app/` stops the app in development and fails `vite build` (and so `netjes build` and `dotnet publish`). The message says to map a C# minimal API endpoint next to the pages instead, with `app.MapGet` or `app.MapPost`; see [Endpoints next to pages](#endpoints-next-to-pages). Its JSON shape reaches the client through the generated `api` schemas; see [JSON endpoints](data-loading.md#json-endpoints).
- **The pages router.** Only `app/` is routed, as [ADR 0010](../decisions/0010-app-router-with-csharp-layout-loaders.md) decides. An app with Next.js pages router files in a `pages/` folder stops at startup, and the message says what to do with each:
  - A page moves to its `app/` name: `pages/about.tsx` to `app/about/page.tsx`, `pages/index.tsx` to `app/page.tsx`. A `.js` page moves to a `.jsx` file, since `app/` routes `.tsx` and `.jsx` only: `pages/index.js` to `app/page.jsx`.
  - `pages/404.tsx` moves to `app/not-found.tsx`, and `pages/500.tsx` and `pages/_error.tsx` to `app/error.tsx`.
  - `pages/_app.tsx` and `pages/_document.tsx` move to `app/layout.tsx`, the root layout, which wraps every page. Netjes renders `<html>`, `<head>` and `<body>` around it. Put the head tags of `_document.tsx` in [metadata](metadata.md), or in `<title>`, `<meta>` and `<link>` tags the layout renders. `<html lang>` comes from `NetjesOptions.Lang` or a loader's `PageMetadata.Lang`; see [The `lang` attribute](metadata.md#the-lang-attribute).
  - An API route in `pages/api/` becomes a C# minimal API endpoint (`app.MapGet`, `app.MapPost`), like a route handler.

  `404`, `500`, `_error`, `_app` and `_document` count at the root of `pages/` only, as in Next.js: `pages/blog/404.tsx` is a page, `app/blog/404/page.tsx`. The check looks at `.tsx`, `.jsx` and `.js` pages and at `.ts`, `.tsx`, `.js` and `.jsx` files in `pages/api/`. It skips tests, declaration files, anything in a `_` folder, other files whose names start with `_`, and `.ts` files outside `pages/api/`, which cannot hold JSX. The message names every special file and up to five other files, and counts the rest. [`netjes info`](../reference/cli.md#netjes-info) checks the `pages/` folder in the app's root by the same rule, flagging the same files but listing up to three pages and three API routes.
- **Intercepting folders outside a slot.** An intercepting folder works only inside a `@slot` folder; see [Intercepting routes](#intercepting-routes).
- **Redirects, rewrites and headers in configuration.** These are ASP.NET Core middleware: see [Redirects, rewrites and headers](redirects-rewrites-headers.md).
