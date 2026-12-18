# Offline pages

Offline pages let a few pages open without a network. Examples are an installed app's start page, a manual in a workshop and a checklist on a site visit. The server still loads and renders every page. A service worker keeps copies of the pages the server marks and shows them when the network is gone. The design is in [ADR 0075](../decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md).

## How it fits together

- **The server marks storable pages.** A page endpoint opted in with `.AvailableOffline()` answers its 200s with `X-Netjes-Offline: 1`, documents and client payloads alike. Drafts, failed form posts, error and not-found pages and redirects never carry it.
- **The server names whose page it is.** While one endpoint is opted in, every page the server renders carries `X-Netjes-Offline-Scope` for the request's user. That covers not-found and error pages, documents and payloads. The value is:
  - `anon` for a signed-out visitor.
  - A value derived from the user's identifier for a signed-in visitor, never the identifier itself.
  - `unknown` when the server cannot tell the users apart.

  Three exceptions. A page with scope `unknown` is never marked `X-Netjes-Offline: 1`. In an app that registers authentication, a page Netjes answers before the app's authentication middleware carries neither header. Redirects and other responses carry no scope.
- **Offline pages answer whole.** A [navigation in parts](data-loading.md#sending-layouts-first) to another page sends the scope before the first layout so the worker can clear a previous visitor’s pages.
- **Your service worker stores and serves.** `offlinePages()` from `netjes/service-worker` takes the worker's events. It stores what the server marked and shows the stored copy when the network fails.
- **Your pages keep and clear.** `keepOffline()` asks the worker to store pages ahead of time. `clearOffline()` deletes every stored page after a sign-out.

Opting a page in never changes its `Cache-Control`. Netjes's pages go out `no-store, private`, so browsers and proxies keep nothing. A page the app gives its own policy, a `CachePage` page for example, keeps it. What browsers and proxies keep of it follows the app's rules, scope header included. See [What it leaves to you](#what-it-leaves-to-you). The worker's cache ignores `Cache-Control`.

When a generated social image description is unavailable, an otherwise eligible page still gets the offline marker. The server output cache skips that response, so a later request picks up the description.

## Putting it in an app

The [Blog example](../../examples/Blog/README.md) is an installed app with offline pages. Its files show each step:

1. **Opt pages in** in C#. Put `.AvailableOffline()` on the home page's loader and the docs' loader in `Features/Posts/PostPages.cs` and `Features/Docs/DocsPages.cs`. Put it on the fallback page too, `app.MapPageLoader("/offline", ...)` in `Program.cs`. The worker stores that page when it installs.
2. **Write the worker** in `sw.ts`, as in the next section. Build it with `netjes({ serviceWorker: 'sw.ts' })` in `vite.config.ts`. The Blog reads its base path from `self.registration.scope`, so one build works at the site's root and under a `PathBase`. Its worker tsconfig (`tsconfig.sw.json`) has the WebWorker library and no DOM one.
3. **Register it** from the root layout once the page is interactive. Call `registerServiceWorker()` in an effect (`components/OfflineWorker.tsx`). It registers `/sw.js` at the base path's scope and does nothing in development.
4. **Allow the worker in the Content-Security-Policy.** The Blog's policy is `script-src 'nonce-{nonce}' 'strict-dynamic'`. Without `worker-src`, a worker follows `script-src`, where `'strict-dynamic'` makes `'self'` ineffective. Add `worker-src 'self'` in `Program.cs`. While a page is `AvailableOffline()`, Netjes warns at startup when the policy would refuse the worker. See [Security](security.md).
5. **Offer the visitor a way out.** A button calls `await clearOffline()` (`components/ClearSavedPages.tsx`). An app with a sign-in signs the visitor out first.
6. **Say what failed.** A client navigation that gets no answer while the browser is online keeps the page. `useNavigation().error` reports it in `components/NavigationNotice.tsx`, see [ADR 0071](../decisions/0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md). An offline browser loads the URL as a document, which the worker answers with the stored copy or the fallback page.

The Blog's worker takes over open pages at once, with `skipWaiting()` in `install` and `clients.claim()` in `activate`, so the pages a visitor opens next are kept. A client navigation keeps the page it goes to.

Registration happens once the first page is interactive, so the first document is not stored. It is kept the next time it loads, on a reload or a later visit.

`e2e/offline.spec.ts` runs against the production server and covers:

- a client navigation and a hard reload to a stored page offline, with data as old as the copy;
- the fallback page and `clearOffline()`;
- a server that is gone while the browser is online, simulated by a proxy the spec closes;
- the Cache API behaviour the design relies on.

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

Type-check it with `"lib": ["ES2023", "WebWorker"]` in the config that covers `sw.ts`. The module has no dependencies and no framework code, so it adds a few kilobytes to the worker.

| Option | Default | What it does |
|---|---|---|
| `fallback` | none | The page shown for a page load with no stored copy while the network is down. Write it from the app's root like a link (`/offline`). |
| `networkTimeout` | `3000` | Milliseconds to wait for the network before showing the stored copy, when there is one. `0` waits as long as the network takes. |
| `basePath` | `''` | The app's base path, as `netjes({ basePath })` sets it. The worker takes only requests below it and puts it in front of the paths you give it. |

The cache names are fixed, see [What it stores](#what-it-stores). So the client's `clearOffline()` finds them with nothing to pass. Register the worker at the base path's scope, as `registerServiceWorker()` does.

The worker does not call `skipWaiting()` or `clients.claim()`. Add them to your `install` and `activate` handlers to make a new worker take over open pages at once.

### What it takes

`handle(event)` answers, and returns `true` for, same-origin `GET` requests below the base path that are:

- page loads (navigations);
- the client router's payload requests, which carry `X-Netjes-Data`;
- files under `/assets/` named as Vite names its built files. That means directly in that folder, with a content hash (`index-BxK3_9aQ.js`), and asked for without a query.

The worker goes by the name alone, so a file the app put in `public/assets/` under such a name counts as built too. Other files there go to the browser.

For anything else `handle(event)` returns `false` and never answers. That means other methods, other origins, paths outside the base path, the app's JSON endpoints and other `fetch` calls, and event streams (`Accept: text/event-stream`). Your own rules, or the browser, handle those.

### How it answers

1. **The network first.** The answer streams to the page. When the server marked it, the worker stores a copy.
2. **The stored copy** when the network fails, or when it takes longer than `networkTimeout` and a copy exists. A slow answer that arrives later is still stored for next time. Without a stored copy the worker keeps waiting for the network.
3. **The fallback page** for a page load the worker has no copy of.
4. **A network error** otherwise. A payload with no copy gets this, so the client router keeps the page on screen and reports the failed navigation as it does without a worker.

Only a failed network counts. A server that answers, with a 500 or a gateway's 502, is passed on as it answered.

Built assets come from the worker's cache first and the network second. Requests for them always go without cookies (`credentials: 'omit'`), whatever the page's request asked.

When the browser's storage fails, the worker passes the network's answer on and stores nothing. A full disk and storage the browser turned off both count.

- Once the worker could not list, create or delete a page cache, it shows and stores no page, even for an answer already on its way. It cannot know whose pages are there.
- Before each page request it then tries to delete every page cache. It shows stored pages again only after that worked, starting over empty.
- Its steps on the page caches run one at a time, see [Whose pages they are](#whose-pages-they-are). So a failure comes before or after a write, never during one. A page written just before the failure is never shown and is deleted with the rest.
- A page whose `put` fails, on a full disk for example, is not stored. The pages already there stay.

## What it stores

- **One cache per visitor.** The worker keeps a visitor's pages in one cache named `netjes-offline:<registration scope>:pages:<scope>:<id>`:
  - the registration's scope (`https://example.com/docs/`);
  - the visitor's `X-Netjes-Offline-Scope`;
  - 32 random hexadecimal digits, so a name is never used twice.

  The name is the only record of whose pages they are. Built assets go in `netjes-offline:<registration scope>:assets` and the fallback page in `netjes-offline:<registration scope>:shell`. Neither holds anything personal.
- **Documents and payloads apart.** The Cache API keeps one entry per URL, whatever `Vary` says, and a page's document and payload share one URL. Inside the visitor's cache the worker keys them apart:
  - `__netjes-offline/document?url=` and `__netjes-offline/payload?url=`, followed by the page's URL without its fragment, encoded and resolved against the registration's scope.
  - No page's own URL is ever a key, so a document whose query looks like a payload's stays a document.
  - Opted-in endpoints always send complete payloads (no layout skipped as already on screen), so a stored payload works after any page.
- **Per registration.** The names hold the registration's scope. A page cache is known by its whole name: the prefix, the scope, `:` and the 32 digits, and nothing more. So two apps under different base paths of one origin never read or delete each other's caches. A nested app is safe too, even when its path continues with a segment that begins with `:pages:`.
- **What the copy says.** The worker drops `X-Netjes-Now` (the server's clock when it answered) and adds `X-Netjes-Stored-At`, the time of storing in Unix milliseconds.
  - Without `X-Netjes-Now`, the client router takes a stored payload's timestamps as they are. Its queries count as old and refetch once the network is back.
  - A stored document the worker serves carries `Server-Timing: netjes-stored`. The client entry reads it on a full page load for the same purpose.
  - Pages are not told that they show a stored copy.
- **Streamed payloads complete.** A payload with deferred values (`Page.Defer`) is stored once its last line has arrived.
- **The assets of stored documents.** Storing a document also stores the built stylesheets, module preloads and scripts it lists under `/assets/`.
  - Each is fetched without cookies, and stored only when it answers a 200 without a redirect and without `Cache-Control: private` or `no-store`.
  - Built files are the same for everyone, so serve them publicly. Netjes sends `public, max-age=31536000, immutable`.
  - After each store, and when a new worker activates, the worker drops the assets that no stored document and not the fallback lists.
  - So a stored document keeps its build's assets after a deploy, until it is stored again.
- **Nothing else.** The worker stores no response without `X-Netjes-Offline: 1`. It stores none without a scope or with scope `unknown`, none but a 200, and none that came by a redirect.

## Whose pages they are

Stored pages can hold personal data, so each belongs to the visitor it was stored for.

- **A response is stored only in the cache its request saw.** When a page request begins, the worker lists the page caches. It stores the answer only when, as the answer arrives, there is still exactly that one cache and it belongs to the answer's visitor. A change of visitor or a clear deletes that cache. So an answer whose request began before the change is never stored after it. A page of account A that was still on its way when the visitor signed out cannot bring A's pages back.
- **Another visitor deletes everything.** A rendered page arrives for another visitor than the stored pages': a sign-in, a sign-out or another account. When nothing changed since its request began, the worker deletes every page cache before it opens one for the new visitor.
  - An answer whose request began before the last change changes nothing.
  - The scope `unknown`, or a value the worker cannot read, deletes every page cache and opens none.
  - A response without a scope (a redirect, an endpoint that is not a page) changes nothing.
  - A marked page whose body fails on the way is not stored, but the visitor its headers name still counts.
- **A page that began when its visitor had no cache is asked for again, once.** A storable answer is a marked 200 that did not come by a redirect, with a scope other than `unknown`. It is not stored when its visitor had no cache as its request began. Such an answer opens the visitor's cache after a sign-in, a clear or a first visit. It can also be one still on its way when another page opened that cache.

  The worker makes one new request for the page in the background when both hold:
  - the answer's body arrived in full;
  - its visitor has a cache once the answer arrives, opened by this answer or by another page.

  That request is an ordinary one. Its answer is stored only when it is a marked 200 with a complete body. Its visitor's cache must have existed, alone, as the request began, and not be deleted on its way. It is never asked for again, whatever it answers.

  There is no new request in three cases:
  - a cache of the visitor existed as the original request began. That includes an empty one, one a clear deleted on the way, and one next to another visitor's cache;
  - the answer was not storable otherwise (not a 200, a redirect, not marked);
  - the body failed on the way.

  An answer whose request began with the visitor's cache already there, alone, is stored as it comes. This holds also when an unmarked page opened the cache. So the page that opens the visitor's cache is available offline only if the one background request is answered with a page that qualifies.
- **One step at a time.** Every step on the page caches runs under the Web Lock `netjes-offline:<registration scope>:pages`, from its first call to its last. The steps are:
  - an offline read (the listing and the read);
  - a write (the listing, the checks and the `put`);
  - a change of visitor;
  - the deletes after a storage failure;
  - a clear;
  - `keep()`'s last check;
  - the asset clean-up.

  No two of them interleave, in one worker or in two. Network requests wait outside the lock. Nothing else has to take it. The client's `clearOffline()` only deletes caches by name, and a page written into a cache deleted meanwhile lands where no name reaches it.
- **Only with Web Locks.** Every current browser has them in a worker. Without them the worker stores and serves no pages. It answers from the network and shows the fallback page, which it still stores when it installs. `keep()` fails.
- **Two caches.** If two page caches exist at once, because another worker opened one in between, the worker shows no stored page. The next answer replaces both.

## Keeping pages ahead and clearing them

The client's `keepOffline()` sends the worker a message. `clearOffline()` needs no worker.

| Message | What the worker does | Answer on `event.ports[0]` |
|---|---|---|
| `{ type: 'netjes:keep', urls: string[] }` | Calls `keep(urls)`. It fetches and stores the document, the payload and the assets of each page, one request after the other. | `{ type: 'netjes:done' }` once everything is stored, else `{ type: 'netjes:failed' }` |

`keep(urls)` follows these rules:

- A page's first answer may be unstored only because the visitor had no cache as its request began. When the visitor has one now, the worker asks for that page once more, by the same rule as a page load.
- Every page must land in that one cache, and it must still be the only one when the batch ends. A change of visitor or a clear meanwhile fails the batch.
- It also fails when a page was not marked, the network failed, a built asset was not stored or the browser has no Web Locks.

`message(event)` returns `false` for any other message, so the worker's own messages can share the handler. Your worker code can call `keep()` and `clear()` too. `clear()` deletes every page cache.

`clearOffline()` runs in the page. It deletes every cache whose whole name is `netjes-offline:<registration scope>:pages:<scope>:<id>`, and lists them again until none is left. It sends no message, takes no lock and needs no worker. It keeps the fallback and the assets.

**On a shared device, sign out, then `await clearOffline()`.** Once it resolves, nothing of that visitor is stored. Nothing that was on its way when it was called is stored later. A sign-out by a form post, where the page's code stops, calls `clearOffline()` before posting. The next page, which the server renders for the signed-out visitor, does the rest.

## The fallback page

`install` fetches the `fallback` page without cookies (`credentials: 'omit'`). It stores the page and its assets in `netjes-offline:<registration scope>:shell`, apart from the visitor's pages.

The worker shows it to whoever is offline. It survives every change of visitor and every clear, so a page never stored still gets it after a sign-out.

Make the fallback a page anyone may see, with nothing personal on it, such as "You are offline" and links to the pages the app keeps. A fallback that answers anything but a 200 fails the worker's installation with a message that names it. So does one that answers through a redirect, to a sign-in page for example.

## The cases, in short

| Situation | What the visitor gets |
|---|---|
| Online, any page | The network's answer. A marked page is stored on the way. |
| Offline, a stored page | The stored copy, on a client navigation and on a full page load, its queries stale. |
| Network slower than `networkTimeout`, a stored page | The stored copy. The late answer is stored for next time. |
| Offline, a page never stored, a page load | The fallback page, or a network error without one. |
| Offline, a page never stored, a client navigation | The router keeps the page on screen and reports the failure. |
| After a sign-out or another sign-in seen through the worker | Nothing of the visitor before. The fallback page shows. |
| A page of the visitor before arriving late | Shown, not stored. |
| An opted-in page begun when its visitor had no cache, whose visitor has one once its answer arrives (the first after a sign-in, a clear or a first visit, or one still on its way when another page opened the cache) | Shown. One more request in the background when it was otherwise storable and its body arrived in full ([Whose pages they are](#whose-pages-they-are)). That answer is stored only by the ordinary rule: a marked 200, a complete body, and its visitor's cache there, alone, as the second request began, and still there. |
| After `await clearOffline()` | No page stored before the call, and none begun before it stored later. The fallback page shows. |
| A page begun while its visitor's cache existed, on its way while `clearOffline()` deleted it | Shown. Neither stored nor asked for again. |
| The browser's storage fails | The network's answer. No stored page until every page cache could be deleted. |
| A browser without Web Locks | The network's answer and the fallback page. Nothing stored. |
| Two apps under two base paths of one origin | Each its own caches. |

## What it promises

The promises hold for an app that meets these conditions:

- its worker is built on `offlinePages()` and registered at the base path's scope;
- its pages tell visitors apart by `HttpContext.User`;
- the browser has Web Locks.

They are:

- **Only marked pages.** The worker stores a response only when it is a 200 that did not come by a redirect. It must carry `X-Netjes-Offline: 1` and a scope other than `unknown`.
- **One visitor.** Every stored page was answered by the server with the scope in the name of the cache that holds it. The worker serves stored pages only from the single page cache of its registration, so it never serves pages of two visitors.
- **A change of visitor.** A rendered page arrives with another scope than the stored pages', and its request began while those pages were current. Every stored page is then deleted before anything is stored for the new visitor. An answer whose request began before the last change or clear changes nothing and is never stored.
- **A clear.** `await clearOffline()` resolves once a listing shows no page cache, so every page stored before the call is gone. A request begins when the worker takes it and lists the page caches. After the clear resolves:
  - No answer to a request that began before the call is ever stored, the worker's one background request included.
  - A request that began while its visitor's cache existed is neither stored nor asked for again.
  - A request that began when its visitor had no cache is asked for again only when its visitor has a cache once its answer arrives. That second request is an ordinary one. It is stored only when its visitor's cache existed, alone, as it began, and the clear did not delete that cache meanwhile.
  - A request that begins after the clear's last listing, also one that begins while `clearOffline()` runs, is ordinary too. Its answer is stored for whoever the server takes the visitor for by then. It is stored only when the page is marked and that visitor's cache was already there as the request began.
  - After a sign-out, that visitor is the signed-out one (anonymous, say). Unless another page opened that visitor's cache first, the page only opens it and is not stored.
  - After a clear with no sign-out, it is the same visitor, and the page can be stored again if its own answer qualifies.
- **A sign-out.** When the server signed the visitor out before `clearOffline()` was called, no page of that visitor is stored or served after it resolves.
- **Without Web Locks** the worker stores and serves no pages and `keep()` fails. The fallback page still works.
- **Storage that fails.** When the worker cannot list, create or delete a page cache, it answers from the network and stores nothing, even for an answer already on its way. It serves no stored page until it has deleted every page cache, for as long as that worker runs.
- **Public parts.** The fallback page and built assets are fetched without cookies, a built asset the worker has no copy of included. An asset is stored only when it sits directly under `/assets/` with a name as Vite gives its built files. It must answer a 200 without a redirect and be neither `private` nor `no-store`. The worker knows a built file by its name, not by where it came from, so a file in `public/assets/` with such a name is treated the same. What it stores is what the server answers without cookies. These parts hold nothing personal and survive a clear.
- **Two apps on one origin** under different base paths never read or delete each other's caches.
- **A stored copy looks as old as it is**, on a client navigation and on a full page load.

## What it leaves to you

The worker cannot cover these cases. The app handles them.

- **A sign-out the worker never sees.** The worker learns the visitor from the pages the server renders. A sign-out that no page follows leaves the stored pages in place until the next page arrives or the app calls `clearOffline()`. Examples are a `fetch` that answers 204 and a redirect to another site.
- **Clearing before signing out.** `clearOffline()` empties the store once. A page the server still answers for the signed-in visitor afterwards is stored again, until a page for the next visitor arrives. A page the worker requests again after the clear is stored too, when that request's own answer qualifies, as [What it promises](#what-it-promises) describes. Sign out first, then clear.
- **Storage the browser will not change.** When the browser refuses to delete a cache, its pages stay until a delete succeeds. The worker that saw the failure serves none of them meanwhile. A worker started later cannot know.
- **The device itself.** Stored pages are as private as the browser profile. Anyone who can open the browser's developer tools before the pages are cleared can read them.
- **A shared HTTP cache.** `X-Netjes-Offline-Scope` names the visitor. A CDN or proxy that keeps a page (the app's own `Cache-Control` on a `CachePage` page) replays one visitor's scope to others. Once any endpoint is marked `AvailableOffline()`, the server sends the header on every page it renders, so leaving one page unmarked does not help. Have the shared cache drop `X-Netjes-Offline-Scope` from every page it keeps, or keep no pages.
- **The scope is not a secret.** A signed-in visitor's scope is a hash of the user's identifier and the app's name, without a key. The header never shows the identifier. Anyone who knows or guesses an identifier can compute its scope and recognise it in a header or a cache name.
- **Visitors the server does not see as users.** The scope is the request's user. An app that tells visitors apart another way (its own cookie, no `ClaimsPrincipal`) must not mark those pages `AvailableOffline()`. The worker would store them all as `anon`.
- **Pages under different sign-in schemes.** Pages whose policies name different schemes can carry different scopes for one person. The worker keeps pages for one scope at a time, so moving between them drops the stored pages.
- **Other code writing these caches.** Only `offlinePages()` writes the page caches. A worker you write yourself follows the rules below, or its guarantees are yours to prove.

## A worker you write yourself

A hand-written worker that stores Netjes pages follows the rules `offlinePages()` follows.

Storing:

- Store only a 200 that did not come by a redirect and carries `X-Netjes-Offline: 1` and a scope other than `unknown`. A scope that is not 1 to 64 letters, digits, `-` or `_` counts as `unknown`.
- Keep one visitor's pages in one cache named `netjes-offline:<registration scope>:pages:<scope>:<id>`. The id is 128 random bits as 32 lowercase hexadecimal digits. Put nothing else under that prefix.
- Know a page cache by its whole name, never by the prefix alone. The client's `clearOffline()` deletes every cache with such a name.
- Put a mark entry in a new cache. Key documents and payloads apart, never under a page's own URL.
- List the page caches when a request begins. Store its answer only into the one cache that exists, and only when that cache is the one the request saw and holds the answer's visitor. Check that the mark is still there after you open it. An `open` of a deleted name creates an empty cache, so delete it.
- For another visitor, no cache or several caches: if the listing still equals what the request saw, delete every page cache, then create the new visitor's. Otherwise do nothing. A marked answer whose body fails still counts for its visitor. Only the body is not stored.

Locks and failures:

- Take every step on the page caches under one Web Lock, each operation from its first call to its last. That covers a listing with the read it leads to, a listing and its checks with the write they allow, and a recovery's deletes with the end of the failure. Fetch outside the lock.
- Without Web Locks, store and serve no pages. A public fallback is fine.
- After a failed listing, create or delete, store and serve no page until every page cache is deleted. Check for that failure under the lock before each read and each write.

Serving:

- Serve a stored page only when exactly one page cache exists, read by its name with `caches.match(key, { cacheName })`.
- Drop `X-Netjes-Now` from a stored payload. Mark a stored document you serve in a way pages do not read. The client entry looks for `Server-Timing: netjes-stored`.
- Answer only the requests you mean to take. Event streams, the app's JSON endpoints and other origins go to the network untouched.
- Keep the fallback apart from the visitor's pages. Fetch it, and every built asset, stored or not, without cookies.

## More

- [Caching](caching.md): what browsers and proxies keep.
- [Rendering and streaming](rendering-and-streaming.md): streamed payloads and failed navigations.
- [Security](security.md): the Content-Security-Policy a worker needs.
- [An installable app](metadata.md#an-installable-app): the manifest, the icons and the start page together.
- [ADR 0075](../decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md): which pages are stored and for whom.
- [ADR 0076](../decisions/0076-build-service-workers-as-a-classic-script.md): how the worker is built.
