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
 * `X-Netjes-Offline: 1`, and every page response carries `X-Netjes-Offline-Scope`, whose value names the visitor.
 * The worker keeps documents and payloads in caches of their own (the Cache API keeps one entry per URL, whatever
 * `Vary` says), drops every stored page when the scope changes, and never stores a response whose request began before
 * the last change (a generation counter it persists). Its events are typed by their shape, so this module compiles
 * under `lib: webworker` and `lib: dom` alike, and the browser's `FetchEvent` and `ExtendableMessageEvent` fit them.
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
  /**
   * The prefix of the worker's cache names. Default `netjes-offline:` and the registration's scope. The state entry
   * (`OfflineState`) lists the caches that hold pages, so code in the page can clear them whatever the prefix.
   */
  cacheName?: string | undefined;
};

/**
 * The worker's state, stored as JSON in the cache `<prefix>:state` under the key `__netjes-offline-state` resolved
 * against the registration's scope (`https://example.com/docs/__netjes-offline-state`). The worker writes it when it
 * activates and before the first request it takes, so it exists before any page can be stored. The worker changes it,
 * and the stored pages, only under the Web Lock named like that cache, `<prefix>:state`.
 *
 * Code in the page that clears the stored pages (after the worker did not answer) finds the entry in every cache whose
 * name ends in `:state` and that holds that key, and for each: takes the Web Lock with the cache's name; reads the
 * entry again; writes it back with the same `scope` and `caches`, a `generation` no one wrote before (a random safe
 * integer other than 0 and the one there), `changedAt` set to `Date.now()` and `dropping: true`; deletes the caches
 * `caches` lists; writes it once more with `dropping: false`; and only then releases the lock. A page that does not take
 * the lock can lose to a store under way. In a browser without Web Locks the worker stores and serves no pages.
 */
