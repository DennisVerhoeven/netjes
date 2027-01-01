# Routing

ASP.NET Core does the routing. Every page file becomes an endpoint with an ordinary route template, so precedence, constraints and conventions such as `RequireAuthorization()` work as for any minimal API. The browser never matches routes.

## Files in `app/`

| File | Role |
|---|---|
| `page.tsx` | The page for its folder's URL. |
| `layout.tsx` | Wraps every page below it. Stays mounted across navigations, so its state survives. |
| `template.tsx` | Like a layout, but remounted on every navigation. |
| `loading.tsx` | Automatic client navigation feedback after 100 ms and a Suspense fallback for deferred values or lazy code. Keep it safe for every visitor. |
| `error.tsx` | Error boundary below its layout. Props `{ error, reset }` (`ErrorPageProps`). |
| `not-found.tsx` | Rendered for `Page.NotFound()` from a loader below it. The root one also renders for unknown URLs, except below a page package's mount, where the package's renders. |
| `forbidden.tsx`, `unauthorized.tsx` | Rendered for `Page.Forbidden()` and `Page.Unauthorized()`, and for empty 403 and 401 responses from authorization. Without one, the error page renders. |
| `global-error.tsx` | In `app/` only. Rendered without any layout when even the error page fails. |
| `favicon.ico`, `icon.svg` (`.png`, `.ico`, `.jpg`; `icon1.png` and on), `apple-icon.png` (and on), `manifest.webmanifest` | At the root of `app/` only. |
| `opengraph-image.*`, `twitter-image.*` | In any app route folder. Deeper routes inherit them. |

Built-in pages stand in for missing boundary files.

- **Root layout.** `app/layout.tsx` imports the global stylesheet. Netjes renders `<html>`, `<head>` and `<body>` around it, with `suppressHydrationWarning` on `<html>` and `<body>`, so the root layout returns only what goes inside `<body>`.
- **`error` props.**
  - `error.status` is the HTTP status of a server answer behind the error. It is undefined for an error thrown in the browser, so show `error.status ?? 500`.
  - Render `error.message` only when `!error.withheld`. `withheld` marks a stand-in for a message Netjes does not show. They are an exception's or a failed `Page.Defer` value's message with error details off, a server action answer with no message, and a thrown value that is neither an Error nor a string.
  - In development `error.message` can take several lines, such as a syntax error's code frame. Render it with `whitespace-pre-wrap`.
  - `reset()` renders the segment again. On an error page the server rendered, it loads the page again. On the page the router's own boundary shows, it does nothing, so offer a link there too.
- **Icon files** are served at the site root and linked from every page, with a content hash, type and sizes, under the base path. Write no `<link>` tags or `metadata.icons` for them. The same name in `public/` stops the app. In a subfolder or a page package they are ignored with a route warning.
- **Social image files.** Static files (`.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`) with an optional `.alt.txt`, or `.tsx` generators returning `ImageResponse` from `netjes/og` with an optional C# `MapMetadataImageLoader`. Explicit page or loader metadata wins. A deeper folder can replace either kind. Keep these files public even if the page requires sign-in.

## Folders

| Folder | URL |
|---|---|
| `blog/[slug]` | `/blog/{slug}`: one segment |
| `docs/[...path]` | `/docs/a/b`: one or more segments. The loader gets them joined by `/` |
| `docs/[[...path]]` | `/docs` and anything below it |
| `(group)` | No URL segment. Groups pages under a shared layout (`app/(marketing)/layout.tsx`) |
| `_private` | Not routed. Holds components that live next to the pages |
| `@slot` + `default.tsx` | A parallel route. The layout gets the slot as a prop |
| `@modal/(.)photo/[id]` | An intercepting route, inside a slot only. A client navigation shows it in the slot, a reload shows the real page |

- A literal segment beats a dynamic one, as in Next.js: `blog/new` wins over `blog/[slug]`. Two page files of the same shape (`[lang]/about` and `[slug]/about`) stop the app at startup.
- There is no pages router. Files in `pages/` stop the app at startup, and the message says where each goes: `pages/about.js` to `app/about/page.jsx`, `pages/404.tsx` to `app/not-found.tsx`, `pages/_app.tsx` and `pages/_document.tsx` to the root `app/layout.tsx`, `pages/api/` routes to minimal API endpoints.
- There are no route handlers. A `route.ts` in `app/` stops the app in development and fails `vite build`. Write an API as a minimal API endpoint in C#: `app.MapGet`, `app.MapPost`.

