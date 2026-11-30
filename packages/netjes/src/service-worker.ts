/**
 * `netjes/service-worker`: offline pages for an app's service worker, with no framework and no dependencies. The app
 * writes its own worker and hands it the events:
 *
 * ```ts
 * import { offlinePages } from 'netjes/service-worker';
 * const offline = offlinePages({ fallback: '/offline' });
 * self.addEventListener('install', (e) => offline.install(e));
 * self.addEventListener('activate', (e) => offline.activate(e));
 * self.addEventListener('fetch', (e) => { if (offline.handle(e)) return; });
 * self.addEventListener('message', (e) => offline.message(e));
 * ```
 *
 * The server says what may be stored: a page response of an endpoint marked `.AvailableOffline()` carries
 * `X-Netjes-Offline: 1`, and every page it renders carries `X-Netjes-Offline-Scope`, whose value names the visitor.
 * The worker keeps one visitor's pages in one cache whose name holds the scope and a random id,
 * `netjes-offline:<registration scope>:pages:<scope>:<id>`, and the name is all the state there is: deleting a
 * visitor's pages is one `caches.delete`, which the page can do by itself. A response is stored only in the cache that
 * existed, alone, when its request began, so nothing begun before a change of visitor or a clear is stored after it.
 * Its events are typed by their shape, so this module compiles under `lib: webworker` and `lib: dom` alike, and the
 * browser's `FetchEvent` and `ExtendableMessageEvent` fit them.
 */

/** The options of `offlinePages()`. */
export type OfflinePagesOptions = {
  /**
   * A page to show for a page load that has no stored copy while the network is down, written from the app's root
   * like a link (`/offline`). It is fetched without cookies when the worker installs, so it must show nothing personal,
   * and it survives a change of visitor.
   */
  fallback?: string | undefined;
  /** Milliseconds to wait for the network before a stored copy is shown, if there is one. Default 3000. */
  networkTimeout?: number | undefined;
  /** The app's base path, as `netjes({ basePath })` sets it (`/docs`). The worker takes only requests below it. */
  basePath?: string | undefined;
};

/** The part of an `ExtendableEvent` (install, activate) the worker uses. */
export type OfflineExtendableEvent = { waitUntil(promise: Promise<unknown>): void };

/** The part of a `FetchEvent` the worker uses. */
export type OfflineFetchEvent = OfflineExtendableEvent & {
  readonly request: Request;
  respondWith(response: Response | Promise<Response>): void;
};

/** The part of a `MessagePort` the worker answers on. */
export type OfflineMessagePort = { postMessage(message: unknown): void };

/** The part of an `ExtendableMessageEvent` the worker uses. */
export type OfflineMessageEvent = OfflineExtendableEvent & {
  readonly data: unknown;
  readonly ports: readonly OfflineMessagePort[];
};

/** What `offlinePages()` returns: a handler for each event, and the two actions a worker or a page can ask for. */
export type OfflinePages = {
  /** Stores the fallback page and its assets. */
  install(event: OfflineExtendableEvent): void;
  /** Drops the assets no stored page and not the fallback lists. */
  activate(event: OfflineExtendableEvent): void;
  /**
   * Answers the request when it is a page load, a payload request or a built asset below the base path, and returns
   * true; returns false, and leaves the request alone, for anything else.
   */
  handle(event: OfflineFetchEvent): boolean;
  /**
   * Handles `{ type: 'netjes:keep', urls }` and returns true, answering on the message's port with
   * `{ type: 'netjes:done' }` once the pages are stored or `{ type: 'netjes:failed' }`; returns false otherwise.
   */
  message(event: OfflineMessageEvent): boolean;
  /** Fetches and stores the document, the payload and the assets of each page. Fails when one cannot be stored. */
  keep(urls: string | readonly string[]): Promise<void>;
  /** Deletes every stored page (not the fallback, not the assets). */
  clear(): Promise<void>;
};

