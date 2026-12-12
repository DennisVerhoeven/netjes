# Offline pages

This guide is for app developers who want a few pages to open without a network: an installed app's start page, or a page someone keeps open where the connection drops, such as a manual in a workshop or a checklist on a site visit. Netjes stays a server-rendered framework: the server still loads and renders every page, and a service worker keeps copies of the pages the server lets it keep, which it shows when the network is gone. It covers what the server marks, the worker from `netjes/service-worker`, what it stores and for whom, keeping pages ahead and clearing them after a sign-out, the fallback page, what it promises and what it leaves to you, and the rules for a worker you write yourself. The design is recorded in ADR 0075.

## How it fits together

- **The server marks what may be stored.** A page endpoint you opt in with `.AvailableOffline()` answers its 200s, documents and client payloads alike, with `X-Netjes-Offline: 1`. Drafts, failed form posts, error and not-found pages and redirects never carry it. While at least one endpoint is opted in, every page the server renders (a page, a not-found or an error page, as a document or a payload) also carries `X-Netjes-Offline-Scope`, for the user the request ended with: `anon` for a signed-out visitor, a value of its own for each signed-in one (derived from the user's identifier, never the identifier itself), and `unknown` when the server cannot tell the user apart unambiguously. Three exceptions: a page `unknown` is never marked `X-Netjes-Offline: 1`; in an app that registers authentication, a page rendered before authentication ran (one Netjes answers before the app's authentication middleware) carries neither header; and redirects and other responses never carry the scope.
- **Your service worker stores and serves.** `offlinePages()` from `netjes/service-worker` takes the worker's events, stores what the server marked and shows the stored copy when the network fails.
- **Your pages can keep and clear.** The page can ask the worker to store pages ahead of time, and delete every stored page itself after a sign-out.