## One URL per page

A page answers only its file's spelling. For `app/about/page.tsx`, a `GET` or `HEAD` for `/About` gets a 308 to `/about`, and a client navigation gets a redirect payload. Links, crawlers and the output cache see one URL.

`RedirectLiteralCase` is on by default. `options.RedirectLiteralCase = false` or `Netjes:RedirectLiteralCase=false` answers every case.

- Other methods are answered as sent: a `POST` to `/About` is not redirected.
- Only literal segments change. Route values, the query and the base path stay as sent: `/Blog/Hello` goes to `/blog/Hello`. A loader that redirected to its own spelling of a literal can drop that check. One that checks a slug's case keeps it.
- A trailing slash is answered as it is (`TrailingSlash.Ignore`). `options.TrailingSlash = TrailingSlash.Never` (`Netjes:TrailingSlash=Never`) sends `/about/` to `/about` and drops a catch-all's last slash.
- The `/robots.txt` and `/sitemap.xml` that `MapRobotsTxt` and `MapSitemap` serve follow both settings.
- `WebApplicationFactory` tests run on TestServer, which passes on no request target, so they see no redirect. Check it with Playwright or set `IHttpRequestFeature.RawTarget` in a startup filter, as the testing guide shows.

## Redirects for missing addresses

`app.MapNotFoundHandler(...)` answers a missing `GET` or `HEAD` with a redirect (301, 302, 308) or an empty 410 Gone. `null` passes.