const DATA_HEADER = 'X-Netjes-Data';
const SERVER_TIME_HEADER = 'X-Netjes-Now';
const OFFLINE_HEADER = 'X-Netjes-Offline';
const SCOPE_HEADER = 'X-Netjes-Offline-Scope';
const STORED_AT_HEADER = 'X-Netjes-Stored-At';
/** The `Server-Timing` entry on a stored document the worker serves; the client entry reads it, pages are not told. */
const STORED_TIMING = 'netjes-stored';
/** The scope of a visitor the server could not identify unambiguously: nothing is stored under it. */
const UNKNOWN_SCOPE = 'unknown';
/** A scope the worker can put in a cache name; any other value counts as `unknown`. */
const SCOPE_VALUE = /^[A-Za-z0-9_-]{1,64}$/;
/** What follows `netjes-offline:<registration scope>:pages:` in a page cache's name: `<scope>:<32 hex digits>`. */
const PAGE_CACHE_REST = /^[A-Za-z0-9_-]{1,64}:[0-9a-f]{32}$/;

type PageKind = 'document' | 'payload';
/**
 * What handling a response did: stored it (in `cache`), left it unstored only because its request began before its
 * visitor's cache existed (`opened`: ask again), or nothing.
 */
type Settled = { outcome: 'stored'; cache: string; complete: boolean } | { outcome: 'opened' | 'none' };

/**
 * Offline pages for a service worker: network first, the stored copy when the network fails or is slower than
 * `networkTimeout`, then the fallback page for a page load, then a network error (so the client router keeps the page on
 * screen and reports the failure).
 */