Opting a page in never changes its `Cache-Control`. Netjes's own pages go out `no-store, private`, so browsers and proxies keep nothing; a page the app gives its own policy (a `CachePage` page, say) keeps that policy, and what browsers and proxies keep of it follows the app's rules, scope header included ([What it leaves to you](#what-it-leaves-to-you)). The worker's cache is its own and ignores that header. If a generated social image description is temporarily unavailable, an otherwise eligible page still gets the offline marker. The server output cache skips that response so a later request can pick up the description.

## Putting it in an app

The [Blog example](../../examples/Blog/README.md) is an installed app with offline pages; its files show each step:

1. **Opt pages in** in C#: `.AvailableOffline()` on the home page's loader and on the docs' (`Features/Posts/PostPages.cs`, `Features/Docs/DocsPages.cs`), and on the fallback page (`app.MapPageLoader("/offline", ...)`, in `Program.cs`), which the worker keeps when it installs.
2. **Write the worker** in `sw.ts`, as in the next section, and build it with `netjes({ serviceWorker: 'sw.ts' })` in `vite.config.ts`. The Blog reads its base path from `self.registration.scope`, so the one build works at the site's root and under a `PathBase`. Its tsconfig for the worker (`tsconfig.sw.json`) has the WebWorker library and no DOM one.
3. **Register it** from the root layout once the page is interactive: `registerServiceWorker()` in an effect (`components/OfflineWorker.tsx`). It registers `/sw.js` at the base path's scope, and does nothing in development.
4. **Let it run under the policy.** The Blog's Content-Security-Policy is `script-src 'nonce-{nonce}' 'strict-dynamic'`, and a worker follows `script-src` when no `worker-src` is there, where `'strict-dynamic'` leaves `'self'` without effect: add `worker-src 'self'` (`Program.cs`). While a page is `AvailableOffline()`, Netjes warns at startup when the policy would refuse the worker ([Security](security.md)).
5. **Offer the visitor a way out**: a button that calls `await clearOffline()` (`components/ClearSavedPages.tsx`). An app with a sign-in signs the visitor out first.
6. **Say what failed.** A client navigation that gets no answer while the browser is online keeps the page, and `useNavigation().error` says so (`components/NavigationNotice.tsx`, [ADR 0071](../decisions/0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md)); a browser that is offline loads the URL as a document, which the worker answers with the stored copy or the fallback page.

The worker takes over open pages at once in the Blog (`skipWaiting()` in `install`, `clients.claim()` in `activate`), so the pages a visitor opens next are kept. Registration happens once the first page is interactive, so that first document is not stored by then: it is kept the next time it is loaded (a reload, or a visit later), and a client navigation keeps the page it goes to. Its end-to-end spec (`e2e/offline.spec.ts`) runs against the production server: a client navigation and a hard reload to a stored page offline, both with data that is as old as the copy is, the fallback page, `clearOffline()`, a server that is gone while the browser is online (a proxy the spec closes), and the Cache API behaviour the design relies on.

## The worker

```ts
// sw.ts
import { offlinePages } from 'netjes/service-worker';

declare const self: ServiceWorkerGlobalScope;

const offline = offlinePages({ fallback: '/offline', networkTimeout: 3000, basePath: '' });

self.addEventListener('install', (e) => offline.install(e));
self.addEventListener('activate', (e) => offline.activate(e));
self.addEventListener('fetch', (e) => {
  if (offline.handle(e)) return;
  // The app's own rules for everything else.
});
self.addEventListener('message', (e) => offline.message(e));
```

Type-check it with the `WebWorker` library (`"lib": ["ES2023", "WebWorker"]` in the config that covers `sw.ts`). The module has no dependencies and no framework code, so it adds a few kilobytes to the worker.

The options:

| Option | Default | What it does |
|---|---|---|
| `fallback` | none | A page to show for a page load that has no stored copy while the network is down, written from the app's root like a link (`/offline`). |
| `networkTimeout` | `3000` | Milliseconds to wait for the network before the stored copy is shown, when there is one. `0` waits as long as the network takes. |
| `basePath` | `''` | The app's base path, as `netjes({ basePath })` sets it. The worker takes only requests below it, and puts it in front of the paths you give it. |

The cache names are fixed ([What it stores](#what-it-stores)), so the client's `clearOffline()` finds them with nothing to pass. Register the worker at the base path's scope, as `registerServiceWorker()` does.

The worker does not call `skipWaiting()` or `clients.claim()`: add them to your own handlers if a new worker should take over open pages at once.

### What it takes

`handle(event)` answers, and returns `true` for, same-origin `GET` requests below the base path that are:

- page loads (navigations);
- the client router's payload requests (those that carry `X-Netjes-Data`);
- files under `/assets/` named as Vite names the files it builds: directly in that folder, with a content hash (`index-BxK3_9aQ.js`), and asked for without a query. The worker goes by the name alone and cannot tell where a file came from: a file the app put in `public/assets/` under such a name counts as built too. Other files there go to the browser.

It returns `false`, and never answers, for anything else: other methods, other origins, paths outside the base path, JSON endpoints and other `fetch` calls of the app, and event streams (`Accept: text/event-stream`). Your own rules, or the browser, handle those.

### How it answers

1. **The network first.** The answer goes to the page as it streams in. When the server marked it, the worker stores a copy (below).
2. **The stored copy** when the network fails, or when it takes longer than `networkTimeout` and a copy is there. A slow answer that arrives after that is still stored for next time. Without a stored copy the worker keeps waiting for the network.
3. **The fallback page**, for a page load the worker has no copy of.
4. **A network error** otherwise, for a payload it has no copy of above all, so the client router keeps the page on screen and reports the failed navigation as it does without a worker.

Only a network that fails counts: a server that answers, with a 500 or a gateway's 502, is passed on as it answered.

Built assets are answered from the worker's cache first and the network second, always without cookies (`credentials: 'omit'`), whatever the page's request asked.

When the browser's storage fails (a full disk, storage the browser turned off), the worker passes the network's answer on and stores nothing. Once it could not list, create or delete a page cache, it shows no stored page and stores none (an answer already on its way included), since it cannot know whose pages are there: before each page request it tries to delete every page cache, and shows stored pages again only after that worked, starting over empty. Its steps on the page caches run one at a time (see "One step at a time" below), so a failure comes before or after a write, never during one: a page written just before it is shown to no one and deleted with the rest. A page that fails to store (a full disk on one `put`) is simply not stored, and the pages already there stay.

## What it stores

- **One cache per visitor.** The worker keeps a visitor's pages in one cache, `netjes-offline:<registration scope>:pages:<scope>:<id>`: the registration's scope (`https://example.com/docs/`), the visitor's `X-Netjes-Offline-Scope`, and 32 random hexadecimal digits, so a name is never used twice. The name is all the worker knows about whose pages they are: there is no other record. Built assets go in `netjes-offline:<registration scope>:assets` and the fallback page in `netjes-offline:<registration scope>:shell`; neither holds anything personal.
- **Documents and payloads apart.** The browser's Cache API keeps one entry per URL, whatever `Vary` says, and a page's document and its payload share one URL. Inside the visitor's cache the worker keys them apart, under `__netjes-offline/document?url=` and `__netjes-offline/payload?url=` with the page's URL (without its fragment) encoded after it, resolved against the registration's scope. No page's own URL is ever a key, so a document whose query happens to look like a payload's stays a document. Netjes's opted-in endpoints always send complete payloads (no layout skipped as already on screen), so a stored payload works after any page.
- **Per registration.** The names hold the registration's scope, and a page cache is known by its whole name (the prefix, then the scope, `:` and the 32 digits, and nothing more), so two apps under different base paths of one origin, a nested one included, never read or delete each other's caches, even when the nested app's path goes on with a segment that begins with `:pages:`.
- **What the copy says.** The worker drops `X-Netjes-Now` (the server's clock when it answered) and adds `X-Netjes-Stored-At`, the time it stored the copy in Unix milliseconds. Without `X-Netjes-Now`, the client router takes a stored payload's timestamps as they are, so its queries count as old and refetch once the network is back. A stored document the worker serves carries `Server-Timing: netjes-stored`, which the client entry reads on a full page load for the same purpose. Pages are not told that they show a stored copy.
- **Streamed payloads complete.** A payload with deferred values (`Page.Defer`) is stored once its last line arrived.
- **The assets of stored documents.** Storing a document also stores the built stylesheets, module preloads and scripts it lists under `/assets/`, each fetched without cookies and only when it answers a 200 without a redirect and without `Cache-Control: private` or `no-store`. Built files are the same for everyone, so serve them publicly: Netjes sends `public, max-age=31536000, immutable` for them. After each store, and when a new worker activates, the worker drops the assets no stored document and not the fallback lists. A stored document therefore keeps its build's assets after a deploy, until it is stored again.
- **Nothing else.** No response without `X-Netjes-Offline: 1`, none without a scope or under the scope `unknown`, none but a 200, and none that came by a redirect.

## Whose pages they are

Stored pages can hold personal data, so they belong to the visitor they were stored for:

- **A response is stored only in the cache its request saw.** When a page request begins, the worker lists the page caches. It stores the answer only when, as it arrives, there is still exactly that one cache, and it is the answer's visitor's. A change of visitor or a clear deletes that cache, so an answer whose request began before it is never stored after it: a page of account A that was still on its way when the visitor signed out cannot bring A's pages back.
- **Another visitor deletes everything.** When a rendered page arrives for another visitor than the stored pages' (a sign-in, a sign-out, another account), and nothing changed since its request began, the worker deletes every page cache before it opens one for the new visitor. An answer whose request began before the last change changes nothing. The scope `unknown`, or a value the worker cannot read, deletes every page cache and opens none. A response without a scope (a redirect, an endpoint that is not a page) changes nothing. A marked page whose body fails on the way is not stored, but the visitor its headers name counts all the same.
- **A page begun when its visitor had no cache can be asked for again, once.** A storable answer (a marked 200 that did not come by a redirect, with a scope other than `unknown`) is not stored when no cache of its visitor existed as its request began: the answer that opens the visitor's cache after a sign-in, a clear or a first visit, or one still on its way when another page opened that cache. When such an answer's body arrived in full and its visitor has a cache once it arrives (the answer opened it, or another page did), the worker makes one new request for the page in the background. That request is an ordinary one: its answer is stored only when it is a marked 200 with a complete body and its visitor's cache existed, alone, as it began, and not when that cache is deleted on its way. It is never asked for again, whatever its answer. There is no new request when a cache of the visitor existed as the original request began, even one with no page in it, one deleted on the way (by a clear) or one next to another visitor's cache, and none for an answer that was not storable otherwise (not a 200, a redirect, not marked) or whose body failed on the way. An answer whose request began with the visitor's cache already there, alone, is stored as it comes, also when an unmarked page opened the cache. So the opted-in page that opens the visitor's cache can be there offline too, if that one background request is answered with a page that qualifies; the worker cannot promise it.
- **One step at a time.** Every step the worker's instances take on the page caches runs under the Web Lock `netjes-offline:<registration scope>:pages`, from its first call to its last: an offline read (the listing and the read), a write (the listing, the checks and the put), a change of visitor, the deletes after a storage failure, a clear, `keep()`'s last check and the asset clean-up. No two of them interleave, in one worker or in two, and network requests wait outside the lock. Nothing else has to take it: the client's `clearOffline()` only deletes caches by name, and a page a worker writes into a cache deleted meanwhile lands where no name reaches it.
- **Only with Web Locks.** In a browser without Web Locks (every current browser has them in a worker) the worker stores and serves no pages: it answers from the network, shows the fallback page (which it still stores when it installs), and `keep()` fails.
- **Two caches.** If two page caches exist at once (another worker opened one in between), the worker shows no stored page, and the next answer replaces both.

## Keeping pages ahead and clearing them

The client's `keepOffline()` sends the worker a message; `clearOffline()` needs no worker:

| Message | What the worker does | Answer on `event.ports[0]` |
|---|---|---|
| `{ type: 'netjes:keep', urls: string[] }` | `keep(urls)`: fetches and stores the document, the payload and the assets of each page, one request after the other. When its first answer is not stored only because the visitor had no cache as its request began, and has one now, it asks for that page once more, by the same rule as a page load. Every page must then land in that one cache, and it must still be the only one when the batch ends: a change of visitor or a clear meanwhile fails it. It also fails when a page was not marked, the network failed, a built asset could not be stored or the browser has no Web Locks. | `{ type: 'netjes:done' }` once everything is stored, else `{ type: 'netjes:failed' }` |

`message(event)` returns `false` for any other message, so the worker's own messages can share the handler. `keep()` and `clear()` can also be called from the worker's own code; `clear()` deletes every page cache.

**Clearing** is a matter of names: the client's `clearOffline()` deletes, in the page, every cache whose whole name is `netjes-offline:<registration scope>:pages:<scope>:<id>`, and lists them again until none is left. It sends no message, takes no lock and needs no worker. It keeps the fallback and the assets.

**On a device people share, sign out, then `await clearOffline()`.** Once it resolves nothing of that visitor is stored, and nothing that was on its way when it was called is stored later. A sign-out by a form post, where the page's code stops, calls `clearOffline()` before posting, and leaves the rest to the next page, which the server renders for the signed-out visitor.

## The fallback page

`install` fetches the `fallback` page without cookies (`credentials: 'omit'`) and stores it, with its assets, in `netjes-offline:<registration scope>:shell`, apart from the visitor's pages. It is shown to whoever is offline and survives every change of visitor and every clear, so a page load of a page never stored still gets it after a sign-out. Make it a page anyone may see that shows nothing personal: "You are offline", and links to the pages an installed app keeps. A fallback that answers anything but a 200, or answers through a redirect (to a sign-in page, say), fails the worker's installation with a message that names it.

## The cases, in short

| Situation | What the visitor gets |
|---|---|
| Online, any page | The network's answer; a marked page is stored on the way |
| Offline, a stored page | The stored copy, on a client navigation and on a full page load, its queries stale |
| Network slower than `networkTimeout`, a stored page | The stored copy; the late answer is stored for next time |
| Offline, a page never stored, a page load | The fallback page, or a network error without one |
| Offline, a page never stored, a client navigation | The router keeps the page on screen and reports the failure |
| After a sign-out or another sign-in seen through the worker | Nothing of the visitor before; the fallback page still shows |
| A page of the visitor before arriving late | Shown, not stored |
| An opted-in page begun when its visitor had no cache, whose visitor has one once its answer arrives: the first after a sign-in, a clear or a first visit, or one still on its way when another page opened the cache | Shown; when it was otherwise storable (a marked 200, not reached through a redirect) and its body arrived in full, one more request in the background (none when the body failed, the page was not marked or it came by a redirect). Its answer is stored only by the ordinary rule: a marked 200, a complete body, and its visitor's cache there, alone, as the second request began, and still there |
| After `await clearOffline()` | No page stored before it was called, and none begun before it stored later; the fallback page still shows |
| A page begun while its visitor's cache existed, on its way while `clearOffline()` deleted it | Shown; neither stored nor asked for again |
| The browser's storage fails | The network's answer; no stored page until every page cache could be deleted |
| A browser without Web Locks | The network's answer and the fallback page; nothing stored |
| Two apps under two base paths of one origin | Each its own caches |

## What it promises

For an app whose worker is built on `offlinePages()`, registered at the base path's scope, whose pages tell visitors apart by `HttpContext.User`, in a browser with Web Locks:

- **Only marked pages.** The worker stores a response only when it is a 200 that did not come by a redirect, carries `X-Netjes-Offline: 1`, and carries a scope other than `unknown`.
- **One visitor.** Every stored page was answered by the server with the scope in the name of the cache that holds it. The worker serves stored pages only from the single page cache of its registration, so it never serves pages of two visitors.
- **A change of visitor.** When a rendered page arrives with another scope than the stored pages', and its request began while those pages were current, every stored page is deleted before anything is stored for the new visitor. An answer whose request began before the last change or clear changes nothing and is never stored.
- **A clear.** `await clearOffline()` resolves once a listing shows no page cache, so every page stored before it was called is gone. After it resolves, no answer to a request that began before it was called is ever stored, the worker's one background request included (a request begins when the worker takes it and lists the page caches). A request that began while its visitor's cache existed is neither stored nor asked for again. One that began when its visitor had no cache is asked for again only when its visitor has a cache once its answer arrives, and that second request is an ordinary one: stored only when its visitor's cache existed, alone, as it began, and not when the clear deleted that cache meanwhile. When it begins after the clear's last listing it is stored for whoever the server takes the visitor for by then: after a sign-out, the signed-out visitor (anonymous, say), and only when that page is marked and that visitor's cache was already there as it began, so right after a sign-out it usually only opens that visitor's cache; after a clear with no sign-out, the same visitor, whose page can be stored again after the clear, if that request's own answer qualifies. A page request that begins while `clearOffline()` runs, after its last listing, is an ordinary request in the same way.
- **A sign-out.** If the server has signed the visitor out before `clearOffline()` is called, no page of that visitor is stored or served after it resolves.
- **Without Web Locks** the worker stores and serves no pages and `keep()` fails. The fallback page still works.
- **Storage that fails.** When the worker cannot list, create or delete a page cache, it answers from the network, stores nothing (no answer already on its way either), and serves no stored page until it has deleted every page cache, for as long as that worker runs.
- **Public parts.** The fallback page and built assets are fetched without cookies, a built asset the worker has no copy of included. An asset is stored only when it sits directly under `/assets/` with a name as Vite gives its built files, answered a 200, not redirected, and neither `private` nor `no-store`. The worker knows a built file by its name, not by where it came from, so a file in `public/assets/` with such a name is treated the same; either way it is what the server answers without cookies. They hold nothing personal and survive a clear.
- **Two apps on one origin** under different base paths never read or delete each other's caches.
- **A stored copy looks as old as it is**, on a client navigation and on a full page load.

## What it leaves to you

- **A sign-out the worker never sees.** The worker learns who the visitor is from the pages the server renders. A sign-out that no page follows (a `fetch` that answers 204, a redirect to another site) leaves the stored pages until the next page, or until the app calls `clearOffline()`.
- **Clearing before signing out.** `clearOffline()` empties the store at one moment. A page the server still answers for the signed-in visitor afterwards is stored again, until a page for the next visitor arrives, and a page the worker asks for again after the clear can be, when that request's own answer qualifies ([What it promises](#what-it-promises)). Sign out first, then clear.
- **Storage the browser will not change.** When the browser refuses to delete a cache, the pages in it stay until a delete succeeds. The worker that saw it serves none of them meanwhile; a worker started later cannot know.
- **The device itself.** Stored pages are as private as the browser profile. Someone who can open the browser's developer tools before the pages are cleared can read them.
- **A shared HTTP cache.** `X-Netjes-Offline-Scope` names the visitor. If the app lets a CDN or proxy keep a page (its own `Cache-Control` on a `CachePage` page), that cache replays one visitor's scope to others. Once any endpoint is marked `AvailableOffline()`, the server sends the header on every page it renders, so leaving one page unmarked is not enough: have the shared cache drop `X-Netjes-Offline-Scope` from every page it keeps, or let it keep no pages.
- **The scope is not a secret.** A signed-in visitor's scope is a hash of the user's identifier and the app's name, without a key: it keeps the identifier out of the header in clear, but someone who knows or can guess an identifier can work out its scope and recognise it in a header or a cache name.
- **Visitors the server does not see as users.** The scope is the request's user. An app that tells visitors apart some other way (its own cookie, no `ClaimsPrincipal`) must not mark those pages `AvailableOffline()`: they would all be stored as `anon`.
- **Pages under different sign-in schemes.** Pages whose policies name different schemes can carry different scopes for one person. The worker keeps pages for one scope at a time, so moving between them drops the stored pages.
- **Other code writing these caches.** Only `offlinePages()` writes the page caches. A worker you write yourself follows the rules below, or the guarantees are yours to prove.

## A worker you write yourself

`offlinePages()` follows these rules; a hand-written worker that stores Netjes pages has to follow them too:

- Store only 200 responses that did not come by a redirect and carry `X-Netjes-Offline: 1` and a scope other than `unknown`. Take a scope that is not 1 to 64 letters, digits, `-` or `_` as `unknown`.
- Keep one visitor's pages in one cache named `netjes-offline:<registration scope>:pages:<scope>:<id>`, with 128 random bits as 32 lowercase hexadecimal digits for the id, and nothing else under that prefix. Know a page cache by its whole name, never by the prefix alone: the client's `clearOffline()` deletes every cache with such a name. Put a mark entry in a new cache, and key documents and payloads apart, never under a page's own URL.
- List the page caches when a request begins. Store its answer only into the one cache there is, only when it is the one the request saw and holds the answer's visitor, and only when the mark is still there after you open it (an `open` of a deleted name creates an empty cache: delete it).
- For another visitor, no cache or several: if the listing still equals what the request saw, delete every page cache, then create the new visitor's; otherwise do nothing. A marked answer whose body fails still counts for its visitor; only the body is not stored.
- Take every step on the page caches under one Web Lock, each operation from its first call to its last: a listing with the read it leads to, a listing and its checks with the write they allow, a recovery's deletes with the end of the failure. Fetch outside it. Without Web Locks, store and serve no pages (a public fallback is fine).
- After a listing, a create or a delete fails, store and serve no page until every page cache is deleted; check for that failure under the lock before each read and each write.
- Serve a stored page only when exactly one page cache exists, read by its name (`caches.match(key, { cacheName })`).
- Drop `X-Netjes-Now` from a stored payload, and mark a stored document you serve in a way pages do not read (`Server-Timing: netjes-stored` is what the client entry looks for).
- Never answer requests you did not mean to take: event streams, the app's JSON endpoints and other origins go to the network untouched.
- Keep the fallback apart from the visitor's pages. Fetch it, and every built asset, stored or not, without cookies.

## More

[Caching](caching.md) for what browsers and proxies keep, [Rendering and streaming](rendering-and-streaming.md) for streamed payloads and failed navigations, and [Security](security.md) for the Content-Security-Policy a worker needs.

[An installable app](metadata.md#an-installable-app) puts the manifest, the icons and the start page together. The decisions behind this guide are [ADR 0075](../decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md), which pages are stored and for whom, and [ADR 0076](../decisions/0076-build-service-workers-as-a-classic-script.md), how the worker is built.