- Handlers run in registration order, only after routing found no endpoint or a page loader returned `Page.NotFound()`. A working page, a static file, an authorization denial and a status-page re-execution never reach them.
- Netjes follows a same-origin destination through its routing, spelling and locale redirects, and skips one that could loop back or reaches eight hops.
- Answers stay out of caches by default. See [Routing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/routing.md#redirects-for-missing-addresses).

## Loader parameters and route warnings

Loaders bind like minimal APIs. A string or `TryParse` parameter takes the route value of the same name (any case), and otherwise the query string.

So `(string id)` on `/blog/[slug]` reads `?id=`, never the slug, and `string[] path` on `[...path]` reads `?path=`. Netjes logs a warning at startup, and `npm run routes` prints it. Name parameters after the route segment, or mark query parameters `[FromQuery]`.

Other route warnings:

- Two pages match the same URLs, such as `[id]` next to `[...rest]`. Rename one, or keep both when the overlap is wanted.
- An endpoint of the app ties with a page (see below).
- A `[FromForm]` positional record has a `bool`, `bool?` or list field. Form binding refuses it with a 400 when the post leaves that field out, as an unchecked box does. Give the input `init` properties instead.

## Endpoints next to pages

ASP.NET Core ranks the endpoints a URL matches in this order:

1. Order. Pages and `MapGet` endpoints have 0.
2. Route precedence: a literal, a constrained parameter, a parameter, a constrained catch-all, then a catch-all.
3. HTTP methods, hosts and accepted content types.

When two endpoints rank first together and both fit a request, it answers 500 (`AmbiguousMatchException`). Netjes warns about such an endpoint next to a page or a page action, at startup and in `npm run routes`.

A file next to a catch-all page ranks the same as the page. An example is a Markdown copy of each docs page next to `app/docs/[...path]/page.tsx`. Map it ahead of the page, and for HEAD as well:

```csharp
app.MapMethods("/docs/{**path:regex(\\.md$)}", [HttpMethods.Get, HttpMethods.Head], ...).WithOrder(-1);
```

Link it with `endpointUrl` and `useHref`. `path` is the file's path as one string: on the docs page, `` `${path.join('/')}.md` `` from the catch-all's array.

```tsx
<a href={useHref(endpointUrl('GET /docs/{**path:regex(\\.md$)}', { path: 'routing.md' }))}>
```

A bare `<a href>` misses the base path.

## Links and navigation

- `<Link href={route('/blog/[slug]', { slug })}>` navigates on the client and prefetches on hover and focus. It takes a `ref`, as `<Form>`, `<SubmitButton>` and `<Image>` do. `route()` and `Href` come from `generated/netjes.ts`, so a wrong path or missing parameter is a type error.
- `route(pattern, params, search, { hash })` builds the query from `search` and a `#fragment` from `hash`, the id of an element on the page: `route('/docs/[...path]', { path }, undefined, { hash: 'keys' })`. Pass `undefined` as `search` for a fragment and no query.
- `aria-current="page"` goes on a link to the page on screen: the same path (`/x` and `/x/` are one) and the page's values for every query parameter the link names. A `#` link is never marked.
  - Parameters the link leaves out do not count. With `exactQuery` they do: the page's query must equal the link's, in any order. A list's paging and sort links need this, so Previous to page 1 is not marked on page 2.
  - Pass `aria-current` to decide yourself: `undefined` on an "All" filter (`/blog`) while a filter is on, `"true"` on a section link (Docs) below the section's page, from `useSelectedLayoutSegments()` or `usePathname()`.
- `useRouter()` returns `push`, `replace`, `prefetch`, `refresh`, `back` and `forward`. The promises of `push`, `replace` and `refresh` resolve once the router has handed the page to React, while the old page can still be on screen. Code that needs the new page runs in an effect of that page, or one that depends on `usePathname()` and `useSearchParams()`.
- `usePathname()`, `useSearchParams(schema?)` and `useParams(schema?)` parse values with a schema. Catch-all params are arrays. A search value the schema rejects is dropped, so its default applies. A rejected route param goes to the error page, so constrain route params in C#.
- `useSelectedLayoutSegment()` and `useSelectedLayoutSegments()` return the active child segment in a layout, for tabs.
- `useNavigation()` returns `idle`, `loading` or `submitting`, for progress indicators.
  - A navigation, `refresh()` or form post can get no page: no answer while online, an unreadable response during a preview or a server error that is no page. Then the page stays and `idle` carries `error: { kind: 'navigate' | 'refresh' | 'submit', status, location }` until the next one starts.
  - `status` is null when the router could not read the page, even if part of the response arrived. A post the server redirected went through, so a failure of the page it leads to is `'navigate'`.
  - Show the error in the app's shell. For a refresh, offer Try again with `router.refresh()`.
  - `refresh()` never rejects: read its failure here, not in a `catch`.
  - An offline browser still loads the URL as a document.
- `useHistoryState(name, initial, schema?)` is `useState` kept with the history entry, through Back, Forward and a reload. It holds what a page keeps of a visit: a list's ticks, the list a record was opened from.
  - The value is `initial` on the server and while hydrating.
  - A new entry starts from `initial` or from what its navigation carried: `historyState` on `<Link>`, `router.push(href, { historyState })`, `router.replace`.
  - A navigation that keeps the page on screen (a query, a fragment, a refresh) keeps the values. Another page starts over.
  - The setter keeps working, as the same function, while the page stays, so `await deleteTicked(ticked); setTicked([])` clears the ticks after an action that refreshes the page. It sets nothing once the page has left or Back or Forward went to another entry.
  - Values are small and copyable by `structuredClone`: ids, not rows. A page package prefixes its names.
  - A schema at module level turns a value it rejects into `initial`.
  - `createTestApp({ historyState })` seeds them in a test.
- `useNavigationGuard({ when, onAttempt })` holds navigation while `when` is true, such as a form with unsaved changes.
  - Held: links, `<Form method="get">`, `router.push`, `replace`, `back`, `forward`, and the browser's Back and Forward. Each waits for `onAttempt(attempt)` to call `attempt.proceed()` or `attempt.stay()`. The page draws the question from `attempt.to` and `attempt.type`. Back and Forward put the entry back first.
  - Not held: a fragment of the page on screen, form posts, server actions, `refresh()` and other origins. Also not held: the page a redirect leads to after a post, an action or a refresh, such as the sign-in page after the session expired. Keep a draft in `sessionStorage` where changes must outlast that.
  - While it holds, `beforeunload` covers a reload and closing the tab.
  - `proceed()` always works, also after the form saved and `when` turned false.
  - Navigate with the router, not `history.pushState` or `location.replace`. The guard counts Back and Forward by the places the router writes into `history.state`.
- `useHistoryRestore(callback)` runs when Back or Forward shows the page as it was when left, from the router's memory or the browser's back-forward cache. A page that must show current data refreshes there, such as a list after its record changed: `useHistoryRestore(() => void router.refresh())`.
- External URLs, `target`, `download` and modified clicks behave like a plain `<a>`. `reloadDocument` forces a full load.

### Focus and announcements

After a navigation to another page, the router announces it in a polite live region and moves the focus to the top of the document. The region reads the page's title, else its first `h1`, else its path. It speaks only when the name differs from the previous page's, so give each page its own title.

- A link to a `#fragment`, on the page on screen or on another, moves the focus to that element, as the skip link does. Back and Forward restore the scroll position and give a fragment no focus.
- Keep the skip link first in the root layout:

  ```tsx
  <Link href="#content" prefetch="none" className="sr-only focus:not-sr-only">Skip to content</Link>
  <main id="content">
  ```

- The focus stays:
  - on the same page (query changes, refreshes, a post that stays, a modal);
  - on an `autoFocus` element, or where the app's code moved it during the navigation, including a link's `onClick` and a form's `onSubmit`;
  - on a `scroll={false}` link that still has it;
  - in a field the user types into.
- To put the focus elsewhere on the new page, set it in that page's `useEffect`, which runs after the router's.
- If a menu closes in an effect after the navigation, give the focus back to its button only while the focus is inside the menu.
- In end-to-end tests, focus a field before typing after a navigation, as `locator.fill()` does. Read the element you mean, not a container's whole text.

## Metadata

- `export const metadata: Metadata = { title: 'About' }` works on pages and layouts. A layout's `title: { default, template: '%s · Site' }` applies to the pages below it.
  - A `default` below the root goes through the nearest template above it, like a string: `'Docs'` under `'%s · Site'` is `Docs · Site`. Never through the one beside it.
  - `{ absolute: 'Docs' }` skips every template.
- From C#, `.WithMetadata(new PageMetadata { Title = post.Title, Description = ... })` on the loader's result merges over the files' metadata. The layouts' title templates wrap `Title`. `AbsoluteTitle` is a title they leave alone.
- `<html lang>` is `NetjesOptions.Lang`, or the locale. `PageMetadata.Lang = "nl"` from a loader sets it: a layout loader's for the pages below it, a page loader's wins.
  - A client navigation updates it. A page without one goes back to the app's.
  - It must have the shape of a BCP 47 tag, or setting it throws.
  - Do not set `document.documentElement.lang` in an effect.
- Below a layout that sets a title, use `metadata`, not a `<title>` element, which makes a second title.
- `export const viewport: Viewport = { themeColor: '#123', viewportFit: 'cover' }` in a layout or page sets the one `<meta name="viewport">` every document has, the `theme-color` tags (one per `{ color, media }`) and `color-scheme`. The default viewport is `width=device-width, initial-scale=1`. Never render a viewport `<meta>` yourself: that makes a second one.
- An [installable app](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md#an-installable-app) has `manifest.webmanifest`, an icon and an `apple-icon.png` in `app/`, `viewport` and `metadata.appleWebApp`, and a start page opted in to offline pages with a worker.
- [Generated social images](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md#generated-social-images) need:
  - The optional `satori` and `@resvg/resvg-wasm` peers.
  - `MapMetadataImageLoader` for data. It can return 404 before cache lookup.
  - The page's authorization, which the image inherits. Use `CachePage` with cache tags only for public cards.
  - A route where the owning page wins.
- Write metadata URLs relative: `alternates.canonical: '/blog'`, `openGraph.images: '/og.png'`. They resolve against `Netjes:SiteUrl` in configuration (or `metadataBase`), under the base path. `app.MapSitemap()` and `app.MapRobotsTxt()` without a URL use it too.
- Code the first paint needs, such as a theme set on `<html>`, goes in a `beforeInteractive` script first in the root layout. A script takes no focus, so the skip link after it stays first.

  ```tsx
  <Script id="theme" strategy="beforeInteractive">{code}</Script>
  ```

  - The server writes inline code where it stands, and the parser runs it there.
  - An external `beforeInteractive` script runs once the shell is parsed, in order, before the page's code. Hydration waits for it, and inline code runs before it.
  - That holds in a server-rendered document. A component that mounts in the browser (after a client navigation, or when no sidecar was ready) adds its script after mounting, as `afterInteractive` does.
  - Keep these scripts outside Suspense boundaries.
  - Under a hash-based policy, list the hash of the code as the document carries it, which `inlineScriptHashes` from `netjes/testing` gives. List an external script's origin in `script-src`.

## Protecting sections

- `app.MapLayoutLoader("/dashboard", ...).RequireAuthorization()` protects every page below `app/dashboard/`.
- `app.MapPages().RequireAuthorization()` protects every page that has no loader of its own.
- A page loader takes `.RequireAuthorization()` itself.

With cookie authentication, answer 401 or 403 instead of redirecting (`OnRedirectToLogin`, `OnRedirectToAccessDenied`), so `unauthorized.tsx` and `forbidden.tsx` render. Or send the visitor to a sign-in page:

```csharp
cookie.Events.OnRedirectToLogin = context => Page.RedirectToSignIn(context.HttpContext, "/sign-in");
```

- A document gets a redirect and a client navigation a redirect payload, to `/sign-in?returnUrl=<path and query>`. A server action's call keeps an empty 401.
- The sign-in page checks `returnUrl` with `Page.IsLocalUrl` before `Page.LocalRedirect`.

`MapPages()`'s conventions never challenge an unknown URL, which stays a 404. A fallback policy covers the not-found fallback too, and challenges a visitor it refuses there.

These pages run a layout loader only for a visitor the pages in its folder would let in:

- the not-found page;
- the status and error pages of server actions and minimal APIs;
- a page's 401, 403 and pre-authorization status pages, such as a rate limiter's 429.

"Let in" means its conventions and those above it, which pages with a loader carry too. For file pages it also means `MapPages()`'s conventions or the fallback policy. For every other visitor, the page renders inside the layouts above it.

So under `MapPages().RequireAuthorization()`, the root `unauthorized.tsx` renders without the root layout when that layout has a loader, so it must stand alone. Never put `.AllowAnonymous()` on a layout loader to keep the layout: that opens every page below.

`Page.Render(pattern)` from a minimal API runs the page's layout loaders under that endpoint's authorization. Protect it as the page is.

A check that depends on data (is this user a member of this project?) goes in the page loader as well as the layout loader: on whole responses the page loader runs before its layouts' loaders, and a layout loader is skipped on client navigations within its section while its own route values, the user and the roles stay the same. It binds only its own URL's route values, so it cannot check a deeper one.

## Page packages

A page package is an npm package and a NuGet package of one version that bring pages, layouts, boundaries, loaders and actions. Install both halves at one version, or the app stops at startup and says what to install.

Mount it with the package's extension before `app.MapPages()`, and list the npm half in `netjes({ packages: ['@acme/help-center'] })`:

```csharp
app.MapHelpCenter("/help");
```

- The prefix uses folder syntax: `/help`, `/(marketing)/help`, the same URL inside the `(marketing)` group's layout, or `/[tenant]/help`, where `tenant` is a route value.
- The package's folder of pages merges into `app/` under the prefix, folder by folder. Its `layout.tsx` at the mount wraps the app's own pages in `app/help/`, and its `(center)` group wraps an app page in `app/help/(center)/`. Link to its pages with `route('/help/articles/[slug]', { slug })`.
- An app page of the same shape as a package's page stops the app. To replace the package's page, put the app's in the same folder and add `.Override("/help/contact")` to the mount. It renders with the package's loader, so it reads `pages['/contact']` from the package's generated file (`import { pages } from '@acme/help-center/generated'`). The app maps no loader for it. Layouts and boundaries cannot be replaced.
- An app can put some of a package's pages at a second prefix, when the package's extension takes a `PagePackagePlacement`: `new PagePackagePlacement("/office", ["/people", "/settings"], except: ["/people/join"])`. Paths are the package's own, without groups or values, and hold every page below them. Each page then has one address. Link to it there (`/office/people`), put overrides in that folder, and run `npx netjes generate`. The package's own links follow by themselves. One prefix can be inside the other, but two pages at one address stop the app. An app layout loader above one prefix does not cover the other.
- Conventions on the mount, such as `.RequireAuthorization()`, `.ExcludeFromExport()` and `.ExcludeFromSitemap()`, cover the package's pages and endpoints, not the app's pages under the prefix. Protect those with a layout loader above them. An app layout loader above the mount protects the package's pages too.
- An unknown URL below the mount renders the package's `not-found.tsx`, once the layout loaders on the way and `MapPages()`'s authorization have authorized the visitor. Those loaders run for the user a page there would have, a package's own sign-in scheme included.
- Under a fallback policy, an unknown URL is challenged before that. To answer the URLs below the mount with the package's 404, give the mount its own not-found conventions: `.ConfigureNotFound(notFound => notFound.AllowAnonymous())`.
- A package that draws its own shell, such as a back-office package, must not render inside the site's header. Keep `app/layout.tsx` to providers and the skip link. Move the site's header and footer into `app/(site)/layout.tsx` with the site's pages. URLs do not change. The `package-shell` route warning names an app that has not.
- Route warnings for packages:
  - `package-shell`: the app still renders the package inside the site's header.
  - `package-unmounted`: the package is in the build but not mounted.
  - `package-nonce`: a package whose pages stream runs under a Content-Security-Policy without a nonce.
  - `overlap`: a literal page of one source sits next to a parameter page of the other, such as `/help/settings` from the package next to the app's `app/help/[section]`.

## Base path and locales

Set a base path with `app.UsePathBase("/docs")` and `netjes({ basePath: '/docs' })`. Links, forms and redirects add it. Write app code as if at the root, and use `useHref(path)` for a plain `<a>`.

Locale routing is a `[lang]` folder with `AddNetjesLocalization`, `UseNetjesLocalization` and `MapLocaleRedirect`. `useLocale()` reads it.

- `MapLocaleRedirect` sends `/` and any URL without a locale that a localized page answers (`/about`) to the visitor's locale with a 307. The locale comes from the cookie `LocaleCookie` names, then `Accept-Language`, then the default.
- `PrefixDefaultLocale = false` serves the default locale at URLs without it: `/about` in English, `/nl/about` in Dutch. The page's own loader, actions and authorization answer there. `/en/about` redirects permanently to `/about`. Write default-locale links without the locale.
- Localized pages get `hreflang` alternates. `Alternates = false` turns them off, and an explicit `alternates.languages` wins. `useAlternateLocales()` gives a language switcher their paths.

## More

[Routing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/routing.md), [Page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md) and [Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md) in the guides, and the [React API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/react-api.md) for every component and hook.

## While a page loads

A call to `router.replace()` keeps the page visible until the answer arrives, while a click on `<Link replace>` can show a preview. The router skips the loading state and early layouts while any text field, select or editable area has focus, unless submitting its own form started the navigation.

The router guesses the first loading component below the shared layouts, falling back to the deepest shared folder's own. The server decides the page. A ready prefetch, a query change on the same path or a form post skips the preview. The address normally changes with the fallback. A push waits for the page if an early change could remove a Forward entry. Once a preview adds a history entry, Back brings the covered page back, but while the address waits, Back follows the browser’s history and can leave the document. If the router detected a cookie change while the page was covered, it reloads the document on failure. React Activity cleans up effects when the preview hides a page and runs them again if the page returns. A page with unsaved changes protected by `useNavigationGuard` stays on screen until the next page arrives. The router checks again just before showing a preview or an early layout. Make subscriptions safe to restart. An open dialog prevents a preview. With instant loading enabled and a `loading.tsx` file, React adds HTML comments for hydration and keeps the same page and layout elements.

Use `const { pending } = useLinkStatus()` from `netjes` in a child of a `Link` for immediate feedback on that link. Set `InstantLoading = false` in `AddNetjes` to disable previews and streamed navigations. [Sending layouts first](caching-and-streaming.md#sending-layouts-first) is a separate choice per page.