export function offlinePages(options: OfflinePagesOptions = {}): OfflinePages {
  const host = globalThis as unknown as { registration?: { scope?: string }; location?: { origin?: string } };
  const basePath = normalizeBasePath(options.basePath ?? '');
  const scopeUrl = host.registration?.scope ?? `${host.location?.origin ?? ''}${basePath}/`;
  const origin = new URL(scopeUrl).origin;
  const prefix = `netjes-offline:${scopeUrl}`;
  const assetsCache = `${prefix}:assets`;
  const shellCache = `${prefix}:shell`;
  // One cache per visitor: `${pagesPrefix}<scope>:<id>`. The page's clearOffline() deletes by this prefix.
  const pagesPrefix = `${prefix}:pages:`;
  const lockName = `${prefix}:pages`;
  // Keys inside a page cache, under the registration's scope, so no page's own URL is ever one.
  const markKey = new URL('__netjes-offline/mark', scopeUrl).href;
  const keyPrefix = { document: new URL('__netjes-offline/document?url=', scopeUrl).href, payload: new URL('__netjes-offline/payload?url=', scopeUrl).href };
  const keyOf = (kind: PageKind, url: string) => keyPrefix[kind] + encodeURIComponent(url);
  const networkTimeout = options.networkTimeout ?? 3000;

  const pageUrl = (href: string): URL => {
    const url = new URL(withBasePath(href, basePath), scopeUrl);
    url.hash = '';
    return url;
  };
  const fallbackUrl = options.fallback === undefined ? undefined : pageUrl(options.fallback).href;

  const belowBase = (url: URL) =>
    url.origin === origin && (basePath === '' || url.pathname === basePath || url.pathname.startsWith(`${basePath}/`));
  // Files named as Vite names the files it builds: directly under /assets, with a content hash, asked for without a query.
  // The worker knows the name only, not where the file came from: a file the app put in public/assets under such a name
  // counts too, and is as public as the rest (fetched without cookies, never private or no-store). Anything else there
  // is left to the browser and never stored.
  const isAsset = (url: URL) =>
    url.search === '' && url.pathname.startsWith(`${basePath}/assets/`) && BUILT_ASSET.test(url.pathname.slice(basePath.length + '/assets/'.length));

  // Every step the worker's instances take on the page caches runs under one Web Lock, from its first call to its last:
  // an offline read (list, then read), a write (list, check, open, put), a change of visitor (delete, then create), a
  // recovery (delete every page cache, then trust them again), a clear, keep()'s last listing and the asset clean-up. So
  // no two of them interleave, in one instance or in two, and a storage failure falls before or after each, never in the
  // middle of one. Network requests run outside it. Without Web Locks no page is stored or served. The page's
  // clearOffline() takes no lock: it only deletes caches by name, and a page put into a cache it deleted meanwhile lands
  // where no name reaches it.
  const locks = () => (globalThis as unknown as { navigator?: { locks?: WebLocks } }).navigator?.locks;
  const exclusive = <T>(work: () => Promise<T>): Promise<T> => {
    const webLocks = locks();
    return webLocks ? webLocks.request(lockName, work) : work();
  };

  // Set, under the lock, when this instance could not list, create or delete a page cache: until it has deleted every
  // page cache it stores and serves nothing, since it cannot know whose pages are there. Every listing sets it when it
  // fails. Only a recovery, under the lock too, clears it.
  let broken = false;

  // A page cache by its whole name: the prefix, then a scope and an id and nothing else. A prefix alone would take the
  // caches of a nested app whose path goes on with `:pages:` (`/docs/:pages:x/` under `/docs/`).
  const isPageCache = (name: string) => name.startsWith(pagesPrefix) && PAGE_CACHE_REST.test(name.slice(pagesPrefix.length));
  const pageCaches = async () => {
    try {
      return (await caches.keys()).filter(isPageCache);
    } catch (error) {
      broken = true;
      throw error;
    }
  };
  const visitorOf = (name: string) => name.slice(pagesPrefix.length).split(':')[0];

  /** Deletes every page cache of this app until a listing shows none. The page's `clearOffline()` is this, without a lock. */
  async function deleteAll(): Promise<void> {
    for (;;) {
      const found = await pageCaches();
      if (found.length === 0) return;
      await deleteEach(found);
    }
  }

  /**
   * Deletes the named caches and fails when one delete failed, only once every delete has settled: the lock is held
   * until the last of them ends, so no other step runs while one is still on its way.
   */
  async function deleteEach(names: readonly string[]): Promise<void> {
    const results = await Promise.allSettled(names.map((name) => caches.delete(name)));
    const failed = results.find((result) => result.status === 'rejected');
    if (failed) throw failed.reason;
  }

  /** The page caches as a request begins, after a recovery if storage failed; `undefined` without Web Locks or on a failure. */
  async function began(): Promise<string[] | undefined> {
    if (!locks()) return undefined;
    return exclusive(async () => {
      try {
        if (broken) {
          await deleteAll();
          broken = false;
        }
        return await pageCaches();
      } catch {
        broken = true;
        return undefined;
      }
    });
  }

  /**
   * Handles the visitor of a response whose request began when the page caches were `start`, and stores it when it may.
   * Into the one cache there is, only when it is the one the request saw and holds the response's visitor, and only
   * while storage has not failed. Another visitor, no cache or several: when nothing changed since the request began,
   * every page cache is deleted and one is opened for the response's visitor, without storing the response. A storable
   * response that is not stored only because its request began before its visitor's cache existed (it opened that cache,
   * or another page did meanwhile) is `opened`: ask once more, unless a cache of that visitor existed as the request
   * began and was deleted on its way (a clear): such an answer is never asked for again. The answer to that second
   * request (`again`) is never `opened`, so it is not asked for a third time.
   */
  async function settle(kind: PageKind, url: string, response: Response, start: readonly string[] | undefined, again = false): Promise<Settled> {
    const visitor = scopeOf(response);
    const storable =
      visitor !== null &&
      visitor !== UNKNOWN_SCOPE &&
      response.status === 200 &&
      !response.redirected &&
      response.headers.get(OFFLINE_HEADER) === '1';
    if (visitor === null || start === undefined || !storable) void response.body?.cancel().catch(() => {});
    if (visitor === null || start === undefined) return { outcome: 'none' };
    // A streamed payload (Page.Defer) is stored once its last line arrived; read before the lock. A body that fails on
    // the way is not stored, but the visitor its headers name still counts.
    let body: ArrayBuffer | undefined;
    if (storable) {
      try {
        body = await response.arrayBuffer();
      } catch {
        body = undefined;
      }
    }
    const opened: Settled = { outcome: storable && !again ? 'opened' : 'none' };
    const settled = await exclusive(async (): Promise<Settled> => {
      try {
        const now = await pageCaches();
        const [only] = now;
        if (now.length === 1 && only !== undefined && visitorOf(only) === visitor) {
          if (body === undefined) return { outcome: 'none' };
          // Begun before this cache existed: it may be someone else's answer, and is not stored. Asked for once more only
          // when no cache of this visitor existed as it began: one that did is gone, deleted while the request was on its
          // way (by a clear), and nothing that overlapped a clear may lead to a stored page.
          if (!start.includes(only)) return start.some((name) => visitorOf(name) === visitor) ? { outcome: 'none' } : opened;
          // Begun while it was not the only cache: not stored.
          if (start.length !== 1) return { outcome: 'none' };
          // Storage failed since the request began: nothing is stored until it recovered, which deletes this cache.
          if (broken) return { outcome: 'none' };
          const cache = await caches.open(only);
          if (!(await cache.match(markKey))) {
            // Deleted since the listing: this open re-created it, empty. It is no one's.
            await caches.delete(only);
            return { outcome: 'none' };
          }
          try {
            await cache.put(keyOf(kind, url), stored(response, body));
          } catch {
            return { outcome: 'none' };
          }
          return { outcome: 'stored', cache: only, complete: true };
        }
        // The caches changed since the request began: a late answer, which changes nothing.
        if (!sameNames(now, start)) return { outcome: 'none' };
        await deleteEach(now);
        if (visitor === UNKNOWN_SCOPE) return { outcome: 'none' };
        const cache = await caches.open(`${pagesPrefix}${visitor}:${randomId()}`);
        await cache.put(markKey, new Response(''));
        return opened;
      } catch {
        broken = true;
        return { outcome: 'none' };
      }
    });
    if (settled.outcome === 'stored' && kind === 'document' && body !== undefined) {
      return { ...settled, complete: await keepAssets(url, new TextDecoder().decode(body)) };
    }
    return settled;
  }

  /** Asks the server for a page's document or payload, as a page load or the client router would. */
  function ask(kind: PageKind, url: string): Promise<Response> {
    const headers: Record<string, string> = kind === 'document' ? { Accept: 'text/html' } : { [DATA_HEADER]: '1', Accept: 'application/json' };
    return fetch(url, { headers, credentials: 'same-origin' });
  }

  /** A request of the worker's own: records the caches, asks, and handles the answer. */
  async function askAndSettle(kind: PageKind, url: string, again = false): Promise<Settled> {
    const start = await began();
    if (start === undefined) return { outcome: 'none' };
    return settle(kind, url, await ask(kind, url), start, again);
  }

  /** Stores the built assets a document lists, then drops those no stored document lists. */
  async function keepAssets(documentUrl: string, html: string): Promise<boolean> {
    const cache = await caches.open(assetsCache);
    const results = await Promise.all(
      assetsOf(html, documentUrl).map(async (url) => {
        if (await cache.match(url)) return true;
        try {
          // Built files are the same for everyone: fetched without cookies, and never one the server keeps private.
          const response = await fetch(url, { credentials: 'omit' });
          const cacheControl = (response.headers.get('Cache-Control') ?? '').toLowerCase();
          if (response.status !== 200 || response.redirected || /(^|[\s,])(private|no-store)([\s,=]|$)/.test(cacheControl)) {
            void response.body?.cancel().catch(() => {});
            return false;
          }
          await cache.put(url, response);
          return true;
        } catch {
          return false;
        }
      }),
    );
    await exclusive(dropUnlistedAssets);
    return results.every(Boolean);
  }

  function assetsOf(html: string, documentUrl: string): string[] {
    return listedAssets(html, documentUrl).filter((href) => {
      const url = new URL(href);
      return belowBase(url) && isAsset(url);
    });
  }

  /** The documents stored in the one page cache, with their URLs; none without Web Locks, or with no or several caches. */
  async function storedDocuments(): Promise<{ url: string; entry: Response }[]> {
    if (!locks()) return [];
    const [only, ...more] = await pageCaches();
    if (only === undefined || more.length > 0) return [];
    let cache: Cache;
    try {
      cache = await caches.open(only);
      if (!(await cache.match(markKey))) {
        await caches.delete(only);
        return [];
      }
    } catch (error) {
      broken = true;
      throw error;
    }
    const documents: { url: string; entry: Response }[] = [];
    for (const request of await cache.keys()) {
      if (!request.url.startsWith(keyPrefix.document)) continue;
      const entry = await cache.match(request);
      if (entry) documents.push({ url: decodeURIComponent(request.url.slice(keyPrefix.document.length)), entry });
    }
    return documents;
  }

  async function dropUnlistedAssets(): Promise<void> {
    const listed = new Set<string>();
    const documents = await storedDocuments();
    const shell = await caches.open(shellCache);
    for (const request of await shell.keys()) {
      const entry = await shell.match(request);
      if (entry) documents.push({ url: request.url, entry });
    }
    for (const { url, entry } of documents) for (const asset of assetsOf(await entry.text(), url)) listed.add(asset);
    const assets = await caches.open(assetsCache);
    for (const request of await assets.keys()) {
      if (!listed.has(request.url)) await assets.delete(request);
    }
  }

  /** The stored copy of a page: only with Web Locks, while storage works, and from the one page cache there is. */
  async function storedCopy(kind: PageKind, url: string): Promise<Response | undefined> {
    if (!locks()) return undefined;
    return exclusive(async () => {
      if (broken) return undefined;
      const [only, ...more] = await pageCaches();
      if (only === undefined || more.length > 0) return undefined;
      const entry = await caches.match(keyOf(kind, url), { cacheName: only, ignoreVary: true });
      if (!entry) return undefined;
      return kind === 'document' ? markStored(entry) : entry;
    });
  }

  async function fallback(): Promise<Response | undefined> {
    if (fallbackUrl === undefined) return undefined;
    const entry = await caches.match(fallbackUrl, { cacheName: shellCache, ignoreVary: true });
    return entry && markStored(entry);
  }

  function servePage(kind: PageKind, request: Request): { response: Promise<Response>; background: Promise<unknown> } {
    const url = withoutHash(request.url);
    // The page caches when the request began: its answer is stored only in the one it saw.
    const fromNetwork = began().then(async (start) => {
      const response = await fetch(request);
      return { response, copy: start === undefined ? undefined : response.clone(), start };
    });
    const background = fromNetwork
      .then(async ({ copy, start }) => {
        if (copy === undefined) return;
        // A marked page begun before its visitor's cache existed is not stored (after a sign-in, a clear or a first
        // visit, whichever page opened the cache): ask for it once more, so the page the visitor opened is there offline.
        if ((await settle(kind, url, copy, start)).outcome === 'opened') await askAndSettle(kind, url, true);
      })
      .catch(() => undefined);
    const offline = async () => (await quietly(storedCopy(kind, url))) ?? (kind === 'document' ? await quietly(fallback()) : undefined) ?? Response.error();
    const response = (async () => {
      let first: Awaited<typeof fromNetwork> | typeof TIMED_OUT;
      try {
        first = await withTimeout(fromNetwork, networkTimeout);
      } catch {
        return offline();
      }
      if (first !== TIMED_OUT) return first.response;
      const copy = await quietly(storedCopy(kind, url));
      if (!copy) {
        try {
          return (await fromNetwork).response;
        } catch {
          return offline();
        }
      }
      // The page gets the stored copy; the network's answer is only stored.
      void fromNetwork.then(({ response: late }) => late.body?.cancel()).catch(() => {});
      return copy;
    })();
    return { response, background };
  }

  async function serveAsset(request: Request): Promise<Response> {
    const copy = await quietly(caches.match(withoutHash(request.url), { cacheName: assetsCache, ignoreVary: true }));
    if (copy) return copy;
    try {
      // Built files are the same for everyone: never with the visitor's cookies, as when they are stored.
      return await fetch(request, { credentials: 'omit' });
    } catch {
      return Response.error();
    }
  }

  async function keep(urls: string | readonly string[]): Promise<void> {
    const pages = (typeof urls === 'string' ? [urls] : [...urls]).map(pageUrl);
    const outside = pages.find((url) => !belowBase(url));
    if (outside) throw new Error(`netjes: ${outside.href} is not a page of this app`);
    if (!locks()) throw new Error('netjes: this browser has no Web Locks, so the worker stores no pages');
    // One request after the other. The first answer, when it was not stored only because it began before its visitor's
    // cache existed, is asked for once more. After that every page must land in that one cache (one that finds it gone
    // fails the batch, unasked), and it must still be the only one at the end.
    let cache: string | undefined;
    for (const url of pages) {
      for (const kind of ['document', 'payload'] as const) {
        let settled: Settled;
        try {
          settled = await askAndSettle(kind, url.href);
          if (settled.outcome === 'opened' && cache === undefined) settled = await askAndSettle(kind, url.href, true);
        } catch (error) {
          throw new Error(`netjes: could not keep ${url.href} offline: the network failed`, { cause: error });
        }
        if (settled.outcome !== 'stored' || !settled.complete || (cache !== undefined && settled.cache !== cache)) {
          throw new Error(`netjes: could not keep ${url.href} offline: the server did not mark it, its assets failed, the visitor changed or the pages were cleared`);
        }
        cache = settled.cache;
      }
    }
    const now = await exclusive(pageCaches);
    if (cache !== undefined && (now.length !== 1 || now[0] !== cache)) throw new Error('netjes: the stored pages were dropped while keeping them');
  }

  async function clear(): Promise<void> {
    await exclusive(async () => {
      try {
        await deleteAll();
      } catch (error) {
        broken = true;
        throw error;
      }
    });
  }

  async function installShell(): Promise<void> {
    if (fallbackUrl === undefined) return;
    // Without cookies: the fallback is shown to whoever is offline, also after a sign-out.
    const response = await fetch(fallbackUrl, { credentials: 'omit' });
    if (response.status !== 200 || response.redirected) {
      throw new Error(`netjes: the offline fallback ${fallbackUrl} answered ${response.status}${response.redirected ? ' after a redirect' : ''}; it must be a page anyone can see`);
    }
    const html = await response.clone().text();
    await (await caches.open(shellCache)).put(fallbackUrl, response);
    if (!(await keepAssets(fallbackUrl, html))) throw new Error(`netjes: could not store the assets of the offline fallback ${fallbackUrl}`);
  }

  return {
    install(event) {
      event.waitUntil(installShell());
    },
    activate(event) {
      event.waitUntil(exclusive(dropUnlistedAssets));
    },
    handle(event) {
      const { request } = event;
      if (request.method !== 'GET') return false;
      const url = new URL(request.url);
      if (!belowBase(url)) return false;
      if ((request.headers.get('Accept') ?? '').toLowerCase().includes('text/event-stream')) return false;
      if (isAsset(url)) {
        event.respondWith(serveAsset(request));
        return true;
      }
      const kind: PageKind | undefined = request.headers.has(DATA_HEADER) ? 'payload' : request.mode === 'navigate' ? 'document' : undefined;
      if (!kind) return false;
      const { response, background } = servePage(kind, request);
      event.respondWith(response);
      event.waitUntil(background);
      return true;
    },
    message(event) {
      const data = event.data;
      if (typeof data !== 'object' || data === null) return false;
      const { type, urls } = data as { type?: unknown; urls?: unknown };
      if (type !== 'netjes:keep' || !Array.isArray(urls) || !urls.every((url) => typeof url === 'string')) return false;
      const port = event.ports[0];
      event.waitUntil(
        keep(urls).then(
          () => port?.postMessage({ type: 'netjes:done' }),
          () => port?.postMessage({ type: 'netjes:failed' }),
        ),
      );
      return true;
    },
    keep,
    clear,
  };
}

