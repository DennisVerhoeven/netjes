# Routing

This guide is for app developers. It covers how the files in `app/` become URLs, how pages link to each other and navigate in the browser, and how a component reads the URL. The conventions are the Next.js App Router's; [Coming from Next.js](../coming-from-nextjs.md) lists where Netjes differs. Data for pages and layouts comes from C# loaders, described in [Data loading](data-loading.md).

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

A page without a C# loader renders with no props. A page with one reads its props through `definePage` and the generated schema ([Data loading](data-loading.md#reading-props-in-a-page)).

Page files are `.tsx` or `.jsx`. Tests next to them (`page.test.tsx`, `page.spec.jsx`) are not pages, and any other file in a folder is an ordinary module you can import.

Each page file becomes an ASP.NET Core endpoint with a route template: `blog/[slug]` is `/blog/{slug}`, `docs/[...path]` is `/docs/{**path:minlength(1)}` and `shop/[[...filters]]` is `/shop/{**filters}`. `app.MapPages()` maps every page that has no loader of its own, plus a fallback that renders the 404 page; `app.MapPageLoader(pattern, ...)` maps a page with a loader. Pages are endpoints, so the ASP.NET Core matcher decides precedence and conventions such as `.RequireAuthorization()` work as on any minimal API. The browser never matches routes itself: it asks the server for every page ([ADR 0002](../decisions/0002-server-owns-routing.md)).

## Layouts, boundaries and other special files

A folder can hold these files next to its `page.tsx`:

| File | What it does |
|---|---|
| `layout.tsx` | Wraps every page in and below the folder. It stays mounted while the user navigates between those pages, so its state survives. |
| `template.tsx` | Like a layout, but mounted again on every navigation to another path. |
| `loading.tsx` | The Suspense fallback while a page below waits for deferred values or code. |
| `error.tsx` | The error boundary for the pages below the folder's layout. |
| `not-found.tsx` | Rendered when the loader of a page in or below the folder returns `Page.NotFound()`. The root one also renders for unknown URLs, except below a [page package's](#page-packages) mount, which renders its own. |
| `forbidden.tsx` | Rendered for `Page.Forbidden()` and for an empty 403 from authorization. |
| `unauthorized.tsx` | Rendered for `Page.Unauthorized()` and for an empty 401 from authorization. |
| `global-error.tsx` | In `app/` only: rendered without any layout when even the error page fails. |
| `default.tsx` | In a `@slot` folder only: what a [parallel route](#parallel-routes) renders when no page in it matches. |

Per folder they nest as the App Router nests them: layout, then template, then error boundary, then the `loading.tsx` Suspense boundary, then the folder below or the page.

### Layouts

A layout gets `children` and the page's `params` (`LayoutProps`). The root layout, `app/layout.tsx`, wraps every page; it is where the global stylesheet is imported and the site's title template is set:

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

React renders the whole document ([ADR 0003](../decisions/0003-react-renders-the-whole-document.md)): Netjes writes `<html>`, `<head>` and `<body>` around the root layout, so a layout returns what goes inside the body. Tags such as `<title>` and `<link rel="icon">` that a layout or page renders end up in the head.

A layout cannot put attributes on `<html>` or `<body>`. A script can, before React hydrates the document: a theme script ([a `beforeInteractive` `<Script>`](metadata.md#code-that-runs-before-the-first-paint)), a browser extension or a translator. In development React logs a hydration error for each attribute on an element that the element's props do not have, such as one a script added (it does not check attributes in production), so Netjes renders both elements with `suppressHydrationWarning`. React then logs nothing for the attributes of those two elements, `lang` included, and when it hydrates the page it leaves an attribute as the script set it. In production, a page that the browser renders itself because no sidecar was ready ([When no sidecar is ready](rendering-and-streaming.md#when-no-sidecar-is-ready)) loses such attributes: React then replaces the attributes of both elements with its own. The `lang` of `<html>` is Netjes's to set: `NetjesOptions.Lang`, or a loader's `PageMetadata.Lang` ([The `lang` attribute](metadata.md#the-lang-attribute)).

The prop also covers the text directly in `<body>`, with no element or `<Suspense>` boundary around it, such as text that a root layout returns next to `{children}`, or that a page returns outside any element when its layouts add none. React does not compare that text with the server's, in development or in production: when the two differ, nothing is reported and the page keeps showing the server's text until that text changes. Text inside an element is compared as usual, so put top-level text that can differ between the server and the browser, such as a time, in an element. A mismatch in the head, or in any element in the body, is reported as before ([ADR 0026](../decisions/0026-netjes-html-and-body-skip-reacts-attribute-check.md)), apart from the text of the `<style>` elements that hold a page's CSS in development, which Vite's client owns once it runs ([ADR 0035](../decisions/0035-development-styles-are-inlined-from-the-client-build.md)).

A layout that needs data gets it from a C# layout loader, `app.MapLayoutLoader(...)`, and declares it with `defineLayout` ([Layout loaders](data-loading.md#layout-loaders)). A layout loader's conventions, such as `.RequireAuthorization()`, cover every page below it.

### Error, not-found, forbidden and unauthorized pages

An `error.tsx` gets `{ error, reset }` (`ErrorPageProps`). `error.status` holds the HTTP status of a server answer behind the error, such as the status the server rendered the page with. `reset()` renders the segment again after an error a segment's boundary caught, and loads the page from the server again (`router.refresh()`) on an error page the server rendered. `error.withheld` is true when the message is a stand-in that Netjes wrote for one it does not show, such as the reason phrase the server sends for an exception while error details are off, so the page shows the message only when it is not withheld:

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

An error thrown in the browser reaches the page as it was thrown, with its own class, message and stack, also when only the router's own boundary caught it and handed it to the root `app/error.tsx`. Of those, only a failed server action's `ServerActionError` has a `status`, so `error.status ?? 500` shows 500 for the others. On the page the router's own boundary shows, `reset()` does nothing: that boundary clears only when the page changes, so a retry there is a link or a full reload. The [React API reference](../reference/react-api.md#errorpageprops) lists what the error holds for each kind of failure.

An error boundary sits inside its folder's layout, so it catches errors in the pages and folders below, not in that layout itself. To catch an error in a layout, put an `error.tsx` in the folder above. On the server, an exception in a loader or a render gets the nearest `error.tsx` above the failing segment, with status 500 (or the status of a `BadHttpRequestException`).

`Page.NotFound()`, `Page.Forbidden()` and `Page.Unauthorized()` from a page loader render the nearest `not-found.tsx`, `forbidden.tsx` or `unauthorized.tsx`, in the page's folder or one above it, inside the layouts above that file, with status 404, 403 or 401. Without a `forbidden.tsx` or `unauthorized.tsx` the error page renders instead. Authorization that answers an empty 401 or 403 gets the same pages; with cookie authentication, answer those statuses instead of redirecting to a login page, as the TaskBoard example does:

```csharp
options.Events.OnRedirectToLogin = context =>
{
    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
    return Task.CompletedTask;
};
```

To send the visitor to a sign-in page instead, with the URL to come back to, answer `OnRedirectToLogin` with `Page.RedirectToSignIn(context.HttpContext, "/sign-in")`: a document gets a redirect, a client navigation a redirect payload the router follows, and a server action's call keeps its 401 ([Sending a visitor to sign in](security.md#sending-a-visitor-to-sign-in)).

An unknown URL renders the root `not-found.tsx` inside the root layout, with status 404. Its endpoint, the fallback that `MapPages()` adds, serves no page and carries none of the layout loaders' conventions, so Netjes authorizes the layout loaders on the way first, each as the pages in its folder would be: with its own conventions and those of the loaders above it, which every page there carries, and for a file page `MapPages()`'s too, or the fallback policy. A visitor one of them refuses gets the not-found page inside the layouts above that loader's layout, still with 404, since `MapPages()`'s conventions never challenge an unknown URL: with `app.MapLayoutLoader("/", ...).RequireAuthorization()`, or with `app.MapPages().RequireAuthorization()` and any root layout loader, a signed-out visitor of `/nope` gets `app/not-found.tsx` without the root layout. The pages of other endpoints that serve no page, such as a server action's empty 401 or a minimal API's `Page.NotFound()`, a page's `unauthorized.tsx` and `forbidden.tsx`, and a page's status and error pages from before its authorization ran, such as a rate limiter's 429, render the same way, with their own status ([Security](security.md#layout-loaders-around-404-and-error-pages)). A fallback policy is different: it covers the fallback as every endpoint without authorization metadata, so a visitor it refuses gets its challenge for an unknown URL, a 401 or a login redirect, before any page renders. Below a page package's mount, `ConfigureNotFound(...)` gives the unknown URLs an endpoint with conventions of their own, such as `AllowAnonymous()` ([Page packages](page-packages.md#404-and-error-pages-under-a-mount)).

An app with no `not-found.tsx` or `error.tsx` gets Netjes's built-in 404 and error pages. Special pages export `metadata` like any page, and the layouts' title templates apply to them ([Metadata](metadata.md)).

### Redirects for missing addresses

`app.MapNotFoundHandler(...)` moves or retires an old URL without touching any working page. On `GET` and `HEAD`, the handler runs when the request reaches a Netjes not-found endpoint or the end of the pipeline without a matching endpoint. It also runs when a page loader returns `Page.NotFound()` and endpoint filters leave it not-found. A live page, a served static file, an authorization denial and anything under `/_netjes` bypass the handler.

```csharp
app.MapNotFoundHandler(http => ValueTask.FromResult<NotFoundResponse?>(http.Request.Path.Value switch
{
    "/old-guide" => NotFoundResponse.Redirect("/guide", StatusCodes.Status301MovedPermanently),
    "/retired-guide" => NotFoundResponse.Gone(),
    _ => null,
}));
```

Handlers run in registration order. Return `null` to let the next handler try, or to let Netjes send the usual 404. The request keeps the visitor's path and query, including any page-package mount or locale prefix. Under a base path, read `Request.PathBase` too. Take the destination from your own redirect rules, never from the visitor's input.

Netjes checks each same-origin hop of its own spelling and locale redirects. A destination counts as a pass if any checked chain could lead back to the same address or reach eight hops. For example, with `TrailingSlash.Never`, `/posts/old//` can match `/posts/[...rest]` and redirect to `/posts/old/`, which matches `/posts/[slug]` and redirects back to `/posts/old`. A different slug, such as `/posts/Old` when `/posts/old` is missing, is still allowed.

The destination can negotiate a different locale than the request did. Netjes checks the destination for every supported locale and for the default, each with no cookie and no language header. A handler cannot redirect a missing `/en` to a root that negotiates back to `/en`, even when the current request prefers `nl`.

See [Error handling](../error-handling.md) for what runs before the handler, how client navigations follow its redirect and when a cache can keep its answer.

## Dynamic segments

| Folder | Matches | `params` in React | What a loader binds |
|---|---|---|---|
| `[slug]` | one segment: `/blog/hello` | `{ slug: 'hello' }` | `string slug` = `"hello"` |
| `[...path]` | one or more segments: `/docs/a/b` | `{ path: ['a', 'b'] }` | `string path` = `"a/b"` |
| `[[...path]]` | none or more: `/docs`, `/docs/a/b` | `{ path: [] }`, `{ path: ['a', 'b'] }` | `string? path` = `null`, `"a/b"` |

A catch-all must be the last segment. Parameter names are letters, digits and underscores, not starting with a digit, and each name appears once in a route, in any case. Literal segments match in any case, as ASP.NET Core routes do, and a request in another case is redirected to the file's spelling ([One URL per page](#one-url-per-page)). Route values reach loaders and `params` as the URL spelled them.

Build URLs with `route()` from the generated file, which encodes each value and takes catch-all values as arrays. A value or a catch-all entry of `.`, `..` or `''` throws, since the browser would resolve the URL to another path. The third argument is the query, and `{ hash }` in the fourth is the fragment:

```tsx
import { route } from '../generated/netjes.ts';

route('/blog/[slug]', { slug: post.slug });          // '/blog/hello-world'
route('/docs/[...path]', { path: ['guides', 'a b'] }); // '/docs/guides/a%20b'
route('/projects/[id]', { id }, { done: 2 });          // '/projects/web?done=2'
route('/docs/[...path]', { path: ['guides', 'caching'] }, undefined, { hash: 'keys' }); // '/docs/guides/caching#keys'
```

## One URL per page

ASP.NET Core matches literal segments in any case and ignores one trailing slash, so a page answers many URLs: `/about`, `/About`, `/ABOUT/`. Served as they are, each would be a page of its own to a crawler and to the output cache, and a `<Link>` is marked current only on the spelling it names. Two settings give a page one spelling, the one its file names:

| Option | Default | What it does |
|---|---|---|
| `RedirectLiteralCase` (`Netjes:RedirectLiteralCase`) | `true` | `/About` and `/ABOUT` answer 308 with `Location: /about`, the spelling of `app/about/page.tsx`. `false` answers every case, as ASP.NET Core does. |
| `TrailingSlash` (`Netjes:TrailingSlash`) | `Ignore` | `Ignore` answers `/about` and `/about/` alike. `Never` answers `/about/` with a 308 to `/about`. |

```csharp
builder.Services.AddNetjes(options => options.TrailingSlash = TrailingSlash.Never);
```

What a redirect changes, and what it keeps as it was sent:

- Only the literal segments change case, the ones the file names: `/Blog/Hello-World` goes to `/blog/Hello-World`, and the loader of `app/blog/[slug]` gets `Hello-World` either way. The query string goes along as sent (`/About?Tab=Team` goes to `/about?Tab=Team`), and so does the base path, in its own case (`/Docs/About` goes to `/Docs/about` under `UsePathBase("/docs")`).
- Values go out encoded as they came: `/Blog/caf%C3%A9` goes to `/blog/caf%C3%A9`, and `%2F` stays `%2F`.
- Under `Ignore`, a trailing slash stays: `/About/` goes to `/about/`. Under `Never` it goes, a catch-all's included: `/docs/a/b/` goes to `/docs/a/b`, so `[...path]` gets `a/b` and not `a/b/`. `/` stays `/`, at the root and under a base path.
- A client navigation to another spelling (a `<Link>` or `router.push`) gets a redirect payload, and the router shows the file's spelling. A `HEAD` gets the 308 as a `GET` does.
- `/robots.txt` and `/sitemap.xml`, from `MapRobotsTxt` and `MapSitemap`, answer one spelling too, with a plain 308.

What it leaves alone:

- Requests with another method: a form that posts to `/About/` gets its answer at that URL.
- The app's own endpoints, a minimal API that renders a page (`Page.Render`) and the not-found page.
- A request that a rewrite or a re-execution changed (`UseRewriter`, `UseStatusCodePagesWithReExecute`, `UseExceptionHandler`, the page Netjes renders for a failed form post). The redirect reads the URL the client sent, the request target, and acts only when it spells the path routing matched ([rewrites](redirects-rewrites-headers.md#rewrites)).
- A request target that browsers do not send: one with `.` or `..` segments (`/./About`), which the server resolves before routing, or one in absolute form (`GET http://example.com/About`), which clients send only to a proxy. It is answered as before, and under output caching its page can be stored under `/About` ([caching](caching.md#how-entries-are-keyed)).
- TestServer, which `WebApplicationFactory` tests run on: it passes on no request target, so nothing is redirected there ([testing](testing.md#the-app-over-http)).
- The case of the base path and of route values: in a `[lang]` folder, `/EN/about` is still a URL of its own next to `/en/about`.
- A URL whose redirect could lead off the site or to another page, such as `//other.example/` under a root catch-all with `Never`: it is answered as it was sent. See [security](security.md#redirects).

A loader that compared the URL's spelling of its literal segments, to redirect to its own, can drop that check; a check of a route value's case (a slug) stays the loader's.

Browsers keep a 308 and follow it again without asking the server. After a folder is renamed to another case (`about` to `About`), a visitor whose browser followed the old redirect from `/About` to `/about` is sent round in a loop until the browser forgets it. Behind a proxy or CDN that adds a trailing slash to URLs, `Never` loops at once: turn off one of the two.

Next.js matches a route in its file's case only, so `/About` is a 404 there, and by default (`trailingSlash: false`) it answers `/about/` with a 308 to `/about`, as `TrailingSlash.Never` does. Netjes keeps a link in another case working, and leaves a trailing slash as ASP.NET Core has it unless you choose `Never` ([ADR 0039](../decisions/0039-a-page-url-has-one-spelling.md)).

## Route groups and private folders

A folder in parentheses, `(marketing)`, adds nothing to the URL. Use it to give some pages a layout of their own: `app/(marketing)/layout.tsx` and `app/(app)/layout.tsx` can both sit at `/`, each wrapping its own pages. If two groups put layouts at one URL, a layout loader names the folder rather than the URL: `app.MapLayoutLoader("app/(app)", ...)`.

A folder whose name starts with `_`, such as `_components`, is not routed, so components can live next to the pages that use them.

A group can hold the site's chrome, so pages outside it do not get it. Keep `app/layout.tsx` to the providers and the skip link, and put the header and footer in `app/(site)/layout.tsx`, with the site's pages in `app/(site)/`. The URLs stay as they were, and the client router moves between groups without loading a new document. An app that mounts a [page package](#page-packages) that draws its own shell does this, so the package's pages do not render inside the site's header.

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

On every request and every client navigation, the server picks what each slot renders: the slot's page whose path below the layout matches the current page (parameters match by position, `[...x]` covers any depth, and the most specific page wins), else the slot's `default.tsx`, else nothing (the prop is `null`). A slot page gets its own route values as `params`, under its own parameter names. Inside a slot folder only `page` and `default` files count.

## Intercepting routes

An intercepting route shows another page inside a slot, the way a photo opens in a modal over a feed. It is a folder inside a slot whose name starts with `(.)` (the slot's own level), `(..)` (one level up; `(..)(..)` two), or `(...)` (the root), followed by the path it intercepts:

```text
app/
  layout.tsx                        renders the modal slot next to children
  feed/page.tsx                     /feed
  photo/[id]/page.tsx               /photo/7: the full page
  @modal/default.tsx                renders nothing
  @modal/(.)photo/[id]/page.tsx     /photo/7 in the modal slot
```

A client navigation to `/photo/7` from a page inside the slot's layout keeps that page on screen, with its state, and renders the intercepting page in the slot. The intercepting page gets the props of the real page's loader and its own `params`. Back closes it, and `router.refresh()` keeps it open over the page it opened on. A document request, such as a reload or a shared link, always shows the real page. Intercepting folders work only inside a slot.

## Page packages

A page package brings pages, layouts, boundaries, loaders and actions in an npm package and a NuGet package of one version, and the app mounts it at a prefix: the package's C# extension, which calls `MapPagePackage`, before `app.MapPages()`, and its name in `netjes({ packages })`. [Page packages](page-packages.md) covers mounting and writing one; this section is what it changes in the route table.

```csharp
app.MapHelpCenter("/help");                     // the package's app/contact/page.tsx answers /help/contact
app.MapHelpCenter("/(marketing)/help");         // the same URL, inside app/(marketing)/layout.tsx
app.MapHelpCenter("/[tenant]/help");            // /acme/help/contact, with tenant a route value
app.MapPages();
```

The prefix is written in folder syntax, with literal segments, `[name]` values and `(group)` groups. The package's folder of pages goes under the prefix's folders and merges with the app's `app/` folder by folder, route groups included: the package's `layout.tsx` at the mount wraps the app's own pages in `app/help/`, and its `(center)` group wraps the app's pages in `app/help/(center)/`. The app's layouts above the mount wrap the package's pages. Each file keeps an id that names its package, such as `@acme/help-center/app/contact/page.tsx`, which errors, `netjes routes` and telemetry use. The app's `route()` and `Href` hold the package's pages at their URLs, with the prefix's values first: `route('/[tenant]/help/contact', { tenant })`.

An app page of the same shape as a package's page stops `MapPages()`, naming both files, unless `.Override(pattern)` on the mount names it: `app.MapHelpCenter("/help").Override("/help/contact")` renders `app/help/contact/page.tsx` in place of the package's page, with the package's loader and page action. Two packages' pages of one shape, and two segment files for one folder from the app and a package, stop the app too; layouts and boundaries cannot be replaced ([Replacing a page](page-packages.md#replacing-a-page)).

Conventions on the mount, such as `.RequireAuthorization()`, apply to the package's own pages and endpoints, not to the app's pages under the prefix, which the layout loaders above them protect as before. An unknown URL below the mount renders the package's `not-found.tsx`, inside its layouts and the app's above the mount, after the layout loaders on the way, and `MapPages()`'s authorization, have authorized the visitor ([404 and error pages under a mount](page-packages.md#404-and-error-pages-under-a-mount)). Three [route warnings](#route-warnings) are about packages: a package that draws its own shell inside the app's chrome, a package in the build that is not mounted, and a package whose pages stream under a policy without a nonce.

## Linking and navigating

### Links

[`<Link>`](../reference/react-api.md#link) renders an `<a>` and navigates in the browser: it asks the server for the next page's props as JSON, loads the page's code, and swaps it in while the layouts above stay mounted.

```tsx
import { Link } from 'netjes';
import { route } from '../generated/netjes.ts';

<Link href={route('/blog/[slug]', { slug: post.slug })}>{post.title}</Link>
<Link href={route('/docs/[...path]', { path: ['guides', 'caching'] }, undefined, { hash: 'keys' })}>Cache keys</Link>
<Link href="/about" className="aria-[current=page]:font-bold">About</Link>
```

- `href` is typed by the app's routes once `netjes generate` has written `generated/netjes.ts`: a path no page serves is a type error. `Href.parse(value)` from the generated file checks a URL that comes from data, such as a CMS ([Typed links](data-loading.md#typed-links)). A link that a C# loader or the shared props send as a `Netjes.Href` has been checked against the pages when the props were parsed, so it goes to `href` as it is ([Links from C#](data-loading.md#links-from-c)).
- The link gets `aria-current="page"` when it goes to the page on screen, which screen readers announce and styles can target: its path is the page's, with `/docs` and `/docs/` counted as one, and the page has the same values for every query parameter the link names, in any order. Parameters the link leaves out do not count: on `/blog?tag=react&utm_source=nl`, the links `/blog?tag=react` and `/blog` are marked and `/blog?tag=vue` is not. Names and values are compared with their case, as `useSearchParams()` reads them: a loader's `tag` parameter gets `react` on `/blog?Tag=react` too, since ASP.NET Core binds query names in any case, but `/blog?tag=react` is not marked there. A link with a `#`, such as `/#features`, points to a place in a page and is never marked, nor is a URL with its own scheme or host (`https://…`, `mailto:`).
- `exactQuery` compares the page's parameters too: the link is marked only when the page's query is the link's, the same parameters with the same values, in any order. A list's paging and sort links need it. On `/orders?page=2&sort=name`, the Previous link `/orders?sort=name` goes to page 1, and without `exactQuery` it would be marked as the page on screen; with it, only `/orders?page=2&sort=name` is. It takes the mark off under a parameter the link does not carry, `utm_source` too, so leave it off navigation links ([ADR 0067](../decisions/0067-a-link-can-compare-the-whole-query-to-mark-the-current-page.md)).
- An `aria-current` prop of your own wins. `aria-current={undefined}` leaves the attribute off, as an "All" filter (`/blog`) needs on `/blog?tag=react`, and `aria-current="true"` marks a link to a section ([The current section](#the-current-section)).
- It prefetches the next page on hover, focus and touch. `prefetch="none"` turns that off. A prefetched page is kept for 30 seconds, and every server action or form post drops the ones kept so far.
- To link to a place in a page, pass the `id` of an element there as `hash` in the fourth argument of `route()`, as the second link above does. The third argument is the query: pass `undefined` when the link has none. One leading `#` in `hash` is dropped and the rest is percent-encoded; with nothing left, no fragment is added. Browsers and the router decode a fragment when they look for the element, so `hash: 'über-uns'` gives `#%C3%BCber-uns` and finds `<h2 id="über-uns">`. Like any link with a `#`, such a link is never marked as the current page.
- `historyState={{ name: value }}` starts the entry the link opens with those [`useHistoryState`](#state-per-history-entry) values, such as the list a record was opened from.
- After navigating, the page scrolls to the top, or to the element the `#fragment` names, which also takes the focus. A link to another page starts the focus over at the top of the document, as a page load does ([Focus and announcements](#focus-and-announcements)). `scroll={false}` keeps the scroll position, and keeps the focus on the link while the link has it; `replace` replaces the history entry instead of adding one.
- Ctrl-, Cmd-, Shift- and Alt-clicks, other mouse buttons, a `target` other than `_self`, a `download` attribute and URLs on another origin are left to the browser, as for a plain `<a>`. `reloadDocument` makes the browser load the URL with a full page load, for a page of the app that must load in full or a page on another site. For a file or another endpoint of the app, see the next bullet.
- An endpoint of the app, such as a feed or a file, is not a page, and `href` refuses the `string` that the generated `endpointUrl()` returns for it. Link it with a plain `<a>` under the base path: `<a href={useHref(endpointUrl('GET /feed.xml'))}>` ([Endpoint URLs](data-loading.md#endpoint-urls)).
- A `ref` gets the `<a>` element, as on a plain `<a>`, to focus the link or scroll it into view. `<Form>`, `<SubmitButton>` and `<Image>` take a `ref` in the same way, for the `<form>`, `<button>` and `<img>` they render.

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

A selector on `[aria-current]` styles both values. `usePathname()` works as well (`pathname.startsWith('/docs/')`), but the segments count `/docs/` as `/docs`, as `<Link>` does. In the section's own layout, `useSelectedLayoutSegment()` is `null` on the section's page and names the segment below it on the others ([Reading the URL](#reading-the-url)).

### Back and forward

The router remembers the last 50 pages it showed, one per history entry, and shows them again on back and forward without asking the server, restoring the scroll position. An action or form post that sets or deletes a cookie, such as signing in or out, makes it forget them, so those pages are loaded from the server again ([Signing in and out](actions-and-forms.md#signing-in-and-out)). When such a page does not come, the router steps back to the entry of the page on screen, which stays ([When a navigation fails](#when-a-navigation-fails)).

A fragment link to the same page (`#comments`) changes the history entry, scrolls to the element and focuses it, without a request. When it adds an entry, Back scrolls to where the page was, also for a link followed while the page was still hydrating.

### State per history entry

`useHistoryState(name, initial)` is `useState` with the value kept in the history entry: Back, Forward and a reload bring back the value the entry had. A list keeps what the reader ticked, and a record knows which list opened it:

```tsx
// app/orders/page.tsx: the ticks belong to this visit of the list, and come back with it.
const [ticked, setTicked] = useHistoryState<string[]>('ticked', []);
// Each row's link carries the list's address, with its filters, into the record's entry.
const pathname = usePathname();
const query = useSearchParams().toString();
const here = query ? `${pathname}?${query}` : pathname;

<Link href={route('/orders/[id]', { id: order.id })} historyState={{ list: here }}>
  {order.number}
</Link>;
```

```tsx
// app/orders/[id]/page.tsx: the way back, still there after a reload. The schema checks what the entry holds.
import { Href } from '../../../generated/netjes.ts';

const listHref = Href.nullable();

const [list] = useHistoryState('list', null, listHref);
<Link href={list ?? '/orders'}>Back to the orders</Link>;
```

- **Each entry has its own values.** A new entry starts from `initial`, or from what the navigation that opened it carried: `historyState` on `<Link>`, `router.push(href, { historyState })` and `router.replace(href, { historyState })`. Two visits to one list are two entries, and a record opened from its URL has no list in its entry.
- **A page that stays keeps them.** A navigation that keeps the page on screen, such as another query (a filter, a tab, `?page=2`), a fragment (a link to it, or a plain `<a href="#…">` the browser follows itself), `router.refresh()` or a form post that stays, gives the entry it adds or replaces the values the page has, as the page keeps its React state; what it carries is set on top. A navigation to another page starts over, layouts included. Back to an earlier entry gives that entry's values, as they were when it was left.
- **Server rendering.** The value is `initial` on the server and in the render that hydrates the page, so the HTML and the first render match. The router shows the entry's values in the same commit, before the browser paints. A value that changes what the server rendered, such as a link's `href`, is in the HTML as `initial`.
- **Small values.** The browser copies values with `structuredClone`, so keep to ids, names, numbers and arrays or objects of them: a function or an element cannot be copied, and the setter or the navigation throws, and a class instance comes back as a plain object. Browsers limit the size of an entry's state, so keep rows and pages of data in their loader. The router copies what a navigation carries when it starts, so changing the object afterwards changes nothing.
- **One set of names per entry.** The page, its layouts and the components of a page package share the entry's names: a page package prefixes its own (`'help:query'`).
- **A schema** (the third argument, at module level) parses what the entry holds, and a value it rejects gives `initial`: after a deploy, a reload brings back what the older build put there.
- **A setter follows its page, as `useState`'s does.** It writes into the entry on screen, and keeps working, as the same function, through a navigation that keeps the page and its values: after `router.refresh()`, another query or a server action that refreshes the page, a setter from before it still sets the value, so a list clears its ticks once the action on them is done:

  ```tsx
  await deleteTicked(ticked); // a server action that revalidates: the page is loaded again before it resolves
  setTicked([]);
  ```

  Once its page has left, or Back or Forward has gone to another entry (also while Back loads the page before it), a setter changes nothing: a page that sets a value as it unmounts writes nothing into the next page's entry. Nor does it while the router steps back to the page's entry, after a guard held Back or Forward or when the page Back went to did not come: the browser is on the other entry until then.
- **Other keys stay.** The router keeps its entry key, the entry's place in the tab's history ([Holding a navigation](#holding-a-navigation)) and these values under keys of its own in `history.state`, and keeps what an app or a library put there when it replaces the entry. A navigation that loads a document (another origin, `reloadDocument`, a new build) carries no values.

### Refreshing a page Back shows

Back and Forward show a page as the router remembered it when the reader left it. When something on the next page changed what that page shows, such as a record's state on a list, reload it with `useHistoryRestore(callback)`, which calls back each time the page on screen was shown from memory.

```tsx
import { useHistoryRestore, useRouter } from 'netjes';

const router = useRouter();
useHistoryRestore(() => void router.refresh());
```

It also calls back when the browser shows the whole document again from its back-forward cache, after the reader went to another site and came back. A page the router loads from the server does not call it (a link, a refresh, Back to an entry the router does not remember, such as one from before a reload), and neither does Back over a fragment link, where the page stays as it was. `router.refresh()` keeps the entry, its values and the scroll position. TaskBoard's board refreshes itself this way, and its task page goes back to the board as it was filtered ([`e2e/history.spec.ts`](../../examples/TaskBoard/e2e/history.spec.ts)).

### Holding a navigation

A form with unsaved changes loses them when the reader leaves its page. `useNavigationGuard({ when, onAttempt })` holds every client navigation while `when` is true and calls `onAttempt` first. The navigation waits until the attempt's `proceed()` lets it go on or its `stay()` keeps the page. The page draws the question itself:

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

- **What it holds.** Links, `<Form method="get">`, `router.push`, `router.replace`, `router.back`, `router.forward`, and the browser's Back and Forward, a page package's links and router included. The attempt says where the navigation goes, `to` (the path, query and fragment, without the base path, as `usePathname()` reads them), and how, `type`: `'push'`, `'replace'`, `'back'` or `'forward'`. `onAttempt` can let some go at once: `if (new URL(attempt.to, location.href).pathname === pathname) attempt.proceed()` lets a tab or a page of a list through, which keep the page on screen.
- **Back and Forward.** The browser moves to the other entry before a page hears of it, so the router puts the entry back, then asks: it keeps each entry's place in the tab's history in `history.state`, takes the same number of steps back, and calls `onAttempt` once the browser is on the page's entry again. The address bar shows the other URL for a moment. `proceed()` goes to the entry the browser went to, several steps at once after a long press on Back, and `stay()` leaves the reader where they were. A fragment the browser moves to itself, from a plain `<a href="#…">` (Markdown content, a skip link) or the address bar, gets its place too. An entry an app or a library adds or replaces itself, with `history.pushState`, `history.replaceState` or `location.replace`, has no place the router knows: a step to it is let through rather than guessed, and so are the steps from the entries pushed after it, while a step over it can be counted wrong. Navigate with the router instead.
- **Reloading and closing the tab.** While it holds, the guard sets `beforeunload`, so the browser asks its own question before the document unloads: a reload, closing the tab, typing an address, a link to another site, a `reloadDocument` link and `router.push` to another origin. Browsers word that question themselves and ask only after the reader has interacted with the page. A navigation the guards let go on that the router then loads in full, such as a page from a new build after a deploy, is not asked about twice. The listener is there only while a guard holds, since such a listener has kept pages out of some browsers' back-forward cache.
- **What it does not hold.** A link to a fragment of the page on screen, and Back or Forward over one, keep the page. A form post, a server action and `router.refresh()` are not held, and neither is the page they lead to when the server answers with a redirect to another page of the app: the router shows it without asking. That is what the form's own save wants, and the router cannot tell it from any other action on the page, such as a sign-out button, or from a refresh the server redirects: to the sign-in page once the session has expired (`Page.RedirectToSignIn`), which can happen to the refresh after another tab signed in or out, or to one that `useHistoryRestore` starts. A redirect to another origin, or to a URL no page answers, loads a document, and the browser asks. A form whose changes must outlast such a redirect keeps a draft of them, in `sessionStorage` for instance.
- **It never traps the reader.** `proceed()` works whenever it is called, also once `when` is false: a "Save and leave" saves first, which ends the hold, then calls `proceed()`. A navigation that comes while the question is open takes the place of the one waiting, whose answers then do nothing: a second Back is asked about in its place, and a link followed once a save has ended the hold goes at once, so a late `proceed()` does not take the reader away from where they went. What loads or unloads the document only ever gets the browser's question.
- **Several guards.** A form and an upload on one page can each hold. Each is asked in turn, the one that started to hold last first; `proceed()` passes the navigation to the next, and the first `stay()` ends it. `onAttempt` is the latest render's.

TaskBoard's task form holds while a field differs from the task as stored, and asks "Leave without saving?" ([`components/task-page.tsx`](../../examples/TaskBoard/components/task-page.tsx), [`e2e/guard.spec.ts`](../../examples/TaskBoard/e2e/guard.spec.ts)). See [ADR 0070](../decisions/0070-a-page-can-hold-a-navigation-and-ask-back-and-forward-included.md).

### Focus and announcements

A page load tells a screen reader which page has opened, and starts the keyboard focus over at the top of the document. A client navigation swaps the page without doing either, so the router does both ([ADR 0033](../decisions/0033-client-navigations-announce-the-page-and-start-the-focus-over.md)).

After a navigation to another path or query, a live region that the router renders after the app's content (`aria-live="polite"`, visually hidden) gets the new page's name: its `document.title`, or else the text of its first `h1`, or else its path. The region speaks only when that name differs from the previous page's, so give each page a title of its own, with `metadata` or with `PageMetadata` from C# ([Titles](metadata.md#titles)): two pages with one title sound like one page. A refresh, a form post that stays on its page and a link to a fragment of the page on screen are not announced. Nor is a page that an intercepting route shows in a modal: the page under it keeps its title, so the modal names itself, as a dialog with a label does. The region renders in the browser only, once the page has hydrated, so the server's HTML does not contain it. It has no role, so a test that looks for a `status` or an `alert` does not find it; an end-to-end test reads it as `page.locator('[data-netjes-route-announcer]')`.

Once it has scrolled, the router moves the focus by the first of these rules that applies:

1. When the router scrolls to a `#fragment`, as after a link, `router.push` or `router.replace` to a URL with one, the element it names takes the focus, on the page on screen or on the page the navigation opens. An element that takes no focus of its own, such as a heading or `main`, gets `tabindex="-1"` until it loses the focus again.
2. On the same page, the focus stays where it is: after a navigation that changes only the query, `router.refresh()`, a form post that stays on its page, and a modal that an intercepting route opens over the page, or that Back closes.
3. When the focus moved while the navigation ran, it stays where it went: on the new page's `autoFocus` element, or wherever the user or the app's code put it, such as a menu that gives the focus back to its button as it closes. The `onClick` of the `<Link>` that was followed and the `onSubmit` of the `<Form>` that was submitted count as code that runs during the navigation.
4. When the element that had the focus as the navigation started still has it, it keeps it if the navigation keeps the scroll position, or if the element is a field the user types into (a text field, a `select`, editable content), such as a search box in a layout that navigates as the user types. A link with `scroll={false}` keeps the scroll position, and so does `router.refresh()`, also when the server redirects it to another page.
5. Otherwise the focus starts over at the top of the document, as after a page load: the next Tab goes to the first element that takes the focus. The router focuses `body` for this, giving it `tabindex="-1"` for that moment only, and leaves a `tabindex` of the app's own on `body` as it was.

No focus call scrolls, so the scroll position the router set stays, the one Back and Forward restore included. Back and Forward restore the scroll position the router saved for the entry instead of scrolling to a fragment, so rule 1 does not apply to them: the element a `#fragment` names does not take the focus. Rules 2 to 5 apply as after a link: after Back to another page, the next Tab starts from the top of that page, not from the link the user followed from it. A page that wants the focus somewhere else, on its heading say, moves it there in an effect: the page's `useEffect` runs after the router has moved the focus, and the router leaves the focus where the page's layout effects put it (rule 3).

These rules have the following consequences:

- **Skip links.** After each navigation to another page, Tab goes through everything above the page again, such as the header and its navigation, unless the root layout starts with a skip link, as the layout of a new app does:

  ```tsx
  <Link href="#content" prefetch="none" className="sr-only focus:not-sr-only">
    Skip to content
  </Link>
  {/* the header and its navigation */}
  <main id="content">{children}</main>
  ```

  It links a place on the page on screen, which needs no prefetch. Following it focuses `main` (rule 1), so the next Tab goes into the page's content, as it does without JavaScript.
- **Menus.** A menu or a drawer that closes as one of its links is followed can give the focus back to its button, in the link's `onClick` or as the menu closes, and the router leaves it there (rule 3). A handler that navigates with `router.push` gives the focus back after that call: the router notes where the focus is as the call starts the navigation. If the menu closes later, in an effect that runs after the navigation, give the focus back to its button only while the focus is still inside the menu: by then the router has moved the focus, and the button would take it from the top of the new page.
- **Modals.** When a modal that an intercepting route shows closes, give the focus back to the link that opened it, as a dialog does. The router leaves the focus alone when the modal opens and when it closes, since the page under it stays (rule 2).
- **Tabs and pagination.** A link that changes only the query, such as `?page=2`, keeps the focus, since the page stays. A link that changes the path replaces the page, and a tab or pagination link inside the page goes with it, so the focus starts over at the top, even with `scroll={false}`. Tabs in a layout stay mounted, and with `scroll={false}` they keep the focus (rule 4).
- **End-to-end tests.** After a navigation to another page the focus is on `body`, so a test that types right after one focuses its field first, as `locator.fill()` does. A test that reads the text of a whole container, such as `body`, also gets the region's text: read the element you mean instead.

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

`refresh()` loads the page on screen from the server in place: every loader runs again, layout loaders included, in the same history entry, with the URL's fragment, without scrolling. A refresh that fails keeps the page as it is and does not reject: `useNavigation()` reports it ([When a navigation fails](#when-a-navigation-fails)). `push`, `replace` and `refresh` return promises that resolve once the router has handed the new page to React, or once the navigation has ended another way: another navigation took its place, the browser loads the URL with a full page load, or the router refused the URL. When a promise resolves, the old page can still be on screen: React shows the new one when it commits it, and inside a transition of the app's own, such as a form action, only once that transition has ended ([ADR 0034](../decisions/0034-navigation-promises-resolve-when-react-has-the-page.md)). Code that needs the new page runs in an effect of that page, or in an effect that depends on `usePathname()` and `useSearchParams()`; a link to a fragment moves the focus to its element without any code.

### Navigation state

`useNavigation()` reports what the router is doing, for a progress bar or a disabled button:

```tsx
import { useNavigation } from 'netjes';

export function ProgressBar() {
  const navigation = useNavigation();
  return <div aria-hidden="true" data-state={navigation.state} className="progress" />;
}
```

`state` is `'idle'`, `'loading'` (a navigation) or `'submitting'` (a form post), and while it is not idle, `location` is the path and query on their way. After a navigation, a refresh or a form post that ended without a page, `state` is `'idle'` with an `error` until the next one starts ([When a navigation fails](#when-a-navigation-fails)).

### When a navigation fails

A link, a GET form, `router.push` or `replace`, Back or Forward, `router.refresh()` and a form post can end without a page: the server could not be reached while the browser is online, or it answered with a server error that is no Netjes page, such as a proxy's 502 while the app restarts. The router keeps the page on screen, with its state and what was typed, and `useNavigation()` reports the failure:

```ts
type NavigationError = {
  kind: 'navigate' | 'refresh' | 'submit';
  status: number | null; // null: no answer came
  location: string; // the path and query it went to, without the base path
};
```

- **What failed.** `kind` is `'navigate'` for a link, a GET form, `push`, `replace`, Back and Forward, `'refresh'` for `router.refresh()`, the one a server action asks for included, and `'submit'` for a form post. A form post the server answered with a redirect went through, so when the page the redirect leads to fails, `kind` is `'navigate'` and `location` is that page's, and the form has nothing to send again. `status` is the status of the server's answer, or `null` when none came. It holds no exception: the browser console has the details.
- **How long.** The error stays until the next navigation, refresh or form post starts, the one that tries again included. A Back or Forward that shows a page from memory, and a link to a fragment of the page, clear it too.
- **`refresh()` does not reject.** Its promise resolves once the refresh has ended, failed or not, so code after `await router.refresh()` reads the outcome from `useNavigation()` in its next render, not from a `catch`.
- **Back and Forward.** The browser has moved to the entry the reader chose before the router knows the page did not come, so the router steps back to the entry of the page on screen, and the address bar shows that page's URL again. A step to or from an entry an app or a library added itself (`history.pushState`), whose place the router does not know, loads the URL as a document instead.
- **What still loads a document.** When the browser says it is offline (`navigator.onLine` is false), the router loads the URL as a document, as it did before, so the browser's own offline page shows, or a service worker's. So does an answer that is no Netjes page and no server error (see the next section), and a URL that redirects somewhere `fetch` cannot follow, such as an identity provider's sign-in page on another origin: that fails as a lost connection does, so before it keeps the page the router asks once more without following redirects, and a redirect it finds there is left to the browser.
- **Prefetched pages.** A prefetch that failed is not used: following the link asks the server again.

Render the failure in the app's shell. TaskBoard's app layout renders this above every page (`components/navigation-failed.tsx`):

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
      <p>{error.status === null ? 'No answer came. Check your connection.' : `The server answered ${error.status}.`}</p>
      {error.kind === 'refresh' && (
        <button type="button" onClick={() => void router.refresh()}>
          Try again
        </button>
      )}
    </div>
  );
}
```

A screen that refreshes itself on a timer reads `error?.kind === 'refresh'` to say that it is paused, and its next refresh that succeeds clears it. While the browser is offline a refresh still loads the page as a document, so such a screen skips its refresh while `navigator.onLine` is false and starts again on the `online` event. A component test renders the failure with `createTestApp({ navigation: { state: 'idle', error } })` ([Testing](testing.md)).

### When the router hands over to the browser

The router loads the URL as a document, with a full page load, when the server's answer is not a Netjes page and no server error (a file, a page of another framework, a proxy's 404), when the page comes from another build of the app (after a deploy) or names a page this build does not have, and when a navigation fails while the browser is offline ([When a navigation fails](#when-a-navigation-fails)). A redirect to another site, from a loader or an action, is a full page load too. The router only ever loads pages from the document's own origin, and never navigates to a URL that is not http or https.

A redirect from a loader, a page action or a server action to a URL of the app that no page answers loads that URL as a document, once: a signed file URL, another endpoint of the app, a minimal API that renders a page with `Page.Render`, or a URL that matches nothing. The router asks for the URL it was sent to with the `X-Netjes-Redirected` header, and there the server answers `{ "kind": "document" }` without running the endpoint, so a download starts once and a link that counts its uses is used once. Whatever the URL then answers is the browser's: a file is saved, and a redirect back to a page of the app loads that page, where the router starts again. A form whose page action redirects to a file needs no `reloadDocument` ([A post that redirects to a file](actions-and-forms.md#a-post-that-redirects-to-a-file)). A link to such a URL is no redirect: link files and endpoints with a plain `<a>` ([Links](#links)).

A navigation also fails when a module of the next page does not load: the request for its chunk was dropped, or a deploy removed the chunk. The browser then loads that page in full. On the first page of a document, a module that fails to load is tried once more, half a second later. If it fails again, the page stays as the server rendered it, without the client router, and the browser console names the module. Its links and forms work as plain HTML, so the next page the visitor opens is a full page load, and that document starts the router again. The [client-rendered fallback](rendering-and-streaming.md#when-no-sidecar-is-ready) has no page HTML to fall back on, so it stays blank.

### Forms that navigate

A `<Form method="get">` builds a query string from its fields and navigates to it, so filters live in the URL, work without JavaScript and can be shared. TaskBoard's board filters its tasks this way:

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

The [React API](../reference/react-api.md#navigation) has their signatures. Visitors type URLs, so parse what you read with a schema. `useSearchParams(schema)` gets each value as a string, or an array of strings when a key repeats, and drops the values the schema rejects so its defaults and optional fields apply, rather than failing the page. `useParams(schema)` throws to the error page when a value is rejected, so constrain route values in C# (a loader returning `Page.NotFound()`) instead. Define schemas at module level: a new schema object on every render parses again. On a page that `netjes export` wrote, `useSearchParams()` sees no query string, whatever the address bar shows; [static export](static-export.md#in-the-browser) says what to read there instead.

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

`useSelectedLayoutSegment(s)` count from the layout's own folder, leave route groups out (they are not in the URL) and decode each segment. A layout uses them for tabs:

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

Write links, form actions, redirects and router calls as if the app were at the root (`route()` builds paths that way): `<Link>`, `<Form>`, `useRouter()`, `Page.Redirect` and `ServerAction.Redirect` add the base path, except to paths that already start with it. `usePathname()` and `useNavigation()` locations leave it out. For a URL in your own markup, such as a plain `<a href>` or a `<link rel="icon">`, use `useHref(path)` or prefix `useBasePath()`, and for a `fetch` of one of the app's endpoints, `useHref(endpointUrl(...))` ([Endpoint URLs](data-loading.md#endpoint-urls)); for a submit button's `formAction`, use `<SubmitButton formAction>`, which works without JavaScript too. `<Image>` puts its `public/` paths under the base path itself.

## Locales

Locale routing puts the pages under a `[lang]` folder (`app/[lang]/page.tsx`, `app/[lang]/about/page.tsx`) and lets the URL decide the request culture:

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

- Loaders run with `CultureInfo.CurrentCulture` and `CurrentUICulture` set from the URL, so formatting and `IStringLocalizer<T>` follow it. The document's `<html lang>` follows the locale too, after a client navigation as well, unless a loader's `PageMetadata.Lang` names another ([The `lang` attribute](metadata.md#the-lang-attribute)).
- An unsupported locale renders the not-found page in the default culture. Any other endpoint whose route has the locale parameter answers a bare 404 for one, so give a parameter that is not a locale another name.
- A supported locale in another case (`/EN/about`) reaches loaders and `params.lang` as configured (`en`).
- Only the URL decides. Pages outside `[lang]` get the default culture, not one from a cookie or `Accept-Language`, so an output-cached page cannot serve one visitor's language to everyone. Parent-culture fallback is off: list `nl-BE` as well as `nl` if both should match a request culture provider you add yourself. `MapLocaleRedirect` still sends an `nl-BE` browser to `/nl`.
- `NetjesLocalizationOptions.RouteParameter` names another parameter than `lang`.

### The locale redirect

`MapLocaleRedirect` sends a visitor to their locale where the URL names none. The visitor's locale is the culture in the cookie `LocaleCookie` names, when you set one and it holds a supported culture's name (in any case; nothing else in it counts), then the best supported match for the browser's `Accept-Language` (a supported `nl-BE` for `nl-BE`, else `nl`), then the default. It answers:

- `/`, with a 307 to `/nl`, query string kept;
- every other `GET` or `HEAD` without a locale that a localized page answers once the locale is in front, with a 307 there: `/about?tab=team` goes to `/nl/about?tab=team`, under the base path too. A client navigation gets a redirect payload, which the router follows.

It leaves alone the app's own endpoints (`/api/...`), pages outside `[lang]`, posts and other methods, a path with a file extension, anything below `/_netjes/`, a URL no localized page answers, its route constraints included (it keeps its 404: `/docs` beside `app/[lang]/docs/[...rest]/page.tsx`, whose catch-all needs a segment) and a URL that names a locale, supported or not (`/NL/about` renders in `nl`, `/xx/about` stays a 404). Its answers vary on `Accept-Language`, and on `Cookie` with a locale cookie. A location that could lead off the site, from a path such as `//evil.example`, is never sent. Without `MapLocaleRedirect`, a URL without a locale is a 404 as before.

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

- `/about` renders `app/[lang]/about/page.tsx` in the default culture: `useLocale()`, `params.lang`, the loaders and `<html lang>` say `en`. It runs the page's own endpoints, so its `MapPageLoader` loader, its `MapPageAction` action, their authorization and every other convention (`CachePage`, `MapPages()`'s, a layout loader's) apply as at `/en/about`. `usePathname()`, the payload's URL, `Request.Path` in a loader or an action and the URL a sign-in redirect comes back to say `/about`.
- `/en/about` and `/EN/about`, as a visitor sends them, answer a permanent redirect to `/about` (a client navigation gets a redirect payload), so each page has one URL. The prefix stays where the URL without it would lead elsewhere: `/en/nl`, the default locale's page for the slug `nl`, is not redirected to `/nl`, the Dutch home, `/en/api/ping` is not redirected to an endpoint of the app's at `/api/ping`, and `/en/_netjes/...`, in any case, is not redirected below Netjes's own `/_netjes/`. Write the default locale's links without the locale, since a link with it costs a redirect, except to those pages, which keep it (`/en/nl`): the URL without it is another page. The generated file lists each localized page's URL without the locale too, so `route('/about')` builds it and `isHref('/about')` takes it.
- The locale parameter takes only supported cultures: with `app/[lang]/page.tsx` and `app/[lang]/[slug]/page.tsx`, `/` is the default home, `/nl` the Dutch home, `/pricing` the slug page in the default culture and `/nl/pricing` the slug page in Dutch.
- A page outside `[lang]` at a localized page's URL without the locale (`app/about/page.tsx` beside `app/[lang]/about/page.tsx`, `app/page.tsx` beside `app/[lang]/page.tsx`, or a page package's page mounted below `/[lang]`) stops startup with a `RouteConflictException`, naming both files.
- A page package mounted below the locale (`/[lang]/help`) is at `/help` for the default locale; its links go below that.
- With `MapLocaleRedirect`, a `GET` or `HEAD` without a locale from a visitor whose locale is another culture gets a 307 to that culture's URL (`/about` to `/nl/about`) where routing gives that URL to the same page; any other visitor, a crawler without `Accept-Language` included, gets the default locale's page, and so does that visitor where that culture's URL is another page's or an endpoint of the app's (`app.MapGet("/nl/reports", ...)` beside `app/[lang]/reports/page.tsx`). Both answers vary on `Accept-Language` (and `Cookie`). `MapLocaleRedirect` maps nothing at `/` in this mode, since `/` is the default home, so it ties with no `app/page.tsx`. Without `MapLocaleRedirect`, `/about` always renders the default locale, and its answer does not vary on `Accept-Language` or `Cookie`.

The decision, with the visitor's locale and the redirect from the prefixed URL: [ADR 0074](../decisions/0074-paths-without-a-locale-redirect-to-the-visitors-locale-and-the-default-locale-can-go-without-a-prefix.md).

### Alternate locale URLs

A successful localized page includes one `hreflang` link for each supported culture whose URL routes to the same page pattern, using the page's route values and dropping the query string. With a prefixed default locale, `x-default` points at the URL without the prefix where `MapLocaleRedirect` can redirect it. With an unprefixed default locale, `x-default` points at the default culture's unprefixed page where that URL is available. Set `Netjes:SiteUrl` or a [metadata base](metadata.md#the-metadata-base) for absolute URLs.

An explicit `alternates.languages` in metadata replaces the generated list. Set it to `{}` to suppress the tags for a page. Set `NetjesLocalizationOptions.Alternates = false` to turn off generation for every page and the [sitemap](metadata.md#sitemap-and-robots).

The alternates, the sitemap and the export follow the prefix mode: [ADR 0079](../decisions/0079-locale-alternates-sitemaps-and-exports-follow-the-prefix-mode.md).

### A language switcher

`useAlternateLocales()` returns the current page's alternates and follows client navigations. Each `href` is relative to the app root and follows the prefix mode. Leave out `x-default` when listing languages. With the locale redirect, write the visitor's choice into the cookie that `LocaleCookie` names, so the redirect follows it on the next visit.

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

Netjes reads the cookie; a server action can set it too. The hook uses the generated URLs even when metadata supplies its own language links.

To send translated strings to the client, use shared props ([Internationalized routing](redirects-rewrites-headers.md#internationalized-routing)).

## Endpoints next to pages

The app's own endpoints share URLs with its pages: an API under `/api`, a file such as `/robots.txt`, or a Markdown copy of each docs page at `/docs/routing.md` next to `app/docs/[...path]/page.tsx`. For a request, ASP.NET Core takes the endpoints whose routes match the URL and ranks them:

1. By order, lowest first. Pages, page actions and the endpoints an app maps with `MapGet`, `MapPost` and the like have order 0; `.WithOrder(-1)` puts an endpoint ahead of them.
2. By route precedence, segment by segment from the first: a literal (`search.json`) ranks first, then a parameter with a constraint (`{id:int}`), a parameter without one, a catch-all with a constraint and, last, a catch-all without one. A page's `[slug]` is a parameter without a constraint, `[...slug]` a catch-all with one (`minlength(1)`), and `[[...slug]]` a catch-all without one.
3. By HTTP methods, then hosts, then accepted content types: an endpoint that names its HTTP methods ranks ahead of one that names none, then one that requires a host (`RequireHost`) ahead of one that does not, and then one that lists the content types it accepts (because it binds a form or a JSON body) ahead of one that takes every content type. Pages answer GET and HEAD, and a page action POST.

The first endpoint in that order whose route constraints, host, method and content type fit the request answers it. When two endpoints rank first together and both fit, ASP.NET Core cannot choose: it throws an `AmbiguousMatchException`, and the request answers 500. Netjes warns at startup about an endpoint that ties with a page or a page action ([An endpoint that ties with a page](#an-endpoint-that-ties-with-a-page)).

`MapPages()` also adds a fallback, last in that order, that answers `GET` and `HEAD` with the not-found page for every URL without a file extension that no other endpoint takes. An `app.MapFallback(handler)` of the app's own takes the same URLs but names no HTTP method, so it ranks after Netjes's fallback: it gets the requests with other methods, such as a `POST`, and never a `GET` or a `HEAD`. To change what an unknown URL shows, write `app/not-found.tsx`.

A file next to a catch-all page is the common case. Its route, a literal and then a catch-all with a constraint, ranks the same as the page's `[...path]`, so give it `.WithOrder(-1)`:

```csharp
// app/docs/[...path]/page.tsx renders /docs/routing; this endpoint answers /docs/routing.md.
app.MapMethods("/docs/{**path:regex(\\.md$)}", [HttpMethods.Get, HttpMethods.Head],
        (string path, DocsStore docs) => docs.Markdown(path[..^".md".Length]) is { } markdown
            ? Results.Text(markdown, "text/markdown; charset=utf-8")
            : Results.NotFound())
    .WithOrder(-1);
```

The endpoint then answers every URL its constraint allows, and the page every other URL below `/docs/`. `MapMethods` with GET and HEAD answers both, as a page does; with `MapGet` alone, the page would get the HEAD requests for the file.

A `<Link>` to such a URL still works, but the router first asks the server for a page, gets the file, and then has the browser load the URL in full: one request more. Link it with a plain `<a>` instead, its URL built by the generated `endpointUrl()` from the endpoint's method and route and put under the base path by `useHref`:

```tsx
<a href={useHref(endpointUrl('GET /docs/{**path:regex(\\.md$)}', { path: 'routing.md' }))}>Markdown</a>
```

`{**path}` keeps the slashes of its value, so `{ path: 'guides/caching.md' }` gives `/docs/guides/caching.md` ([Endpoint URLs](data-loading.md#endpoint-urls)). A plain `<a href="/docs/routing.md">` misses the base path when the app has one ([Base path](#base-path)).

In Next.js, a route handler cannot share a folder with a page, so a Markdown URL below `app/docs/[...path]` takes a rewrite in `next.config.js` to a route handler at another path. Here the endpoint's order does it.

Such an endpoint is not a page to the output cache either: it gets no `Cache-Control` from Netjes, and `RevalidatePath` does not evict it ([Endpoints that are not pages](caching.md#endpoints-that-are-not-pages)).

### HEAD requests

Pages answer a `HEAD` as they answer a `GET`, but without the body, and so do the `GET` endpoints Netjes maps: `/sitemap.xml` and `/robots.txt` (`MapSitemap` and `MapRobotsTxt`), the image endpoint `/_netjes/image`, and the locale redirect at `/` (`MapLocaleRedirect`). Files in `public/` (the client build in production) answer `HEAD` too. The exception is `/_netjes/antiforgery`, which answers `GET` only: it is there to send the client router a token in its body, which a `HEAD` would not get, and the router asks for it with `GET`. A `HEAD` there gets the not-found page.

An endpoint you map with `MapGet` answers `GET` only, as in any ASP.NET Core app. A `HEAD` to its URL goes to whatever else matches the URL and takes `HEAD`:

- a dynamic page whose pattern matches it, such as `app/[slug]/page.tsx` for `/feed`. The page answers as it answers a `GET` of that URL: 200 with its HTML, or its not-found page when its loader returns `Page.NotFound()`, or when the page is in a `[lang]` folder and that segment of the URL is not a supported locale;
- otherwise, for a path without a file extension, the fallback that `MapPages()` adds, which answers with the not-found page (404, HTML);
- otherwise nothing, and the answer is a 404 without a body.

A `POST` to that URL gets 405 with `Allow: GET, HEAD`, although the endpoint does not answer `HEAD`: `Allow` also lists the methods of the not-found fallback, which takes `GET` and `HEAD`. For the same reason, a request with a method that no endpoint for its URL takes gets 405 rather than 404, with `GET` and `HEAD` in `Allow`, whatever the URL: a `POST` to `/nothing/here` does, and so does one to a path with a file extension, such as `/other/z.txt`, which the fallback never answers.

To answer `HEAD` from an endpoint of your own, such as a feed that crawlers and link checkers ask for, map it for both methods:

```csharp
app.MapMethods("/feed.xml", [HttpMethods.Get, HttpMethods.Head], (FeedStore feed) =>
    Results.Text(feed.ToXml(), "application/rss+xml"));
```

The handler runs for both, and the server sends the answer to a `HEAD` without its body. A [JSON endpoint](data-loading.md#json-endpoints) mapped this way keeps one key in the generated `api` map, `GET` and its route (`api['GET /api/status']`), and gets none for `HEAD`. `endpointUrl()` takes the same `GET` key, for that endpoint and for one that does not answer JSON ([Endpoint URLs](data-loading.md#endpoint-urls)). Next.js answers `HEAD` for every route handler that exports `GET`; Netjes leaves the app's own endpoints to ASP.NET Core, as it leaves their routing ([ADR 0002](../decisions/0002-server-owns-routing.md)).

Because Netjes's own endpoints answer `HEAD` themselves, a `HEAD` for `/sitemap.xml` or `/robots.txt` in a localized app reaches the sitemap or `robots.txt`. If they answered `GET` only, `app/[lang]/page.tsx` would take `sitemap.xml` for a locale it does not support and answer with the not-found page.

## Route warnings

Some mistakes in routes and actions fail without an error, or only when a request meets them, so Netjes checks for them once the app has started, in every mode, and logs a warning for each one it finds under the category `Netjes.Routing.RouteDiagnostics`. `netjes routes` prints the same warnings after the route table. They never stop the app or fail a command. The check names only what is likely wrong, not every near name, overlap or positional record ([ADR 0015](../decisions/0015-route-warnings-name-what-is-likely-wrong.md) for the loader and overlap checks, [ADR 0029](../decisions/0029-an-endpoint-that-ties-with-a-page-is-a-route-warning.md) for endpoints that tie with pages, [ADR 0017](../decisions/0017-a-form-input-without-fields-is-empty-not-null.md) for form inputs, [ADR 0049](../decisions/0049-page-packages-are-mounted-into-the-route-table.md) for page packages).

### A loader parameter that reads the query string instead of a route value

Loaders bind like minimal APIs: a string or `TryParse` parameter with no binding attribute takes the route value of the same name, in any case, and otherwise the query string. That means `(string id)` on `/blog/[slug]` gets `?id=`, never the slug, and `(string[] slug)` on `/docs/[...slug]` gets `?slug=`, because a route value binds only to a single value (a catch-all's value is its segments joined by `/`).

```csharp
// Warns: 'id' binds from the query string and route parameter 'slug' is bound by nothing.
app.MapPageLoader("/blog/[slug]", (string id, PostStore posts) => ...);

// Fine: the parameter is named after the route value.
app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) => ...);
```

The warning names the page or layout file, the query parameters and the route parameters nothing binds, once per loader. If a query parameter has a near name of an unbound route parameter (two edits or fewer, like `slg` for `slug`, or for an array the route parameter's own name in any case), only that one is named, in a warning of its own; the others are taken for ordinary query parameters. There is no warning when every route parameter is bound, by the loader itself or by a layout loader above it: `(string id, string? q)` on `/projects/[id]` is fine, and so is `(int? page)` on `/[locale]/blog` when the loader of `app/[locale]/layout.tsx` takes `locale`. A page package's loaders are not held to binding the values of the prefix it is mounted at: `(string? q)` on a package's page under `/[tenant]/help` gets no warning about `tenant`, which the package cannot know of, while the app's own loaders below the mount do. A page loader mapped in a route group whose prefix has a parameter (`app.MapGroup("/{tenant}").MapPageLoader("/projects", ...)`) has the group's route parameters as well: `(string tenant)` or `[FromRoute] string tenant` binds that route value, and a warning names the URL as mapped, `/{tenant}/projects`. The page then answers at `/acme/projects`, while the generated `Href` type, `route()` and `isHref` know it by its file's URL, `/projects`, so a URL segment such as a tenant belongs in the file tree instead (`app/[tenant]/projects/page.tsx`). Parameters with a binding attribute (`[FromQuery]`, `[FromRoute]`, `[FromHeader]`, `[FromServices]`, `[AsParameters]`), services, `HttpContext`, `ClaimsPrincipal`, `CancellationToken` and types that bind themselves (`BindAsync`) are never named. A parameter that reads the request body, such as a complex type with no binding attribute or a `[FromBody]` one, is not a warning either: it stops the app at startup ([Binding](data-loading.md#binding)).

A layout loader binds only the route values of its own URL. A query parameter of a layout loader that has the name of a route parameter of a page below it gets a warning of its own: `MapLayoutLoader("/projects", (string id) => ...)` above `app/projects/[id]/page.tsx` gets `?id=`, never the project's id. Read that value in the page's loader ([Layout loaders](data-loading.md#layout-loaders)).

To fix it, name the parameter after the route value (or bind it with `[FromRoute(Name = "slug")]`), or mark it `[FromQuery]` when the query string is what you mean.

### Two pages that match the same URLs

`app/[id]/page.tsx` next to `app/[...rest]/page.tsx`: `/x` goes to `[id]`, and the catch-all only gets URLs of two or more segments. The same holds for `app/docs/page.tsx` next to `app/docs/[[...slug]]/page.tsx` (`/docs` goes to the page) and for `app/en/[slug]/page.tsx` next to `app/[lang]/about/page.tsx` (`/en/about` goes to `en/[slug]`). The warning names both files, the URLs they share and the one ASP.NET Core's route precedence picks.

Pages that cannot match one URL get no warning: literals that differ, or a catch-all next to a page without that segment (`app/docs/page.tsx` and `app/docs/[...slug]/page.tsx`, since `[...slug]` needs at least one segment). Neither does a page that is another with literals in place of some parameters, such as `app/blog/new/page.tsx` next to `app/blog/[slug]/page.tsx`: the literal wins, as in Next.js. That exception holds within the app, or within one [page package](#page-packages), but not between the two: the app's `app/help/[section]/page.tsx` next to a package's `settings/page.tsx` at `/help/settings` is warned, both ways round, since a package update that adds a page would otherwise take a URL from the app without a word, or the app one from the package. An app page that replaces a package's page counts as the package's.

To fix it, rename or move one of the pages so the patterns do not overlap. For a page next to an optional catch-all, drop the page and handle the empty case in the catch-all, or make the catch-all a required `[...slug]`. Two pages of one shape, such as `app/[lang]/about/page.tsx` and `app/[slug]/about/page.tsx`, are not a warning but an error that stops the app at startup, and so are two files for one convention in one folder (`page.tsx` and `page.jsx`).

### An endpoint that ties with a page

An endpoint of the app that ranks the same as a page or a page action for some URLs makes ASP.NET Core answer those requests with 500 ([Endpoints next to pages](#endpoints-next-to-pages)). The warning names the endpoint's HTTP methods and route, the page file, or the page's action, and the URLs they share:

```text
GET /docs/{**path:regex(\.md$)} and the page app/docs/[...path]/page.tsx both match URLs like /docs/[...path] with the same order and route precedence, so ASP.NET Core cannot choose between them and answers those requests with 500 (AmbiguousMatchException). Give the endpoint .WithOrder(-1) if it should answer them, or change its route.
```

An endpoint is warned when all of these hold for it and the page or its action: an HTTP method in common; the same order and the same route precedence; the same literals, in any case; a host in common, as written, or no host required by either; and accepted content types listed by both, or by neither. So `app.MapGet("/About")` next to `app/about/page.tsx` is warned, as are `app.MapGet("/blog/{id}")` next to `app/blog/[slug]/page.tsx`, `app.MapPost("/contact", () => ...)` next to a page action of `app/contact/page.tsx` that binds no form input, and `app.MapLocaleRedirect()` next to `app/page.tsx`. Two that both list content types tie for a request without a body, which has no content type, even when they accept different ones: next to a page action that binds a form, a `MapPost` that binds JSON gets the JSON posts and the page action the form posts, but a POST without a body answers 500.

An endpoint that ranks ahead of the page or after it, or that no request reaches together with it, is not warned: a literal such as `/docs/search.json` next to `[...path]`, an endpoint with `.WithOrder(-1)`, one with other HTTP methods than the page, one that requires a host where the pages require none (or the reverse), one whose host differs from the pages' only in case, which ASP.NET Core keeps apart, and one that answers every method (`app.Map`), which ranks after the page for GET and HEAD, so the page answers those. Hosts are compared as written, so a host wildcard next to one it covers (`*.example.com` and `*.shop.example.com`), which can tie, is not warned. Some warnings name endpoints that never fail: route constraints are not compared, so `/{org:alpha}/projects` is warned next to a page loader mapped in `app.MapGroup("/{tenant:int}")`, though no URL fits both; a matcher policy of the app's own can tell an endpoint apart from a page, as API versioning can; and two endpoints that list different content types fail no request when a third endpoint for the URL takes every content type, such as the app's `MapFallback`, which then gets the posts without a body.

To fix it, give the endpoint `.WithOrder(-1)` if it should answer those URLs, or change its route. If the page should answer them, give the endpoint an order above 0, such as `.WithOrder(1)`.

### A form input that refuses a post without a checkbox

A browser leaves an unchecked checkbox out of the post it sends, and a list with nothing checked or chosen (checkboxes of one name, a `<select multiple>`). ASP.NET Core's form binding builds a positional record only from every one of its constructor's fields, so it refuses such a post with 400 before the action runs. A server action or page action that binds a `[FromForm]` positional record whose constructor takes a `bool`, a `bool?` or a list gets a warning naming the action (the page file, for a page action), the type and those fields:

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

A positional record of text fields only gets no warning, since a browser posts a text field even when it is empty, and neither does a JSON input. To fix it, give the type `init` properties, or bind the checkbox as a parameter of its own (`[FromForm] bool? stay`) ([Validation](actions-and-forms.md#validation)).

### A page package that draws its own shell, inside the app's chrome

A [page package](#page-packages) whose layout draws a whole page around its pages, with a header and navigation of its own, says so with `PagePackage.DrawsItsOwnShell`. Mounted in an app whose root layout draws the site's header and footer, its pages would show both. So when such a package is mounted and the app has an `app/layout.tsx` but no route group layout directly below it, such as `app/(site)/layout.tsx`, the warning names the root layout and the package. To fix it, keep the root layout to what every page needs and move the site's chrome into a group ([Route groups and private folders](#route-groups-and-private-folders), [The app's root layout](page-packages.md#the-apps-root-layout)). Netjes cannot see what a layout draws, so an app that has such a group gets no warning, wherever the package is mounted.

### A page package in the build that is not mounted

In production, a package listed in `netjes({ packages })` is in the client build, and its pages ship with it. When the app mounts no such package, no URL serves them, and the warning names the package: mount it with its extension, or take it out of `packages` and build again. Development and the commands read the packages from `node_modules`, not from a build, so they do not report it.

### A page package whose pages stream, under a policy without a nonce

A package whose pages stream, with `Page.Defer` or a Suspense boundary still waiting when the shell goes out, says so with `PagePackage.RequiresNonce`. When such a package is mounted and `NetjesOptions.ContentSecurityPolicy` has no `{nonce}` and refuses inline scripts, as a [hash-based policy](security.md#hash-based) does, what its pages stream is blocked, and the warning names the package and the policy. To fix it, use a policy with a nonce. A policy the app writes itself, rather than through the option, is not checked.

### Hiding the warnings

There is no option to turn the check off. For an overlap you keep on purpose, a route value only middleware reads, or an endpoint that a matcher policy of your own tells apart from a page, raise the category's log level in `appsettings.json`:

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

`netjes routes` (or `npm run routes` in an app made with `netjes new`) prints the pages as ASP.NET Core maps them: pattern, file, loader, page action, props type, output caching and authorization, then the other endpoints and the route warnings. With a page package mounted, a Package column names the package of each page and of each endpoint its mount maps, and a list of the mounted packages follows, with their versions, prefixes and overrides. `--json` prints the same as JSON. See [the netjes command](../reference/cli.md#netjes-routes).

App code and tests can read the same from the endpoints, without running the command. Every endpoint that serves a page carries `PageRouteMetadata`: its `Pattern` is the page's pattern in the report, and the report's loader is the `IsLoader` of the page's `GET` endpoint, true when `MapPageLoader` maps it. The report's output caching is true when that endpoint carries an output-cache policy, from `CachePage`, `.CacheOutput(...)` or an `[OutputCache]` attribute, while `CachedPageMetadata`, with the duration and tags, is only on the endpoints `CachePage` is put on. A base policy (`options.AddBasePolicy(...)`) applies to requests and is on no endpoint, so a page that only a base policy caches is listed as not cached. See [endpoint metadata](../reference/csharp-api.md#endpoint-metadata).

## In development and production

In development Netjes reads the page files from `app/` and reads them again when they change, so a new page answers on the next request and the browser picks up edits through Vite's hot module replacement. In production the routes come from the Vite build's manifest, so a page file that was not built does not exist. A mounted page package's pages come from `node_modules` in development, where a page added to a package that a workspace links in answers without a restart, and from the client build's record of the packages in production (`dist/client/.vite/netjes.json`).

## What is not there

- **Route handlers.** A `route.ts` file in `app/` stops the app in development and fails `vite build` (and so `netjes build` and `dotnet publish`), with a message saying what to do instead: an API is a C# minimal API endpoint, mapped next to the pages (`app.MapGet`, `app.MapPost`; [Endpoints next to pages](#endpoints-next-to-pages)). Its JSON shape reaches the client through the generated `api` schemas ([JSON endpoints](data-loading.md#json-endpoints)).
- **The pages router.** Only `app/` is routed ([ADR 0010](../decisions/0010-app-router-with-csharp-layout-loaders.md)). An app with Next.js pages router files in a `pages/` folder stops at startup, and the message says what to do with each:
  - A page moves to its `app/` name: `pages/about.tsx` to `app/about/page.tsx`, `pages/index.tsx` to `app/page.tsx`. A `.js` page moves to a `.jsx` file, since `app/` routes `.tsx` and `.jsx` only: `pages/index.js` to `app/page.jsx`.
  - `pages/404.tsx` moves to `app/not-found.tsx`, and `pages/500.tsx` and `pages/_error.tsx` to `app/error.tsx`.
  - `pages/_app.tsx` and `pages/_document.tsx` move to `app/layout.tsx`, the root layout, which wraps every page. Netjes renders `<html>`, `<head>` and `<body>` around it, so the head tags of `_document.tsx` go in [metadata](metadata.md), or in `<title>`, `<meta>` and `<link>` tags the layout renders, and `<html lang>` comes from `NetjesOptions.Lang` or a loader's `PageMetadata.Lang` ([The `lang` attribute](metadata.md#the-lang-attribute)).
  - An API route in `pages/api/` becomes a C# minimal API endpoint (`app.MapGet`, `app.MapPost`), like a route handler.

  `404`, `500`, `_error`, `_app` and `_document` count at the root of `pages/` only, as in Next.js: `pages/blog/404.tsx` is a page, `app/blog/404/page.tsx`. The check looks at `.tsx`, `.jsx` and `.js` pages and at `.ts`, `.tsx`, `.js` and `.jsx` files in `pages/api/`. It skips tests, declaration files, anything in a `_` folder, other files whose names start with `_`, and `.ts` files outside `pages/api/`, which cannot hold JSX. The message names every special file and up to five other files, and counts the rest. [`netjes info`](../reference/cli.md#netjes-info) checks the `pages/` folder in the app's root by the same rule, flagging the same files but listing up to three pages and three API routes.
- **Intercepting folders outside a slot.** An intercepting folder works only inside a `@slot` folder ([Intercepting routes](#intercepting-routes)).
- **Redirects, rewrites and headers in configuration.** These are ASP.NET Core middleware: see [Redirects, rewrites and headers](redirects-rewrites-headers.md).
