# 0075 – Pages opt in to offline storage, and the server marks what may be stored and whose it is

Status: accepted

## Context

An app that keeps a few pages working without a connection, a reading view or the start page of an installed app, needs a service worker that stores those pages and serves them when the network is gone. A Netjes page has two forms at one URL: the document a browser loads and the payload the client router asks for with `X-Netjes-Data`. Page responses go out `no-store, private` ([caching](../guides/caching.md#what-browsers-keep-by-default)), and many of them hold one visitor's data.

The Cache API that a worker stores in is not an HTTP cache. It ignores `no-store`, and it keeps one entry per URL whatever `Vary` says, so a worker that stores by request puts a payload where the document was, and the next offline load of the page shows JSON. A payload the client router got while holding some layouts marks those segments `reused` and leaves their props out, so a stored copy works only after a page that holds the same layouts. And a worker that stores a signed-in visitor's pages goes on serving them after that visitor signs out, to whoever uses the browser next, unless something tells it the visitor changed.

[ADR 0071](0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md) already leaves an offline navigation to the browser, so a worker's page shows; it said nothing about what the worker may store.

## Decision

- **Pages opt in.** `.AvailableOffline()`, an endpoint convention like `CachePage`, marks the pages a worker may store, on a page loader, `MapPages()`, a route group, a page package's mount or an endpoint that returns `Page.Render`. Each endpoint carries `OfflinePageMetadata`. Nothing else is stored, and nothing changes for an app that does not call it.
- **The server marks what may be stored.** `X-Netjes-Offline: 1` goes on a page response of an opted-in endpoint that is read with `GET` or `HEAD` and rendered with 200, a document or a payload. Not on a draft, the page a failed form post renders, a page action's response, the shell the browser renders when no sidecar is ready (it would go on showing after the sidecars are back), an error, forbidden, unauthorized or not-found page, or a redirect. `Cache-Control` is unchanged: HTTP caches still must not keep the page.
- **Opted-in pages send complete payloads.** They ignore `X-Netjes-Segments`, so every payload holds every layout's props and works after any page. Under `CachePage`, one payload entry is kept whatever that header says.
- **The server says whose a page is.** While any endpoint is opted in, every page response, redirects, not-found and error pages included, carries `X-Netjes-Offline-Scope`: `anon` without an authenticated identity; for a signed-in user, base64url of SHA-256 over the application's name and the user's identifier, cut to 22 characters, the same on every request and every instance and never the identifier in clear; `unknown` when the server cannot tell the user apart. The identifier is the one value of every `ClaimTypes.NameIdentifier` and `sub` claim of the authenticated identities. A name is not unique and does not count, and identities that disagree make the scope `unknown`. An `unknown` response carries no `X-Netjes-Offline`. The scope is set as the response starts, from the request's user as authentication and the endpoint's authorization left it, so a page from the output cache carries the current visitor's scope, and a page whose policy names a scheme has that scheme's user.
- **The worker keys documents and payloads apart** (`netjes/service-worker`): one cache for documents and one for payloads, each keyed by the URL, per registration, so the payload of `/page` and a document at `/page?__netjes-data=1` never meet, and two apps under different base paths on one origin never share or clear each other's caches.
- **The worker keeps pages for one scope.** It stores a response only when its scope is the one it holds. A new scope, `unknown` included, drops every stored page before anything else. It persists the scope with a generation counter, and a response whose request started in an earlier generation is never stored and never changes the scope, so a slow response begun before a sign-out cannot bring the old visitor's pages back. A sign-out that no page response follows is covered by the client's `clearOffline()`, which the app awaits before signing out. The offline fallback page is fetched without credentials and kept apart, so it holds nothing personal and survives a change of scope.
- **Pages are not told** that they show a stored copy in this release: no `storedAt` in the payload. The worker drops the server clock from what it stores, so stored data is seen as old and is fetched again once the connection is back.

## Alternatives considered

- **Every page storable, with an opt-out.** Most pages hold data that should not outlive the visit, and an app that adds a worker for one page would have to mark every other page. Opting in keeps the stored set small and deliberate.
- **Relaxing `Cache-Control` on offline pages.** The browser's own cache and the proxies in between would keep a signed-in page and show it on Back after a sign-out ([ADR 0014](0014-signing-in-or-out-clears-what-back-shows.md)). The worker needs no HTTP caching rule, only a signal of its own.
- **The worker deciding from `Cache-Control` or `Vary`.** The Cache API reads neither, and `no-store` on every page would leave the worker nothing to store.
- **Clearing on `X-Netjes-Cookies: changed`** alone, extended to document posts. A sign-in through an identity provider ends on a callback the worker sees only as a document, and a sign-out through a `fetch` that answers 204 is never seen at all. A scope on every page response is seen whichever way the visitor changed, and `clearOffline()` covers the sign-out no page response follows.
- **The identifier in clear, or the user's name, as the scope.** The header passes proxies and logs; a hash shows nothing, and a name is not unique, so two users with one name would see each other's pages.
- **A keyed hash (HMAC with a server secret).** It would hide even a guessable identifier, but every instance and every restart would need the same secret, or the scope would change on each deploy and every worker would drop its pages. The application's name in the hash keeps two apps on one origin apart.

## Consequences

- An app makes a page available offline with one convention on the server and a short worker built on `netjes/service-worker`; pages themselves change nothing.
- A proxy in front of the app passes `X-Netjes-Offline` and `X-Netjes-Offline-Scope` through, or the worker stores nothing.
- An app whose users carry only a name claim gets the scope `unknown`, and no stored pages, until it adds a `NameIdentifier` (or `sub`) claim.
- An opted-in page's client navigations run all its layout loaders, and send their props, each time.
- A Content-Security-Policy that refuses the worker (no `'self'` for workers, or `'strict-dynamic'` in the list of scripts without a `worker-src`) gets a warning that says to add `worker-src 'self'`.
