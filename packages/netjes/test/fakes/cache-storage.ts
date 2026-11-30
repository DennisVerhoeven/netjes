/**
 * The Cache API as a service worker sees it, kept in memory. Like the browser's, a cache keeps one entry per URL: `put`
 * replaces whatever was stored for the request's URL, whatever its headers, so a worker that keeps a document and a
 * payload of one URL in one cache loses one of them. `match` ignores `Vary`, as the worker asks it to.
 */
type Entry = { status: number; statusText: string; headers: [string, string][]; body: ArrayBuffer };

const keyOf = (request: RequestInfo | URL) => {
  const url = new URL(typeof request === 'string' || request instanceof URL ? request : request.url);
  url.hash = '';
  return url.href;
};

/** What a write changed: an entry of a cache (`put`, `delete`) or a whole cache (`drop`). */
export type Write = { op: 'put' | 'delete' | 'drop'; cache: string };

export class FakeCache {
  readonly entries = new Map<string, Entry>();
  readonly name: string;
  private readonly onWrite: (write: Write) => void;

  constructor(name: string, onWrite: (write: Write) => void) {
    this.name = name;
    this.onWrite = onWrite;
  }

  /** Set by `FakeCacheStorage.pauseNextMatch`: the next `match` reads, then waits for it before it answers. */
  pause: Promise<void> | undefined;
  paused: (() => void) | undefined;

  async put(request: RequestInfo | URL, response: Response): Promise<void> {
    if (response.bodyUsed) throw new TypeError('FakeCache.put: the response body is already used');
    // The browser reads the whole body before the entry exists; a body that never ends never stores.
    const body = await response.arrayBuffer();
    this.onWrite({ op: 'put', cache: this.name });
    this.entries.set(keyOf(request), { status: response.status, statusText: response.statusText, headers: [...response.headers], body });
  }

  async match(request: RequestInfo | URL, _options?: CacheQueryOptions): Promise<Response | undefined> {
    const entry = this.entries.get(keyOf(request));
    const pause = this.pause;
    if (pause) {
      this.pause = undefined;
      this.paused?.();
      await pause;
    }
    if (!entry) return undefined;
    return new Response(entry.body.slice(0), { status: entry.status, statusText: entry.statusText, headers: entry.headers });
  }

  async delete(request: RequestInfo | URL, _options?: CacheQueryOptions): Promise<boolean> {
    this.onWrite({ op: 'delete', cache: this.name });
    return this.entries.delete(keyOf(request));
  }

  async keys(): Promise<readonly Request[]> {
    return [...this.entries.keys()].map((url) => new Request(url));
  }
}

export class FakeCacheStorage {
  readonly caches = new Map<string, FakeCache>();
  /** Set to make `delete` do nothing, as if the worker stopped before it got there. */
  ignoreDeletes = false;
  /** Set to make every call fail, as a browser does when storage is unavailable. */
  broken = false;
  /** Called on every write, before it happens. */
  onWrite: (write: Write) => void = () => {};

  private create(name: string): FakeCache {
    const cache = new FakeCache(name, (write) => this.onWrite(write));
    this.caches.set(name, cache);
    return cache;
  }

  /**
   * Makes the next `match` on the cache `name` read what is stored, then wait until the returned `resume` is called
   * before it answers: a reader that is slow to act on what it read. `reading` resolves once the read happened.
   */
  pauseNextMatch(name: string): { reading: Promise<void>; resume: () => void } {
    let resume!: () => void;
    let read!: () => void;
    const reading = new Promise<void>((resolve) => (read = resolve));
    const pause = new Promise<void>((resolve) => (resume = resolve));
    const cache = this.caches.get(name) ?? this.create(name);
    cache.pause = pause;
    cache.paused = read;
    return { reading, resume };
  }

  async open(name: string): Promise<FakeCache> {
    if (this.broken) throw new DOMException('storage unavailable', 'UnknownError');
    return this.caches.get(name) ?? this.create(name);
  }

  async has(name: string): Promise<boolean> {
    if (this.broken) throw new DOMException('storage unavailable', 'UnknownError');
    return this.caches.has(name);
  }

  async delete(name: string): Promise<boolean> {
    if (this.broken) throw new DOMException('storage unavailable', 'UnknownError');
    if (this.ignoreDeletes) return this.caches.has(name);
    this.onWrite({ op: 'drop', cache: name });
    return this.caches.delete(name);
  }

  async keys(): Promise<string[]> {
    return [...this.caches.keys()];
  }

  async match(request: RequestInfo | URL, options?: CacheQueryOptions): Promise<Response | undefined> {
    for (const cache of this.caches.values()) {
      const found = await cache.match(request, options);
      if (found) return found;
    }
    return undefined;
  }

  /** The names of the caches that hold an entry for `url`. */
  holding(url: string): string[] {
    const key = keyOf(url);
    return [...this.caches].filter(([, cache]) => cache.entries.has(key)).map(([name]) => name);
  }

  /** The text of the entry for `url` in the cache `name`, if there is one. */
  async text(name: string, url: string): Promise<string | undefined> {
    return (await this.caches.get(name)?.match(url))?.text();
  }
}
