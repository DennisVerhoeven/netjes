# 0074 – Paths without a locale redirect to the visitor's locale, and the default locale can go without a prefix

Status: accepted

## Context

Locale routing puts every page under a `[lang]` folder, and `MapLocaleRedirect` sent only `/` to the visitor's locale. Every other URL without a locale (`/about`, an old link, a URL typed by hand) answered 404, although `/en/about` and `/nl/about` both existed. Sites that move to Netjes often have their default language at URLs without a locale (`/about` in English, `/nl/about` in Dutch) and cannot change every inbound link; with prefix-only routing they had to write rewrites around Netjes, which lost the page's loader, actions and authorization at those URLs, or move every URL.

## Decision

- **A URL without a locale redirects to the visitor's locale.** With `MapLocaleRedirect`, a `GET` or `HEAD` without a locale and without a file extension, not below `/_netjes/`, that routing gave to no endpoint of the app's own (nothing, the not-found fallback, or a localized page whose locale value is no supported culture, as `app/[lang]/page.tsx` takes `/about`) gets a 307 to the same path and query with the visitor's locale in front, when a localized page answers that path. A client navigation gets a redirect payload. The app's own endpoints, non-localized pages and other methods are never redirected, and without `MapLocaleRedirect` nothing changes.
- **The visitor's locale** is the supported culture a cookie the app names holds (`LocaleCookie`, off by default; Netjes reads it, the app sets it), then the best supported match for `Accept-Language` (`nl-BE` gets a supported `nl-BE`, else `nl`), then the default. Matches are checked against the routes' constraints, so a catch-all that needs a segment is no match for its bare prefix. The answers vary on `Accept-Language`, and on `Cookie` with a cookie.
- **The default locale can go without a prefix** (`PrefixDefaultLocale = false`; prefix-only stays the default). Right after routing, a path without a supported locale that routing gave to no endpoint of the app's own, and that a localized page answers with the default locale in front, is routed again with that prefix, and the request's path is set back to the visitor's before anything after routing runs. So the page's own endpoints answer the URL without the locale: its loader, its page action, their authorization and every convention, with the default culture as the route value. The payload, `Request.Path` in loaders and actions, sign-in return URLs and a failed post's page all see `/about`. `/en/about`, as the visitor sent it, answers a permanent redirect to `/about`, so each page has one URL, except where the URL without the prefix would lead elsewhere: it starts with another locale (`/en/nl`, a slug page) or another endpoint answers it. The generated file lists each localized page's URL without the locale too, and a page package mounted below the locale is at its URL without it. With `MapLocaleRedirect`, a visitor whose locale is another culture gets a 307 to that culture's URL, and `/` is the default home, with no endpoint of its own. A page outside `[lang]` at a localized page's URL without the locale stops startup, naming both files, once every page is mapped (a mounted package's included).
- **Every location stays on the site.** It is built from the path the server read, escaped so that it reads the same again, and checked as the redirects to a page's spelling are (`SafeLocation`): no `//` or `/\` at the start, as sent or decoded, no backslash, control character or `#`. A location that fails is not sent; the request goes on as if there were no redirect.
- **The output cache keys a URL without a locale by the negotiated locale** when the redirect is on: one of the supported cultures, never the raw header.

## Alternatives considered

- **Twin endpoints**: a copy of every localized endpoint at its pattern without the locale. A copy made in the pages' data source would leave out the endpoints of `MapPageLoader` and `MapPageAction`, which register their own handlers, and copying every endpoint from every data source, with its delegate and metadata, has to follow each new kind of endpoint. Routing the path again reuses the endpoints as they are.
- **A rewrite before routing.** Deciding before routing whether an app endpoint or a page outside `[lang]` takes the path would repeat ASP.NET Core's routing. Routing first, and acting only on a path it gave to no endpoint of the app's own, runs the real matcher twice for those paths alone.
- **Taking the locale from the request for every page.** An output-cached page would then carry the first visitor's language, which is why only the URL decides the request culture; the redirect sends the visitor to a URL that names the locale instead.
- **Redirecting every URL without a locale.** The app's endpoints, files and pages outside `[lang]` would break, and a URL no localized page answers would turn its 404 into a redirect to another 404.

## Consequences

- An app with `MapLocaleRedirect` answers `/about` with a 307 where it answered 404. An app without it sees no change in prefix mode.
- In unprefixed mode a link built with the default culture (`/en/about`) costs a permanent redirect; links in the default culture are written without it.
- A route warning for `MapLocaleRedirect` next to `app/page.tsx` follows the mode: in unprefixed mode it maps nothing at `/`, so there is nothing to tie with.
- Paths that routing gives to no endpoint are matched once more against the localized page patterns, and in unprefixed mode routed a second time.