/** A file name Vite gives a built file: a name, `-` or `.`, a content hash, and an extension of the kinds it emits. */
const BUILT_ASSET = /^[^/%]+[-.][A-Za-z0-9_-]{8,}\.(?:m?js|css|woff2?|ttf|otf|eot|svg|png|jpe?g|gif|webp|avif|ico|wasm)$/;

/** The part of the Web Locks API the worker uses. */
type WebLocks = { request<T>(name: string, callback: () => Promise<T>): Promise<T> };

/** The promise's value, or `undefined` when it fails. */
function quietly<T>(promise: Promise<T>): Promise<T | undefined> {
  return promise.catch(() => undefined);
}

const TIMED_OUT = Symbol('timed out');

function withTimeout<T>(promise: Promise<T>, ms: number): Promise<T | typeof TIMED_OUT> {
  if (!(ms > 0) || !Number.isFinite(ms)) return promise;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise<typeof TIMED_OUT>((resolve) => {
    timer = setTimeout(() => resolve(TIMED_OUT), ms);
  });
  return Promise.race([promise, timeout]).finally(() => clearTimeout(timer));
}

/** The visitor a response names: `null` without the header, `unknown` for a value that cannot be one. */
function scopeOf(response: Response): string | null {
  const value = response.headers.get(SCOPE_HEADER);
  if (value === null) return null;
  return SCOPE_VALUE.test(value) ? value : UNKNOWN_SCOPE;
}

