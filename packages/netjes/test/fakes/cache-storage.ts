/**
 * The Cache API as a service worker sees it, kept in memory. Like the browser's, a cache keeps one entry per URL: `put`
 * replaces whatever was stored for the request's URL, whatever its headers, so a worker that keeps a document and a
 * payload of one URL under one key loses one of them. `match` ignores `Vary`, as the worker asks it to.
 *
 * It follows only what the Cache API promises (and nothing a browser happens to do besides):
 * - `delete(name)` removes the name. A `FakeCache` opened before keeps working, but nothing reaches it by that name
 *   again: a `put` through it lands in a cache no one can find.
 * - `open(name)` creates an empty cache when the name is absent; `keys()` and `match(request, { cacheName })` never do.
 * - Each call is one step; no two calls are one step together.
 */
type Entry = { status: number; statusText: string; headers: [string, string][]; body: ArrayBuffer };

const keyOf = (request: RequestInfo | URL) => {
  const url = new URL(typeof request === 'string' || request instanceof URL ? request : request.url);
  url.hash = '';
  return url.href;
};

/** What a write changed: a cache created (`create`), an entry of a cache (`put`, `delete`) or a whole cache (`drop`). */
export type Write = { op: 'create' | 'put' | 'delete' | 'drop'; cache: string };

/** The calls a test can make fail once: listing, opening, deleting a cache, and storing an entry. */
export type Failing = 'keys' | 'open' | 'delete' | 'put';

export class FakeCache {
  readonly entries = new Map<string, Entry>();
  readonly name: string;
  private readonly storage: FakeCacheStorage;

  constructor(name: string, storage: FakeCacheStorage) {
    this.name = name;
    this.storage = storage;
  }

  async put(request: RequestInfo | URL, response: Response): Promise<void> {
    if (response.bodyUsed) throw new TypeError('FakeCache.put: the response body is already used');
    // The browser reads the whole body before the entry exists; a body that never ends never stores.
    const body = await response.arrayBuffer();
    await this.storage.before('put', this.name, keyOf(request));
    this.storage.fail('put');
    this.storage.onWrite({ op: 'put', cache: this.name });
    this.entries.set(keyOf(request), { status: response.status, statusText: response.statusText, headers: [...response.headers], body });
  }

  async match(request: RequestInfo | URL, _options?: CacheQueryOptions): Promise<Response | undefined> {
    const entry = this.entries.get(keyOf(request));
    if (!entry) return undefined;
    return new Response(entry.body.slice(0), { status: entry.status, statusText: entry.statusText, headers: entry.headers });
  }

  async delete(request: RequestInfo | URL, _options?: CacheQueryOptions): Promise<boolean> {
    this.storage.onWrite({ op: 'delete', cache: this.name });
    return this.entries.delete(keyOf(request));
  }

  async keys(): Promise<readonly Request[]> {
    return [...this.entries.keys()].map((url) => new Request(url));
  }
}

export class FakeCacheStorage {
  readonly caches = new Map<string, FakeCache>();
  /** Set to make every call fail, as a browser does when storage is unavailable. */
  broken = false;
  /** Called on every write, before it happens. A test may change the caches from here: it runs inside the call. */
  onWrite: (write: Write) => void = () => {};
  /**
   * Awaited as `open(name)` begins, before it looks the name up, and as `put` is about to write, after it read the body:
   * a test changes the caches from here, between two steps of the code it tests.
   */
  before: (call: 'open' | 'put', cache: string, key?: string) => void | Promise<void> = () => {};
  private readonly failing = new Map<Failing, number>();

  /** Makes the next `count` calls of the kind `call` fail, as storage that is full or unavailable does. */
  failNext(call: Failing, count = 1): void {
    this.failing.set(call, (this.failing.get(call) ?? 0) + count);
  }

  /** Ends every failure `failNext` set up. */
  heal(): void {
    this.failing.clear();
  }

  /** Throws when storage is broken or a failure of this kind is due. */
  fail(call: Failing): void {
    if (this.broken) throw new DOMException('storage unavailable', 'UnknownError');
    const due = this.failing.get(call) ?? 0;
    if (due > 0) {
      this.failing.set(call, due - 1);
      throw new DOMException(`${call} failed`, call === 'put' ? 'QuotaExceededError' : 'UnknownError');
    }
  }

  async open(name: string): Promise<FakeCache> {
    await this.before('open', name);
    this.fail('open');
    const found = this.caches.get(name);
    if (found) return found;
    this.onWrite({ op: 'create', cache: name });
    const cache = new FakeCache(name, this);
    this.caches.set(name, cache);
    return cache;
  }

  async has(name: string): Promise<boolean> {
    if (this.broken) throw new DOMException('storage unavailable', 'UnknownError');
    return this.caches.has(name);
  }

  /** Removes the name. A `FakeCache` opened before keeps working, detached: nothing reaches it by name again. */
  async delete(name: string): Promise<boolean> {
    this.fail('delete');
    this.onWrite({ op: 'drop', cache: name });
    return this.caches.delete(name);
  }

  async keys(): Promise<string[]> {
    this.fail('keys');
    return [...this.caches.keys()];
  }

  /** With `cacheName`, reads only that cache, and creates none when it is absent. */
  async match(request: RequestInfo | URL, options?: MultiCacheQueryOptions): Promise<Response | undefined> {
    if (this.broken) throw new DOMException('storage unavailable', 'UnknownError');
    if (options?.cacheName !== undefined) return this.caches.get(options.cacheName)?.match(request, options);
    for (const cache of this.caches.values()) {
      const found = await cache.match(request, options);
      if (found) return found;
    }
    return undefined;
  }

  /** The names of the caches that hold an entry for `url` (a key of any kind: the worker's own keys included). */
  holding(url: string): string[] {
    const key = keyOf(url);
    return [...this.caches].filter(([, cache]) => cache.entries.has(key)).map(([name]) => name);
  }

  /** Deletes every cache whose name starts with `prefix`, at once, as a page or another worker does. */
  deleteNow(prefix: string): void {
    for (const name of [...this.caches.keys()]) if (name.startsWith(prefix)) this.caches.delete(name);
  }
}