export type OfflineState = {
  /** The visitor the stored pages belong to (`X-Netjes-Offline-Scope`), or `null` when none is recorded. */
  scope: string | null;
  /** Changed, to a value no one wrote before, on every change of scope and every clear. */
  generation: number;
  /** The names of the caches that hold the visitor's pages: the documents and the payloads. */
  caches: string[];
  /** When `generation` last changed, in Unix milliseconds (`Date.now()`). */
  changedAt: number;
  /**
   * True from the moment a change is written until the caches in `caches` are deleted. While it is true no stored page
   * is shown, and the next writer that takes the lock deletes them and sets it to false.
   */
  dropping: boolean;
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

/** What `offlinePages()` returns: a handler for each event, and the two actions the page can ask for. */
export type OfflinePages = {
  /** Stores the fallback page and its assets. */
  install(event: OfflineExtendableEvent): void;
  /** Drops stored pages of another visitor and the assets no stored page lists. */
  activate(event: OfflineExtendableEvent): void;
  /**
   * Answers the request when it is a page load, a payload request or a built asset below the base path, and returns
   * true; returns false, and leaves the request alone, for anything else.
   */
  handle(event: OfflineFetchEvent): boolean;
  /**
   * Handles `{ type: 'netjes:keep', urls }` and `{ type: 'netjes:clear' }` and returns true, answering on the message's
   * port with `{ type: 'netjes:done', generation }` once done or `{ type: 'netjes:failed' }`; returns false otherwise.
   */
  message(event: OfflineMessageEvent): boolean;
  /** Fetches and stores the document, the payload and the assets of each page. Fails when one cannot be stored. */
  keep(urls: string | readonly string[]): Promise<number>;
  /** Deletes every stored page (not the fallback). Resolves with the new generation. */
  clear(): Promise<number>;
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

type PageKind = 'documents' | 'payloads';
/** The state as the worker reads it: `OfflineState` without the cache names, and whether an entry exists. */
type State = { scope: string | null; generation: number; changedAt: number | undefined; dropping: boolean; exists: boolean };

/** The path below which the worker's state entry lives, under the registration's scope. */
const OFFLINE_STATE_PATH = '__netjes-offline-state';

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
  const prefix = options.cacheName ?? `netjes-offline:${scopeUrl}`;
  const names = {
    documents: `${prefix}:documents`,
    payloads: `${prefix}:payloads`,
    assets: `${prefix}:assets`,
    shell: `${prefix}:shell`,
    state: `${prefix}:state`,
  } as const;
  const stateKey = new URL(OFFLINE_STATE_PATH, scopeUrl).href;
  const networkTimeout = options.networkTimeout ?? 3000;

  const pageUrl = (href: string): URL => {
    const url = new URL(withBasePath(href, basePath), scopeUrl);
    url.hash = '';
    return url;
  };
  const fallbackUrl = options.fallback === undefined ? undefined : pageUrl(options.fallback).href;

  const belowBase = (url: URL) =>
    url.origin === origin && (basePath === '' || url.pathname === basePath || url.pathname.startsWith(`${basePath}/`));
  // Only the files Vite builds: directly under /assets, named with their content hash, and asked for without a query.
  // Anything else there (a file the app put in public/assets, say) is left to the browser and never stored.
  const isAsset = (url: URL) =>
    url.search === '' && url.pathname.startsWith(`${basePath}/assets/`) && BUILT_ASSET.test(url.pathname.slice(basePath.length + '/assets/'.length));

  // Every change of the state and of the stored pages runs under a Web Lock named like the state cache, one at a time
  // across every instance of the worker and the code in pages that takes the same lock, as `OfflineState` asks. The
  // Cache API has no way to read and write in one step, so without Web Locks another writer could clear between a read
  // and a write: the worker then stores and serves no pages, and only clear() writes the state. Every change writes a
  // generation no one wrote before.
  let chain: Promise<unknown> = Promise.resolve();
  const webLocks = () => (globalThis as unknown as { navigator?: { locks?: WebLocks } }).navigator?.locks;
  function serial<T>(work: () => Promise<T>): Promise<T> {
    const locked = () => {
      const locks = webLocks();
      return locks ? locks.request(names.state, work) : work();
    };
    const run = chain.then(locked, locked);
    chain = run.catch(() => {});
    return run;
  }

  // The last generation this instance read or wrote, and the visitors it saw in responses but could not record (storage
  // failed), each with the generation and the time its request began in. While one is pending, no stored page is
  // shown: they may be someone else's.
  let known: number | undefined;
  const pending = new Map<string, Seen>();
  const see = (scope: string, generation: number | undefined, startedAt: number) => {
    const key = `${generation ?? ''} ${scope}`;
    const before = pending.get(key);
    pending.set(key, { scope, generation, startedAt: Math.max(startedAt, before?.startedAt ?? startedAt) });
  };

  async function readState(): Promise<State> {
    const entry = await (await caches.open(names.state)).match(stateKey);
    let state: State = { scope: null, generation: 0, changedAt: undefined, dropping: false, exists: false };
    if (entry) {
      try {
        const value: unknown = await entry.json();
        if (isState(value)) state = { scope: value.scope, generation: value.generation, changedAt: value.changedAt, dropping: value.dropping === true, exists: true };
      } catch {
        // An unreadable entry counts as none.
      }
    }
    known = state.generation;
    return state;
  }

  async function writeState(state: State): Promise<void> {
    const entry: OfflineState = {
      scope: state.scope,
      generation: state.generation,
      caches: [names.documents, names.payloads],
      changedAt: state.changedAt ?? Date.now(),
      dropping: state.dropping,
    };
    await (await caches.open(names.state)).put(stateKey, new Response(JSON.stringify(entry), { headers: { 'Content-Type': 'application/json' } }));
    known = state.generation;
  }

  async function dropPages(): Promise<void> {
    await caches.delete(names.documents);
    await caches.delete(names.payloads);
  }

  /** Finishes a change whose pages were not all deleted yet (by this worker, another one or the page); under the lock. */
  async function tidy(current: State): Promise<State> {
    if (!current.dropping) return current;
    await dropPages();
    const done = { ...current, dropping: false };
    await writeState(done);
    return done;
  }

  /**
   * Writes a new generation with `scope`, marked as still dropping, deletes every stored page, then writes that the
   * pages are gone; under the lock. The mark makes every instance show no stored page and finish the delete when it
   * failed halfway.
   */
  async function changeScope(current: State, scope: string | null): Promise<State> {
    const next: State = { scope, generation: nextGeneration(current.generation), changedAt: Date.now(), dropping: true, exists: true };
    await writeState(next);
    return tidy(next);
  }

  /**
   * The generation a request begins in. Writes the state when there is none yet, so a clear by the page always finds
   * an entry to change, and finishes a change that is still dropping.
   */
  async function begin(): Promise<number> {
    const state = await readState();
    if (state.exists && !state.dropping) return state.generation;
    return serial(async () => {
      const current = await readState();
      if (!current.exists) {
        const first: State = { scope: null, generation: nextGeneration(0), changedAt: Date.now(), dropping: false, exists: true };
        await writeState(first);
        return first.generation;
      }
      return (await tidy(current)).generation;
    });
  }

  /**
   * Records the visitors responses showed while storage failed, once storage works. A response whose request began
   * before the last change (in another generation, or, when this instance knew no generation then, earlier than the
   * state's `changedAt`) is too late to count, and changes nothing. Of the others, one visitor other than the recorded
   * one becomes the scope; two or more (a sign-out, and a late answer for the visitor before) leave no scope at all.
   */
  async function settle(): Promise<void> {
    if (pending.size === 0 || !webLocks()) return;
    await serial(async () => {
      const seen = [...pending];
      if (seen.length === 0) return;
      const current = await tidy(await readState());
      const counted = new Set<string>();
      for (const [, s] of seen) {
        const counts = s.generation === undefined ? current.changedAt === undefined || current.changedAt <= s.startedAt : s.generation === current.generation;
        if (counts) counted.add(s.scope);
      }
      if ([...counted].some((scope) => scope !== current.scope)) await changeScope(current, counted.size === 1 ? ([...counted][0] ?? null) : null);
      for (const [key] of seen) pending.delete(key);
    });
  }

  /**
   * Handles the scope of a response begun in `generation` and stores it when the server marked it. Resolves with the
   * generation the state holds after the response (another one when the response changed the scope) and whether it
   * stored the response and, for a document, the assets it lists; with `undefined` when the response began before a
   * change or a clear. With `sameScope`, a response that changes the scope still drops the stored pages, but is not
   * stored itself.
   */
  async function store(
    kind: PageKind,
    key: string,
    response: Response,
    generation: number,
    startedAt: number,
    sameScope = false,
  ): Promise<{ generation: number; stored: boolean } | undefined> {
    const scope = response.headers.get(SCOPE_HEADER);
    let handled: { state: State; changed: boolean } | undefined;
    try {
      handled = await serial(async () => {
        const current = await tidy(await readState());
        // Begun before the last change of visitor or the last clear: it may belong to the visitor before.
        if (current.generation !== generation) return undefined;
        if (scope !== null && scope !== current.scope) return { state: await changeScope(current, scope), changed: true };
        return { state: current, changed: false };
      });
    } catch (error) {
      // The scope could not be recorded: show no stored page until it is.
      if (scope !== null) see(scope, generation, startedAt);
      throw error;
    }
    if (handled === undefined) {
      void response.body?.cancel().catch(() => {});
      return undefined;
    }
    const { state } = handled;
    const storable =
      !(sameScope && handled.changed) &&
      response.status === 200 &&
      !response.redirected &&
      response.headers.get(OFFLINE_HEADER) === '1' &&
      scope !== null &&
      scope !== UNKNOWN_SCOPE;
    if (!storable) {
      void response.body?.cancel().catch(() => {});
      return { generation: state.generation, stored: false };
    }
    // A streamed payload (Page.Defer) is stored once its last line arrived.
    const body = await response.arrayBuffer();
    const headers = new Headers(response.headers);
    headers.delete(SERVER_TIME_HEADER);
    headers.set(STORED_AT_HEADER, String(Date.now()));
    const stored = await serial(async () => {
      const current = await readState();
      if (current.generation !== state.generation || current.scope !== scope) return false;
      await (await caches.open(names[kind])).put(key, new Response(body, { status: response.status, statusText: response.statusText, headers }));
      return true;
    });
    const complete = stored && (kind !== 'documents' || (await keepAssets(key, new TextDecoder().decode(body))));
    return { generation: state.generation, stored: complete };
  }

  /** Stores the built assets a document lists, then drops those no stored document lists. */
  async function keepAssets(documentUrl: string, html: string): Promise<boolean> {
    const cache = await caches.open(names.assets);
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
    await serial(dropUnlistedAssets);
    return results.every(Boolean);
  }

  function assetsOf(html: string, documentUrl: string): string[] {
    return listedAssets(html, documentUrl).filter((href) => {
      const url = new URL(href);
      return belowBase(url) && isAsset(url);
    });
  }

  async function dropUnlistedAssets(): Promise<void> {
    const listed = new Set<string>();
    for (const name of [names.documents, names.shell]) {
      const cache = await caches.open(name);
      for (const request of await cache.keys()) {
        const entry = await cache.match(request);
        if (entry) for (const url of assetsOf(await entry.text(), request.url)) listed.add(url);
      }
    }
    const assets = await caches.open(names.assets);
    for (const request of await assets.keys()) {
      if (!listed.has(request.url)) await assets.delete(request);
    }
  }

  async function dropOtherScopes(): Promise<void> {
    const { scope } = await readState();
    for (const name of [names.documents, names.payloads]) {
      const cache = await caches.open(name);
      for (const request of await cache.keys()) {
        const entry = await cache.match(request);
        if (!entry || scope === null || entry.headers.get(SCOPE_HEADER) !== scope) await cache.delete(request);
      }
    }
  }

  /** The stored copy of a page, served only under the scope it was stored with, and only with Web Locks. */
  async function storedCopy(kind: PageKind, key: string): Promise<Response | undefined> {
    if (!webLocks()) return undefined;
    await quietly(settle());
    if (pending.size > 0) return undefined;
    const entry = await (await caches.open(names[kind])).match(key, { ignoreVary: true });
    if (!entry) return undefined;
    const { scope, dropping } = await readState();
    if (dropping) {
      // A change whose pages are not all deleted yet: finish it, and show nothing meanwhile.
      await quietly(serial(async () => tidy(await readState())));
      return undefined;
    }
    if (scope === null || entry.headers.get(SCOPE_HEADER) !== scope) return undefined;
    return kind === 'documents' ? markStored(entry) : entry;
  }

  async function fallback(): Promise<Response | undefined> {
    if (fallbackUrl === undefined) return undefined;
    const entry = await (await caches.open(names.shell)).match(fallbackUrl, { ignoreVary: true });
    return entry && markStored(entry);
  }

  function servePage(kind: PageKind, request: Request): { response: Promise<Response>; background: Promise<unknown> } {
    const key = withoutHash(request.url);
    const startedAt = Date.now();
    // The generation when the request began: a response to it is stored only if no change came meanwhile. Storage
    // that fails leaves the page to the network, with nothing stored.
    const started = (async () => {
      if (!webLocks()) return undefined;
      await quietly(settle());
      try {
        return await begin();
      } catch {
        return undefined;
      }
    })();
    // What this instance knew when the request began, for a scope it cannot record now.
    const knownAtStart = started.then((generation) => generation ?? known);
    const fromNetwork = started.then(async (generation) => {
      const response = await fetch(request);
      return { response, copy: generation === undefined ? undefined : response.clone(), generation };
    });
    const background = fromNetwork
      .then(async ({ response, copy, generation }): Promise<unknown> => {
        if (copy && generation !== undefined) return store(kind, key, copy, generation, startedAt);
        const scope = response.headers.get(SCOPE_HEADER);
        if (scope === null || !webLocks()) return undefined;
        see(scope, await knownAtStart, startedAt);
        return settle();
      })
      .catch(() => undefined);
    const offline = async () => (await quietly(storedCopy(kind, key))) ?? (kind === 'documents' ? await quietly(fallback()) : undefined) ?? Response.error();
    const response = (async () => {
      let first: Awaited<typeof fromNetwork> | typeof TIMED_OUT;
      try {
        first = await withTimeout(fromNetwork, networkTimeout);
      } catch {
        return offline();
      }
      if (first !== TIMED_OUT) return first.response;
      const stored = await quietly(storedCopy(kind, key));
      if (!stored) {
        try {
          return (await fromNetwork).response;
        } catch {
          return offline();
        }
      }
      // The page gets the stored copy; the network's answer is only stored.
      void fromNetwork.then(({ response: late }) => late.body?.cancel()).catch(() => {});
      return stored;
    })();
    return { response, background };
  }

  async function serveAsset(request: Request): Promise<Response> {
    const stored = await quietly((async () => (await caches.open(names.assets)).match(withoutHash(request.url), { ignoreVary: true }))());
    if (stored) return stored;
    try {
      return await fetch(request);
    } catch {
      return Response.error();
    }
  }

  async function keep(urls: string | readonly string[]): Promise<number> {
    const pages = (typeof urls === 'string' ? [urls] : [...urls]).map(pageUrl);
    const outside = pages.find((url) => !belowBase(url));
    if (outside) throw new Error(`netjes: ${outside.href} is not a page of this app`);
    if (!webLocks()) throw new Error('netjes: this browser has no Web Locks, so the worker stores no pages');
    // One request after the other. The first response may change the scope (the first page a worker sees, or a visitor
    // it had not seen yet); after it, any change, by a response or a clear, fails the batch.
    let generation = await begin();
    let first = true;
    for (const url of pages) {
      for (const [kind, headers] of [
        ['documents', { Accept: 'text/html' }],
        ['payloads', { [DATA_HEADER]: '1', Accept: 'application/json' }],
      ] as const) {
        let response: Response;
        try {
          response = await fetch(url.href, { headers, credentials: 'same-origin' });
        } catch (error) {
          throw new Error(`netjes: could not keep ${url.href} offline: the network failed`, { cause: error });
        }
        const result = await store(kind, url.href, response, generation, Date.now(), !first);
        if (!result?.stored) {
          throw new Error(`netjes: could not keep ${url.href} offline: the server did not mark it, its assets failed, or the visitor changed`);
        }
        generation = result.generation;
        first = false;
      }
    }
    // After any change this worker queued meanwhile, such as a clear while the last page was being stored.
    if ((await serial(readState)).generation !== generation) throw new Error('netjes: the stored pages were dropped while keeping them');
    return generation;
  }

  function clear(): Promise<number> {
    return serial(async () => {
      const current = await readState();
      return (await changeScope(current, current.scope)).generation;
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
    await (await caches.open(names.shell)).put(fallbackUrl, response);
    if (!(await keepAssets(fallbackUrl, html))) throw new Error(`netjes: could not store the assets of the offline fallback ${fallbackUrl}`);
  }

  return {
    install(event) {
      event.waitUntil(installShell());
    },
    activate(event) {
      event.waitUntil(
        serial(async () => {
          // Without Web Locks no page is served, so none is kept.
          if (webLocks()) {
            const current = await readState();
            // The state is there before any request, for a clear by the page to find.
            if (!current.exists) await writeState({ scope: null, generation: nextGeneration(0), changedAt: Date.now(), dropping: false, exists: true });
            else await tidy(current);
            await dropOtherScopes();
          } else {
            await dropPages();
          }
          await dropUnlistedAssets();
        }),
      );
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
      const kind: PageKind | undefined = request.headers.has(DATA_HEADER) ? 'payloads' : request.mode === 'navigate' ? 'documents' : undefined;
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
      let work: () => Promise<number>;
      if (type === 'netjes:clear') work = clear;
      else if (type === 'netjes:keep' && Array.isArray(urls) && urls.every((url) => typeof url === 'string')) work = () => keep(urls);
      else return false;
      const port = event.ports[0];
      event.waitUntil(
        work().then(
          (generation) => port?.postMessage({ type: 'netjes:done', generation }),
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

/** A visitor a response showed, the generation its request began in (`undefined`: not known) and when it began. */
type Seen = { scope: string; generation: number | undefined; startedAt: number };

/** The part of the Web Locks API the worker uses. */
type WebLocks = { request<T>(name: string, callback: () => Promise<T>): Promise<T> };

/** A generation no writer used before: a random safe integer other than the current one and the initial 0. */
function nextGeneration(current: number): number {
  const words = new Uint32Array(2);
  for (;;) {
    crypto.getRandomValues(words);
    const generation = ((words[0] ?? 0) & 0x1fffff) * 2 ** 32 + (words[1] ?? 0);
    if (generation !== current && generation !== 0) return generation;
  }
}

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

function isState(value: unknown): value is Pick<OfflineState, 'scope' | 'generation'> & { changedAt?: number; dropping?: boolean } {
  if (typeof value !== 'object' || value === null) return false;
  const { scope, generation, changedAt, dropping } = value as { scope?: unknown; generation?: unknown; changedAt?: unknown; dropping?: unknown };
  return (
    (scope === null || typeof scope === 'string') &&
    typeof generation === 'number' &&
    Number.isSafeInteger(generation) &&
    generation >= 0 &&
    (changedAt === undefined || (typeof changedAt === 'number' && Number.isFinite(changedAt))) &&
    (dropping === undefined || typeof dropping === 'boolean')
  );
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