/** The copy the worker keeps: without the server's clock, with the time it was stored. */
function stored(response: Response, body: ArrayBuffer): Response {
  const headers = new Headers(response.headers);
  headers.delete(SERVER_TIME_HEADER);
  headers.set(STORED_AT_HEADER, String(Date.now()));
  return new Response(body, { status: response.status, statusText: response.statusText, headers });
}

/** Whether two listings name the same caches. */
function sameNames(a: readonly string[], b: readonly string[]): boolean {
  return a.length === b.length && a.every((name) => b.includes(name));
}

/** 128 random bits as 32 hexadecimal digits: a cache name is never used twice. */
function randomId(): string {
  return [...crypto.getRandomValues(new Uint8Array(16))].map((byte) => byte.toString(16).padStart(2, '0')).join('');
}

function markStored(entry: Response): Response {
  const headers = new Headers(entry.headers);
  headers.append('Server-Timing', STORED_TIMING);
  return new Response(entry.body, { status: entry.status, statusText: entry.statusText, headers });
}

function withoutHash(href: string): string {
  const url = new URL(href);
  url.hash = '';
  return url.href;
}

function normalizeBasePath(basePath: string): string {
  const trimmed = basePath.replace(/\/+$/, '');
  return trimmed === '' ? '' : trimmed.startsWith('/') ? trimmed : `/${trimmed}`;
}

