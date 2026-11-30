# Offline pages

This guide is for app developers who want a few pages to open without a network: an installed app's start page, or a page someone keeps open where the connection drops, such as a manual in a workshop or a checklist on a site visit. Netjes stays a server-rendered framework: the server still loads and renders every page, and a service worker keeps copies of the pages the server lets it keep, which it shows when the network is gone. It covers what the server marks, the worker from `netjes/service-worker`, what it stores and for whom, keeping pages ahead and clearing them before a sign-out, the fallback page, and the rules for a worker you write yourself. The design is recorded in ADR 0075.

## How it fits together

- **The server marks what may be stored.** A page endpoint you opt in with `.AvailableOffline()` answers its 200s, documents and client payloads alike, with `X-Netjes-Offline: 1`. Drafts, failed form posts, error and not-found pages and redirects never carry it. While at least one endpoint is opted in, every page response also carries `X-Netjes-Offline-Scope`: `anon` for a signed-out visitor, a value of its own for each signed-in one (derived from the user's identifier, never the identifier itself), and `unknown` when the server cannot tell the user apart unambiguously.
- **Your service worker stores and serves.** `offlinePages()` from `netjes/service-worker` takes the worker's events, stores what the server marked and shows the stored copy when the network fails.
- **Your pages can keep and clear.** The page can ask the worker to store pages ahead of time, and to drop everything before a sign-out.

`Cache-Control` does not change: opted-in pages still go out `no-store, private`, so browsers and proxies keep nothing. The worker's cache is its own and ignores that header.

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
| `cacheName` | `netjes-offline:` and the registration's scope | The prefix of the worker's cache names. The state entry lists the caches that hold pages, so the page can clear them whatever the prefix ([Clearing from the page](#clearing-from-the-page)). |

The worker does not call `skipWaiting()` or `clients.claim()`: add them to your own handlers if a new worker should take over open pages at once.

### What it takes

`handle(event)` answers, and returns `true` for, same-origin `GET` requests below the base path that are:

- page loads (navigations);
- the client router's payload requests (those that carry `X-Netjes-Data`);
- the files Vite builds under `/assets/`: directly in that folder, named with their content hash (`index-BxK3_9aQ.js`), and asked for without a query. Other files there, such as one the app put in `public/assets/`, go to the browser.

It returns `false`, and never answers, for anything else: other methods, other origins, paths outside the base path, JSON endpoints and other `fetch` calls of the app, and event streams (`Accept: text/event-stream`). Your own rules, or the browser, handle those.

### How it answers

1. **The network first.** The answer goes to the page as it streams in. When the server marked it, the worker stores a copy (below).
2. **The stored copy** when the network fails, or when it takes longer than `networkTimeout` and a copy is there. A slow answer that arrives after that is still stored for next time. Without a stored copy the worker keeps waiting for the network.
3. **The fallback page**, for a page load the worker has no copy of.
4. **A network error** otherwise, for a payload it has no copy of above all, so the client router keeps the page on screen and reports the failed navigation as it does without a worker.

Only a network that fails counts: a server that answers, with a 500 or a gateway's 502, is passed on as it answered.

Built assets are answered from the worker's cache first and the network second.

When the browser's storage fails (a full disk, storage the browser turned off), the worker passes the network's answer on and stores nothing. It remembers every visitor it sees in such answers, or could not record, and until storage works again it shows no stored page. Then it records them: an answer whose request began before the last change of the state is too late to count (the worker compares generations, or, when it had never read the state because it started while storage failed, the request's start with the time of the last change); one other visitor becomes the scope; two or more, such as a sign-out and a late answer for the visitor before it, leave no scope, so every stored page goes. A change is written as still dropping until its pages are deleted: while it is, no worker shows a stored page, and when deleting failed halfway, the next one that writes finishes it. A worker that stops before storage works again forgets what it saw: on a device people share, clear the stored pages before signing out (below).

## What it stores

- **Documents and payloads apart.** The browser's Cache API keeps one entry per URL, whatever `Vary` says, and a page's document and its payload share one URL. The worker keeps them in caches of their own, `<prefix>:documents` and `<prefix>:payloads`, each keyed by the URL without its fragment, so neither replaces the other, and a document whose query happens to look like a payload's stays a document. Netjes's opted-in endpoints always send complete payloads (no layout skipped as already on screen), so a stored payload works after any page.
- **Per registration.** The default prefix holds the registration's scope, so two apps under different base paths of one origin never share or clear each other's caches.
- **What the copy says.** The worker drops `X-Netjes-Now` (the server's clock when it answered) and adds `X-Netjes-Stored-At`, the time it stored the copy in Unix milliseconds. Without `X-Netjes-Now`, the client router takes a stored payload's timestamps as they are, so its queries count as old and refetch once the network is back. A stored document the worker serves carries `Server-Timing: netjes-stored`, which the client entry reads on a full page load for the same purpose. Pages are not told that they show a stored copy.
- **Streamed payloads complete.** A payload with deferred values (`Page.Defer`) is stored once its last line arrived.
- **The assets of stored documents.** Storing a document also stores the built stylesheets, module preloads and scripts it lists under `/assets/`, each fetched without cookies and only when it answers a 200 without a redirect and without `Cache-Control: private` or `no-store`. Built files are the same for everyone, so serve them publicly: Netjes sends `public, max-age=31536000, immutable` for them. After each store, and when a new worker activates, the worker drops the assets no stored document and not the fallback lists. A stored document therefore keeps its build's assets after a deploy, until it is stored again.
- **Nothing else.** No response without `X-Netjes-Offline: 1`, none without a scope or under the scope `unknown`, none but a 200, and none that came by a redirect.

## Whose pages they are

Stored pages can hold personal data, so they belong to the visitor they were stored for:

- **The scope.** The worker keeps the current scope and a generation in `<prefix>:state`, a cache like the others, so a restarted worker still knows them. Each stored copy keeps the scope it was stored under, and is shown only under that scope.
- **A new scope drops everything.** When a page response carries a scope other than the current one (a sign-in, a sign-out, another account, or `unknown`), the worker writes a new generation, records the new scope, and deletes every stored document and payload before it does anything else. The fallback page and the assets stay.
- **A late answer is not stored.** Every request the worker handles remembers the generation it began in. An answer that arrives after the generation moved, because a response with another scope came first or the pages were cleared, goes to the page but is never stored and never changes the scope. A page of account A that was still on its way when the visitor signed out cannot bring A's pages back.
- **Several workers and the page.** The worker changes the state and the stored pages under a Web Lock named like the state cache (`<prefix>:state`), and code in the page that changes them must take the same lock ([Clearing from the page](#clearing-from-the-page)), so a clear and a store or a change of scope never cross. Every change writes a generation no one wrote before (a random number, not a count). A clear that skips the lock can lose to a store already under way.
- **Only with Web Locks.** The Cache API cannot read and write in one step, so without the lock another writer could clear between a read and a write. In a browser without Web Locks (every current browser has them in a worker) the worker therefore stores and serves no pages: it answers from the network and shows the fallback page (which it still stores when it installs), `keep()` fails, `activate` deletes pages stored before, and only `clear()` writes the state.

What the worker cannot see is a sign-out that no page response follows through it: a `fetch` to a sign-out endpoint that answers 204, or a form post whose redirect the browser follows on its own. On a device people share, clear the stored pages and wait for the worker to confirm, then sign out, while online: the client's `clearOffline()` resolves only once nothing is stored.

## Keeping pages ahead and clearing them

The page talks to the worker through messages, which the client's `keepOffline()` and `clearOffline()` send for you:

| Message | What the worker does | Answer on `event.ports[0]` |
|---|---|---|
| `{ type: 'netjes:keep', urls: string[] }` | `keep(urls)`: fetches and stores the document, the payload and the assets of each page, one request after the other, under the generation current when it began. Its first response may set the scope, when the worker had not seen this visitor yet; after that, any change of scope or a clear fails it, and a page whose response changed the scope is not stored. It also fails when a page was not marked, the network failed, a built asset could not be stored or the browser has no Web Locks. | `{ type: 'netjes:done', generation }` once everything is stored, else `{ type: 'netjes:failed' }` |
| `{ type: 'netjes:clear' }` | `clear()`: writes a new generation and deletes every stored document and payload (not the fallback). | `{ type: 'netjes:done', generation }` once they are deleted |

`message(event)` returns `false` for any other message, so the worker's own messages can share the handler. `keep()` and `clear()` can also be called from the worker's own code.

### Clearing from the page

The client's `clearOffline()` asks the worker first. When the worker does not answer in time, or answers `netjes:failed`, the page clears the stored pages itself. Code that does it, the client's or your own, follows the worker's state entry (the `OfflineState` type of `netjes/service-worker`):

- **Where it is.** A cache named `<prefix>:state` (by default `netjes-offline:<registration scope>:state`) holds one entry under the key `__netjes-offline-state` resolved against the registration's scope, such as `https://example.com/docs/__netjes-offline-state`. Since an app can choose its own prefix, the page looks in every cache whose name ends in `:state` for that key. The worker writes the entry when it activates and before the first request it takes, so a request on its way always has an entry the page can change; none means nothing is stored and nothing is on its way.
- **What it holds.** JSON: `{ "scope": string | null, "generation": number, "caches": string[], "changedAt": number, "dropping": boolean }`. `scope` is the visitor the pages belong to; `generation` changes on every change of scope and every clear, and `changedAt` says when, in Unix milliseconds; `caches` names the caches that hold the visitor's pages (`<prefix>:documents` and `<prefix>:payloads`); `dropping` is true from a change until its pages are deleted, and no stored page is shown meanwhile.
- **How to clear.** Take the Web Lock named like that cache (`navigator.locks.request('<prefix>:state', ...)`). While holding it, read the entry again; write it back with the same `scope` and `caches`, a `generation` no one wrote before (a random safe integer other than 0 and the one there), `changedAt: Date.now()` and `dropping: true`; delete every cache `caches` lists; write it once more with `dropping: false`. Release the lock only then. When a delete fails, leave `dropping` true: the worker finishes it.
- **Without Web Locks** the worker stores and serves no pages, so the same steps without a lock are enough.

## The fallback page

`install` fetches the `fallback` page without cookies (`credentials: 'omit'`) and stores it, with its assets, in `<prefix>:shell`, apart from the visitor's pages. It is shown to whoever is offline and survives every change of scope, so a page load of a page never stored still gets it after a sign-out. Make it a page anyone may see that shows nothing personal: "You are offline", and links to the pages an installed app keeps. A fallback that answers anything but a 200, or answers through a redirect (to a sign-in page, say), fails the worker's installation with a message that names it.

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
| Two apps under two base paths of one origin | Each its own caches |

## A worker you write yourself

`offlinePages()` follows these rules; a hand-written worker that stores Netjes pages has to follow them too:

- Store only 200 responses that carry `X-Netjes-Offline: 1` and a scope other than `unknown`.
- Keep documents and payloads in separate caches, or under separate keys: one URL has both.
- Drop `X-Netjes-Now` from a stored payload, and mark a stored document you serve in a way pages do not read (`Server-Timing: netjes-stored` is what the client entry looks for).
- Persist the current scope. When a response carries another, delete every stored page before anything else, and never serve a copy under a scope other than its own.
- Change the state and the stored pages under a Web Lock named like the state cache, and keep the state where the page looks for it, listing the caches a clear deletes; without Web Locks, store and serve no pages (a public fallback is fine).
- Record a generation when a request begins, write a new one, never used before, on every change of scope and every clear, and store nothing whose request began in another generation.
- Never answer requests you did not mean to take: event streams, the app's JSON endpoints and other origins go to the network untouched.
- Keep the fallback apart from the visitor's pages, fetched without cookies.

## More

[Caching](caching.md) for what browsers and proxies keep, [Rendering and streaming](rendering-and-streaming.md) for streamed payloads and failed navigations, and [Security](security.md) for the Content-Security-Policy a worker needs.