/** The base path in front of a path written from the app's root, as the router's links do it. */
function withBasePath(href: string, basePath: string): string {
  if (!basePath || !href.startsWith('/') || href.startsWith('//') || href.startsWith('/\\')) return href;
  const alreadyThere = href === basePath || href.startsWith(`${basePath}/`) || href.startsWith(`${basePath}?`) || href.startsWith(`${basePath}#`);
  return alreadyThere ? href : basePath + href;
}

/** The stylesheets, module preloads and scripts a document's markup lists, as absolute URLs without a hash. */
function listedAssets(html: string, documentUrl: string): string[] {
  const found = new Set<string>();
  for (const tag of html.matchAll(/<(link|script)\b([^>]*)>/gi)) {
    const attributes = new Map<string, string>();
    for (const attribute of (tag[2] ?? '').matchAll(/([^\s"'=<>/]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?/g)) {
      const name = attribute[1]?.toLowerCase();
      if (name && !attributes.has(name)) attributes.set(name, attribute[2] ?? attribute[3] ?? attribute[4] ?? '');
    }
    let href: string | undefined;
    if (tag[1]?.toLowerCase() === 'link') {
      const rel = (attributes.get('rel') ?? '').toLowerCase().split(/\s+/);
      if (rel.includes('stylesheet') || rel.includes('modulepreload')) href = attributes.get('href');
    } else {
      href = attributes.get('src');
    }
    if (!href) continue;
    try {
      found.add(withoutHash(new URL(decodeEntities(href), documentUrl).href));
    } catch {
      // Not a URL: nothing to store.
    }
  }
  return [...found];
}

function decodeEntities(text: string): string {
  return text.replace(/&(#x[0-9a-f]+|#\d+|amp|quot|apos|lt|gt);/gi, (entity, name: string) => {
    const lower = name.toLowerCase();
    if (lower.startsWith('#x')) return String.fromCodePoint(Number.parseInt(lower.slice(2), 16));
    if (lower.startsWith('#')) return String.fromCodePoint(Number.parseInt(lower.slice(1), 10));
    return { amp: '&', quot: '"', apos: "'", lt: '<', gt: '>' }[lower] ?? entity;
  });
}
