// @vitest-environment node
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { offlinePages, type OfflinePages, type OfflinePagesOptions } from '../src/service-worker.ts';
import { FakeCacheStorage } from './fakes/cache-storage.ts';
import { FakeExtendableEvent, FakeFetchEvent, FakeMessageEvent, navigation, payloadRequest } from './fakes/fetch-event.ts';
import { FakeNetwork } from './fakes/network.ts';
import { FakeLocks } from './fakes/web-locks.ts';

const ORIGIN = 'https://app.test';

let storage: FakeCacheStorage;
let network: FakeNetwork;
/** Who the server takes the visitor for: the scope it sends on every page response. */
let visitor: string;
let locks: FakeLocks;

beforeEach(() => {
  storage = new FakeCacheStorage();
  network = new FakeNetwork(ORIGIN);
  visitor = 'anon';
  serveFallback();
  vi.stubGlobal('caches', storage);
  vi.stubGlobal('fetch', network.fetch);
  vi.stubGlobal('registration', { scope: `${ORIGIN}/` });
  // Web Locks, as every current browser has them in a worker; a test without them says so.
  locks = new FakeLocks();
  vi.stubGlobal('navigator', { locks });
  // A clock that moves on every read, so a change of the state and a request's start are never at the same moment.
  let now = Date.UTC(2026, 0, 1);
  vi.spyOn(Date, 'now').mockImplementation(() => now++);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

type Assets = { stylesheets?: string[]; modulePreloads?: string[]; scripts?: string[] };

/** A document as Netjes renders one: React writes the asset tags in the head, with a nonce. */
function html(title: string, assets: Assets = {}) {
  const tags = [
    ...(assets.stylesheets ?? []).map((href) => `<link rel="stylesheet" href="${href}" nonce="n0"/>`),
    ...(assets.modulePreloads ?? []).map((href) => `<link rel="modulepreload" href="${href}" nonce="n0"/>`),
    ...(assets.scripts ?? []).map((src) => `<script type="module" src="${src}" async="" nonce="n0"></script>`),
  ];
  return `<!DOCTYPE html><html lang="en"><head><meta charSet="utf-8"/>${tags.join('')}</head><body><h1>${title}</h1></body></html>`;
}

type PageSpec = {
  /** `X-Netjes-Offline: 1`, as on an opted-in page; true by default. */
  offline?: boolean;
  /** The scope header; by default the current visitor's, `null` for none. */
  scope?: string | null;
  assets?: Assets;
};

/** A page that answers both a document and a payload request, as Netjes does at one URL. */
function servePage(path: string, spec: PageSpec = {}) {
  network.route(path, (request) => {
    const scope = spec.scope === undefined ? visitor : spec.scope;
    const headers = new Headers({ 'Cache-Control': 'no-store, private', Vary: 'X-Netjes-Data, X-Netjes-Segments' });
    if (scope !== null) headers.set('X-Netjes-Offline-Scope', scope);
    if (spec.offline ?? true) headers.set('X-Netjes-Offline', '1');
    if (request.headers.get('X-Netjes-Data')) {
      headers.set('Content-Type', 'application/json; charset=utf-8');
      headers.set('X-Netjes-Now', String(Date.now()));
      return new Response(JSON.stringify({ kind: 'page', url: path, visitor: scope }), { headers });
    }
    headers.set('Content-Type', 'text/html; charset=utf-8');
    return new Response(html(`${path} for ${scope}`, spec.assets), { headers });
  });
}

function serveAsset(path: string, body = `/* ${path} */`) {
  network.route(path, () => new Response(body, { headers: { 'Content-Type': path.endsWith('.css') ? 'text/css' : 'text/javascript' } }));
}

function serveFallback(path = '/offline') {
  network.route(path, () => new Response(html('You are offline', { stylesheets: ['/assets/app-AAAA0001.css'] }), { headers: { 'Content-Type': 'text/html' } }));
  serveAsset('/assets/app-AAAA0001.css');
}

async function start(options: OfflinePagesOptions = {}): Promise<OfflinePages> {
  const worker = offlinePages({ fallback: '/offline', networkTimeout: 3000, ...options });
  const install = new FakeExtendableEvent();
  worker.install(install);
  await install.done();
  const activate = new FakeExtendableEvent();
  worker.activate(activate);
  await activate.done();
  return worker;
}

/** The state the worker persisted: its scope and generation. */
async function persisted(prefix = `netjes-offline:${ORIGIN}/`): Promise<{ scope: string | null; generation: number }> {
  const cache = storage.caches.get(`${prefix}:state`);
  const [key] = (await cache?.keys()) ?? [];
  if (!cache || !key) return { scope: null, generation: 0 };
  return (await cache.match(key))!.json();
}

/**
 * What code in the page does when the worker does not answer a clear, by the worker's contract: find the state entries
 * of the registration (every cache named `…:state` that holds the registration's state key), and under the Web Lock
 * named like that cache write a generation no one wrote before and delete the caches the entry lists.
 */
async function clearFromThePage(registrationScope = `${ORIGIN}/`) {
  const key = new URL('__netjes-offline-state', registrationScope).href;
  const write = (cache: { put(key: string, response: Response): Promise<void> }, state: object) =>
    cache.put(key, new Response(JSON.stringify(state), { headers: { 'Content-Type': 'application/json' } }));
  for (const name of await storage.keys()) {
    if (!name.endsWith(':state')) continue;
    await locks.request(name, async () => {
      const cache = await storage.open(name);
      const entry = await cache.match(key);
      if (!entry) return;
      const state = (await entry.json()) as { scope: string | null; generation: number; caches: string[] };
      const words = crypto.getRandomValues(new Uint32Array(2));
      const next = { scope: state.scope, generation: ((words[0] ?? 0) & 0x1fffff) * 2 ** 32 + (words[1] ?? 0), caches: state.caches, changedAt: Date.now(), dropping: true };
      await write(cache, next);
      for (const pages of state.caches) await storage.delete(pages);
      await write(cache, { ...next, dropping: false });
    });
  }
}

async function storeAsEach(worker: OfflinePages, who: string, ...paths: string[]) {
  visitor = who;
  for (const path of paths) {
    servePage(path);
    await open(worker, path);
    await data(worker, path);
  }
}

async function go(worker: OfflinePages, event: FakeFetchEvent) {
  expect(worker.handle(event)).toBe(true);
  const response = await event.answer();
  const text = response.type === 'error' ? '' : await response.text();
  await event.done();
  return { response, text };
}

const open = (worker: OfflinePages, path: string) => go(worker, navigation(ORIGIN + path));
const data = (worker: OfflinePages, path: string, headers?: Record<string, string>) => go(worker, payloadRequest(ORIGIN + path, headers));

describe('the requests the worker takes', () => {
  it('leaves everything but page loads, payloads and built assets to the browser', async () => {
    const worker = await start({ basePath: '/a', fallback: undefined });
    const events = [
      new FakeFetchEvent(new Request(`${ORIGIN}/a/api/orders`, { headers: { Accept: 'application/json' } }), 'cors'),
      new FakeFetchEvent(new Request(`${ORIGIN}/a/events`, { headers: { Accept: 'text/event-stream' } }), 'cors'),
      new FakeFetchEvent(new Request(`${ORIGIN}/a/events`, { headers: { Accept: 'text/event-stream', 'X-Netjes-Data': '1' } }), 'cors'),
      new FakeFetchEvent(new Request(`${ORIGIN}/a/page`, { method: 'POST', headers: { 'X-Netjes-Data': '1' }, body: 'x' }), 'cors'),
      new FakeFetchEvent(new Request(`${ORIGIN}/a/page`, { method: 'HEAD' }), 'navigate'),
      navigation('https://other.test/a/page'),
      payloadRequest('https://other.test/a/page'),
      new FakeFetchEvent(new Request('https://cdn.test/a/assets/app-AAAA0001.js'), 'cors'),
      navigation(`${ORIGIN}/b/page`),
      navigation(`${ORIGIN}/ab/page`),
      navigation(`${ORIGIN}/a%2Fpage`),
      navigation(`${ORIGIN}/A/page`),
      payloadRequest(`${ORIGIN}/about`),
      new FakeFetchEvent(new Request(`${ORIGIN}/assets/app-AAAA0001.js`), 'cors'),
      new FakeFetchEvent(new Request(`${ORIGIN}/a/images/logo.png`), 'no-cors'),
    ];
    for (const event of events) {
      expect(worker.handle(event), `${event.request.method} ${event.request.url}`).toBe(false);
      expect(event.response).toBeUndefined();
    }
    expect(network.requests).toEqual([]);
  });

  it('takes page loads, payloads and built assets below the base path', async () => {
    const worker = await start({ basePath: '/a', fallback: undefined });
    for (const event of [navigation(`${ORIGIN}/a`), navigation(`${ORIGIN}/a/page`), payloadRequest(`${ORIGIN}/a/page?q=1`), new FakeFetchEvent(new Request(`${ORIGIN}/a/assets/app-AAAA0001.js`), 'cors')]) {
      expect(worker.handle(event), event.request.url).toBe(true);
      await event.answer();
      await event.done();
    }
  });
});

describe('storing pages', () => {
  it('keeps a document and a payload of one URL apart, and apart from a document whose query looks like a payload', async () => {
    servePage('/page');
    servePage('/page?__netjes-data=1');
    const worker = await start();
    await open(worker, '/page');
    await data(worker, '/page');
    await open(worker, '/page?__netjes-data=1');

    network.state = 'down';
    expect((await open(worker, '/page')).text).toContain('<h1>/page for anon</h1>');
    expect(JSON.parse((await data(worker, '/page')).text)).toEqual({ kind: 'page', url: '/page', visitor: 'anon' });
    expect((await open(worker, '/page?__netjes-data=1')).text).toContain('<h1>/page?__netjes-data=1 for anon</h1>');
  });

  it('drops the server time from what it stores and adds when it stored it', async () => {
    servePage('/page');
    const worker = await start();
    const before = Date.now();
    const fresh = await data(worker, '/page');
    const after = Date.now();
    expect(fresh.response.headers.get('X-Netjes-Now')).not.toBeNull();
    expect(fresh.response.headers.get('X-Netjes-Stored-At')).toBeNull();

    network.state = 'down';
    const stored = await data(worker, '/page');
    expect(stored.response.headers.get('X-Netjes-Now')).toBeNull();
    const storedAt = Number(stored.response.headers.get('X-Netjes-Stored-At'));
    expect(storedAt).toBeGreaterThanOrEqual(before);
    expect(storedAt).toBeLessThanOrEqual(after);
  });

  it('marks a stored document it serves with Server-Timing, and a fresh one not', async () => {
    servePage('/page');
    const worker = await start();
    const fresh = await open(worker, '/page');
    expect(fresh.response.headers.get('Server-Timing')).toBeNull();

    network.state = 'down';
    const stored = await open(worker, '/page');
    expect(stored.response.headers.get('Server-Timing')).toBe('netjes-stored');
    const payload = await data(worker, '/page');
    expect(payload.response.headers.get('Server-Timing')).toBeNull();
  });

  it('serves the stored copy when the network is slower than the timeout, and stores the late answer', async () => {
    servePage('/page');
    const worker = await start();
    await open(worker, '/page');

    vi.useFakeTimers();
    network.delay = 10_000;
    const event = navigation(`${ORIGIN}/page`);
    expect(worker.handle(event)).toBe(true);
    let answered = false;
    void event.answer().then(() => (answered = true));
    await vi.advanceTimersByTimeAsync(2999);
    expect(answered).toBe(false);
    await vi.advanceTimersByTimeAsync(1);
    const response = await event.answer();
    expect(response.headers.get('Server-Timing')).toBe('netjes-stored');
    await vi.advanceTimersByTimeAsync(7000);
    await event.done();
    expect(network.requestsFor('/page')).toHaveLength(2);
  });

  it('waits for a slow network when it has no stored copy', async () => {
    servePage('/page');
    const worker = await start();
    vi.useFakeTimers();
    network.delay = 5000;
    const event = navigation(`${ORIGIN}/page`);
    worker.handle(event);
    let answered = false;
    void event.answer().then(() => (answered = true));
    await vi.advanceTimersByTimeAsync(4000);
    expect(answered).toBe(false);
    await vi.advanceTimersByTimeAsync(1000);
    const response = await event.answer();
    expect(response.headers.get('Server-Timing')).toBeNull();
    expect(await response.text()).toContain('<h1>/page for anon</h1>');
    await event.done();
  });

  it('fails a payload it has no copy of, so the router keeps the page, and shows the fallback for a page load', async () => {
    const worker = await start();
    network.state = 'down';
    const payload = await data(worker, '/never');
    expect(payload.response.type).toBe('error');
    const page = await open(worker, '/never');
    expect(page.response.status).toBe(200);
    expect(page.text).toContain('<h1>You are offline</h1>');
  });

  it('fails a page load it has no copy of when there is no fallback', async () => {
    const worker = await start({ fallback: undefined });
    network.state = 'down';
    expect((await open(worker, '/never')).response.type).toBe('error');
  });

  it('stores nothing the server did not mark, nothing without a scope and nothing under the scope unknown', async () => {
    servePage('/plain', { offline: false });
    servePage('/no-scope', { scope: null });
    servePage('/unknown', { scope: 'unknown' });
    const worker = await start();
    for (const path of ['/plain', '/no-scope', '/unknown']) {
      await open(worker, path);
      await data(worker, path);
    }
    network.state = 'down';
    for (const path of ['/plain', '/no-scope', '/unknown']) {
      expect((await open(worker, path)).text).toContain('You are offline');
      expect((await data(worker, path)).response.type).toBe('error');
      expect(storage.holding(`${ORIGIN}${path}`)).toEqual([]);
    }
  });

  it('stores only on the exact mark, and no answer that came by a redirect', async () => {
    for (const [path, value] of [['/zero', '0'], ['/true', 'true'], ['/twice', '1, 1']] as const) {
      network.route(path, () => new Response(html(path), { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline': value, 'X-Netjes-Offline-Scope': 'anon' } }));
    }
    network.route('/moved', () => {
      const response = new Response(html('/target'), { headers: { 'Content-Type': 'text/html', 'x-netjes-offline': '1', 'x-netjes-offline-scope': 'anon' } });
      // Script cannot make a Response that came by a redirect; a clone keeps the mark, as the browser's does.
      const redirected = (r: Response): Response => {
        const clone = r.clone.bind(r);
        Object.defineProperty(r, 'redirected', { value: true });
        Object.defineProperty(r, 'clone', { value: () => redirected(clone()) });
        return r;
      };
      return redirected(response);
    });
    const worker = await start();
    for (const path of ['/zero', '/true', '/twice', '/moved']) await open(worker, path);
    for (const path of ['/zero', '/true', '/twice', '/moved']) expect(storage.holding(`${ORIGIN}${path}`), path).toEqual([]);
  });

  it('stores a streamed payload once its last line arrived', async () => {
    let push!: (line: string) => void;
    let end!: () => void;
    network.route('/streamed', () => {
      const body = new ReadableStream<Uint8Array>({
        start(controller) {
          const encoder = new TextEncoder();
          push = (line) => controller.enqueue(encoder.encode(`${line}\n`));
          end = () => controller.close();
        },
      });
      return new Response(body, {
        headers: { 'Content-Type': 'application/x-ndjson', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': 'anon', 'X-Netjes-Now': '1' },
      });
    });
    const worker = await start();
    const event = payloadRequest(`${ORIGIN}/streamed`);
    worker.handle(event);
    const response = await event.answer();
    const reader = response.body!.getReader();
    push('{"kind":"page"}');
    await reader.read();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(storage.holding(`${ORIGIN}/streamed`)).toEqual([]);
    push('{"id":"d1","value":3}');
    end();
    while (!(await reader.read()).done) {
      /* read to the end, as the router does */
    }
    await event.done();

    network.state = 'down';
    expect((await data(worker, '/streamed')).text).toBe('{"kind":"page"}\n{"id":"d1","value":3}\n');
  });

  it('keeps two pages side by side', async () => {
    servePage('/start');
    servePage('/checklist');
    const worker = await start();
    await open(worker, '/start');
    await open(worker, '/checklist');
    await data(worker, '/start');
    await data(worker, '/checklist');
    network.state = 'down';
    expect((await open(worker, '/start')).text).toContain('<h1>/start for anon</h1>');
    expect((await open(worker, '/checklist')).text).toContain('<h1>/checklist for anon</h1>');
    expect(JSON.parse((await data(worker, '/start')).text).url).toBe('/start');
    expect(JSON.parse((await data(worker, '/checklist')).text).url).toBe('/checklist');
  });
});

describe("the visitor's scope", () => {
  async function storeAs(worker: OfflinePages, who: string, ...paths: string[]) {
    visitor = who;
    for (const path of paths) {
      servePage(path);
      await open(worker, path);
      await data(worker, path);
    }
  }

  it('deletes every stored page when the scope changes', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a', '/b');
    visitor = 'B';
    servePage('/other', { offline: false });
    await open(worker, '/other');

    network.state = 'down';
    for (const path of ['/a', '/b']) {
      expect((await open(worker, path)).text).toContain('You are offline');
      expect((await data(worker, path)).response.type).toBe('error');
      expect(storage.holding(`${ORIGIN}${path}`)).toEqual([]);
    }
  });

  it('never serves a copy stored under one scope under another, even when deleting it did not happen', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    storage.ignoreDeletes = true;
    visitor = 'B';
    servePage('/other', { offline: false });
    await data(worker, '/other');

    network.state = 'down';
    expect(storage.holding(`${ORIGIN}/a`).length).toBeGreaterThan(0);
    expect((await open(worker, '/a')).text).toContain('You are offline');
    expect((await data(worker, '/a')).response.type).toBe('error');
  });

  it('drops the signed-in copies after a sign-out and still shows the fallback, fetched without credentials', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/account');
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');

    network.state = 'down';
    const page = await open(worker, '/account');
    expect(page.text).toContain('<h1>You are offline</h1>');
    expect(page.text).not.toContain('for A');
    expect((await open(worker, '/never-stored')).text).toContain('<h1>You are offline</h1>');
    const [fallbackRequest] = network.requestsFor('/offline');
    expect(fallbackRequest?.credentials).toBe('omit');
  });

  it('takes the scope unknown as a new scope', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    servePage('/ambiguous', { scope: 'unknown', offline: false });
    await open(worker, '/ambiguous');
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('You are offline');
  });

  it('honours a page that sends the same scope again', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a', '/b');
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>/a for A</h1>');
  });

  describe('a response that arrives late', () => {
    async function heldUnderA(worker: OfflinePages) {
      visitor = 'A';
      servePage('/p');
      network.hold('/p');
      const event = navigation(`${ORIGIN}/p`);
      expect(worker.handle(event)).toBe(true);
      await network.arrival('/p');
      return event;
    }

    async function release(event: FakeFetchEvent) {
      network.release('/p');
      await (await event.answer()).text();
      await event.done();
    }

    it('begun under A and arriving after an anonymous response is not stored and leaves the scope', async () => {
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      const late = await heldUnderA(worker);
      await storeAs(worker, 'anon', '/r');
      await release(late);

      expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
      network.state = 'down';
      expect((await open(worker, '/p')).text).toContain('You are offline');
      expect((await open(worker, '/a')).text).toContain('You are offline');
      expect((await open(worker, '/r')).text).toContain('<h1>/r for anon</h1>');
    });

    it('begun under A and arriving after a response for B is not stored and leaves the scope', async () => {
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      const late = await heldUnderA(worker);
      await storeAs(worker, 'B', '/r');
      await release(late);

      expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
      network.state = 'down';
      expect((await open(worker, '/p')).text).toContain('You are offline');
      expect((await open(worker, '/r')).text).toContain('<h1>/r for B</h1>');
    });

    it('begun before clear() is not stored', async () => {
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      const late = await heldUnderA(worker);
      await worker.clear();
      await release(late);

      expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
      expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
      network.state = 'down';
      expect((await open(worker, '/p')).text).toContain('You are offline');
    });

    it('begun under A in one worker and arriving after another worker saw an anonymous response is not stored', async () => {
      const first = await start();
      await storeAs(first, 'A', '/a');
      const late = await heldUnderA(first);
      const second = offlinePages({ fallback: '/offline' });
      await storeAs(second, 'anon', '/r');
      await release(late);

      expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
      network.state = 'down';
      expect((await open(second, '/p')).text).toContain('You are offline');
      expect((await open(first, '/r')).text).toContain('<h1>/r for anon</h1>');
    });
  });

  it('stores no late answer when two workers cleared at once and one read the state before the other wrote it', async () => {
    vi.stubGlobal('navigator', {});
    const first = await start({ fallback: undefined });
    const second = offlinePages({ fallback: undefined });
    const slow = storage.pauseNextMatch(`netjes-offline:${ORIGIN}/:state`);
    const secondClear = second.clear();
    await slow.reading;
    const firstGeneration = await first.clear();
    // Begun after the first clear, and before the second one wrote what it decided.
    visitor = 'A';
    servePage('/p');
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    first.handle(late);
    await network.arrival('/p');
    slow.resume();
    const secondGeneration = await secondClear;
    expect(secondGeneration).not.toBe(firstGeneration);
    network.release('/p');
    await (await late.answer()).text();
    await late.done();
    expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
  });

  it('without Web Locks, stores no page, and only clear() writes the state', async () => {
    vi.stubGlobal('navigator', {});
    servePage('/a');
    const first = await start();
    const second = offlinePages({ fallback: '/offline' });
    await storeAsEach(first, 'A', '/a');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    expect((await persisted()).scope).toBeNull();
    await expect(first.keep('/a')).rejects.toThrow(/Web Locks/);

    // A late answer around another worker's clear leaves what the clear wrote.
    visitor = 'B';
    servePage('/p');
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    first.handle(late);
    await network.arrival('/p');
    const generation = await second.clear();
    network.release('/p');
    await (await late.answer()).text();
    await late.done();
    expect(await persisted()).toMatchObject({ scope: null, generation });
    expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);

    network.state = 'down';
    expect((await open(first, '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('without Web Locks, serves no page stored before, and deletes them when it activates', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    vi.stubGlobal('navigator', {});
    const restarted = offlinePages({ fallback: '/offline' });
    network.state = 'down';
    expect((await open(restarted, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(restarted, '/a')).response.type).toBe('error');
    const activate = new FakeExtendableEvent();
    restarted.activate(activate);
    await activate.done();
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
  });

  it('writes the state and the stored pages only under the Web Lock', async () => {
    const state = `netjes-offline:${ORIGIN}/:state`;
    const outside: string[] = [];
    storage.onWrite = (write) => {
      if (!write.cache.endsWith(':assets') && !write.cache.endsWith(':shell') && !locks.held.has(state)) outside.push(`${write.op} ${write.cache}`);
    };
    const worker = await start();
    await storeAsEach(worker, 'A', '/a');
    await worker.clear();
    await storeAsEach(worker, 'B', '/b');
    await worker.keep('/b');
    const activate = new FakeExtendableEvent();
    worker.activate(activate);
    await activate.done();
    expect(outside).toEqual([]);
    expect(locks.requested.length).toBeGreaterThan(0);
  });

  it('serves no stored page after a visitor it saw while storage failed, until it recorded them', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    storage.broken = true;
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    expect((await open(worker, '/signed-out')).text).toContain('/signed-out for anon');
    storage.broken = false;

    network.state = 'down';
    const page = await open(worker, '/a');
    expect(page.text).toContain('<h1>You are offline</h1>');
    expect((await data(worker, '/a')).response.type).toBe('error');
    expect((await persisted()).scope).toBe('anon');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    const restarted = offlinePages({ fallback: '/offline' });
    expect((await open(restarted, '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('serves no stored page when writing the new scope failed, until it wrote it', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    let failures = 1;
    storage.onWrite = (write) => {
      if (write.op === 'put' && write.cache.endsWith(':state') && failures-- > 0) throw new DOMException('quota', 'QuotaExceededError');
    };
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await persisted()).scope).toBe('anon');
    expect((await open(offlinePages({ fallback: '/offline' }), '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('serves no stored page while the new scope cannot be written at all', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    storage.onWrite = (write) => {
      if (write.op === 'put' && write.cache.endsWith(':state')) throw new DOMException('quota', 'QuotaExceededError');
    };
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(worker, '/a')).response.type).toBe('error');
  });

  it('drops every stored page for a visitor seen while storage failed in a worker that never read its state', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const restarted = offlinePages({ fallback: '/offline' });
    storage.broken = true;
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(restarted, '/signed-out');
    storage.broken = false;
    network.state = 'down';
    expect((await open(restarted, '/a')).text).toContain('<h1>You are offline</h1>');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    expect((await persisted()).scope).toBe('anon');
  });

  it('keeps the pages kept after a clear when an answer begun before it, in a worker that never read its state, arrives', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const restarted = offlinePages({ fallback: '/offline' });
    storage.broken = true;
    servePage('/p', { scope: 'B', offline: false });
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    expect(restarted.handle(late)).toBe(true);
    await network.arrival('/p');
    storage.broken = false;
    await first.clear();
    servePage('/k');
    const generation = await first.keep('/k');
    network.release('/p');
    await (await late.answer()).text();
    await late.done();

    expect(storage.holding(`${ORIGIN}/k`)).toHaveLength(2);
    expect(await persisted()).toMatchObject({ scope: 'A', generation });
  });

  it('leaves what a clear wrote when an answer begun in a worker that never read its state arrives after it', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const restarted = offlinePages({ fallback: '/offline' });
    storage.broken = true;
    visitor = 'B';
    servePage('/p', { offline: false });
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    expect(restarted.handle(late)).toBe(true);
    await network.arrival('/p');
    storage.broken = false;
    const generation = await first.clear();
    network.release('/p');
    await (await late.answer()).text();
    await late.done();
    expect(await persisted()).toMatchObject({ scope: 'A', generation });
  });

  it('keeps a sign-out seen while storage failed when a late answer for the visitor before arrives after it', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    servePage('/p');
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    expect(worker.handle(late)).toBe(true);
    await network.arrival('/p');
    storage.broken = true;
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');
    network.release('/p');
    await (await late.answer()).text();
    await late.done();
    storage.broken = false;

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(worker, '/a')).response.type).toBe('error');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    expect((await persisted()).scope).toBeNull();
  });

  it('tells visitors apart by the exact scope when it records one seen while storage failed', async () => {
    const worker = await start();
    await storeAs(worker, 'a', '/a');
    storage.broken = true;
    visitor = 'A';
    servePage('/other', { offline: false });
    await open(worker, '/other');
    storage.broken = false;

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await persisted()).scope).toBe('A');
  });

  it('serves the visitor before nothing from another worker when deleting their payloads failed, and finishes the delete', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    let failures = 1;
    storage.onWrite = (write) => {
      if (write.op === 'drop' && write.cache.endsWith(':payloads') && failures-- > 0) throw new DOMException('storage unavailable', 'UnknownError');
    };
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([`netjes-offline:${ORIGIN}/:payloads`]);

    network.state = 'down';
    const other = offlinePages({ fallback: '/offline' });
    expect((await data(other, '/a')).response.type).toBe('error');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    expect(await persisted()).toMatchObject({ scope: 'anon', dropping: false });
  });

  it('deletes the pages of the visitor before once it can, when deleting them failed', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    let failures = 1;
    storage.onWrite = (write) => {
      if (write.op === 'drop' && write.cache.endsWith(':documents') && failures-- > 0) throw new DOMException('storage unavailable', 'UnknownError');
    };
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    expect((await persisted()).scope).toBe('anon');
  });

  it('lets no answer begun while storage failed replace a visitor recorded after it', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    storage.broken = true;
    visitor = 'A';
    servePage('/p', { offline: false });
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    worker.handle(late);
    await network.arrival('/p');
    storage.broken = false;
    await storeAs(worker, 'B', '/b');
    network.release('/p');
    await (await late.answer()).text();
    await late.done();

    expect((await persisted()).scope).toBe('B');
    network.state = 'down';
    expect((await open(worker, '/b')).text).toContain('<h1>/b for B</h1>');
  });

  it('reads the scope it stored under after a restart', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const restarted = offlinePages({ fallback: '/offline' });
    network.state = 'down';
    expect((await open(restarted, '/a')).text).toContain('<h1>/a for A</h1>');
  });

  it('drops the pages of the scope before a restart when the first response after it is for another visitor', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const restarted = offlinePages({ fallback: '/offline' });
    visitor = 'B';
    servePage('/other', { offline: false });
    await open(restarted, '/other');
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
  });
});

describe('storage that fails', () => {
  it('still answers from the network when the caches cannot be opened', async () => {
    servePage('/page');
    serveAsset('/assets/app-AAAA0001.js');
    const worker = await start({ fallback: undefined });
    storage.broken = true;
    expect((await open(worker, '/page')).text).toContain('<h1>/page for anon</h1>');
    expect(JSON.parse((await data(worker, '/page')).text).url).toBe('/page');
    expect((await go(worker, new FakeFetchEvent(new Request(`${ORIGIN}/assets/app-AAAA0001.js`), 'cors'))).text).toBe('/* /assets/app-AAAA0001.js */');
  });

  it('answers a network error, and no failure, when the network is down and the caches cannot be opened', async () => {
    const worker = await start();
    storage.broken = true;
    network.state = 'down';
    expect((await open(worker, '/page')).response.type).toBe('error');
    expect((await data(worker, '/page')).response.type).toBe('error');
  });

  it('waits for a slow network when the caches fail after the timeout', async () => {
    servePage('/page');
    const worker = await start();
    await open(worker, '/page');
    vi.useFakeTimers();
    network.delay = 5000;
    storage.broken = true;
    const event = navigation(`${ORIGIN}/page`);
    worker.handle(event);
    await vi.advanceTimersByTimeAsync(5000);
    const response = await event.answer();
    expect(response.status).toBe(200);
    expect(response.headers.get('Server-Timing')).toBeNull();
    expect(await response.text()).toContain('<h1>/page for anon</h1>');
    await event.done();
  });

  it('fails the installation when the fallback answers through a redirect', async () => {
    network.route('/offline', () => {
      const response = new Response(html('Sign in'), { headers: { 'Content-Type': 'text/html' } });
      Object.defineProperty(response, 'redirected', { value: true });
      return response;
    });
    const worker = offlinePages({ fallback: '/offline' });
    const install = new FakeExtendableEvent();
    worker.install(install);
    await expect(install.done()).rejects.toThrow(/redirect/);
  });

  it('fails the installation when the fallback answers anything but a 200', async () => {
    network.route('/offline', () => new Response(html('Made'), { status: 201, headers: { 'Content-Type': 'text/html' } }));
    const worker = offlinePages({ fallback: '/offline' });
    const install = new FakeExtendableEvent();
    worker.install(install);
    await expect(install.done()).rejects.toThrow(/201/);
  });
});

describe('keep and clear', () => {
  it('keep() stores the document, the payload and the assets of each page', async () => {
    servePage('/checklist', { assets: { stylesheets: ['/assets/app-AAAA0001.css'], scripts: ['/assets/entry-AAAA0001.js'], modulePreloads: ['/assets/chunk-AAAA0001.js'] } });
    servePage('/start');
    serveAsset('/assets/app-AAAA0001.css');
    serveAsset('/assets/entry-AAAA0001.js');
    serveAsset('/assets/chunk-AAAA0001.js');
    const worker = await start({ fallback: undefined });
    await worker.keep(['/checklist#step-2', '/start']);

    expect(network.requestsFor('/checklist').map((r) => r.headers.get('X-Netjes-Data'))).toEqual(expect.arrayContaining([null, '1']));
    network.state = 'down';
    expect((await open(worker, '/checklist')).text).toContain('<h1>/checklist for anon</h1>');
    expect(JSON.parse((await data(worker, '/checklist')).text).url).toBe('/checklist');
    expect((await open(worker, '/start')).text).toContain('<h1>/start for anon</h1>');
    for (const asset of ['/assets/app-AAAA0001.css', '/assets/entry-AAAA0001.js', '/assets/chunk-AAAA0001.js']) {
      const { text } = await go(worker, new FakeFetchEvent(new Request(ORIGIN + asset), 'cors'));
      expect(text).toBe(`/* ${asset} */`);
    }
  });

  it('keep() puts the base path in front of a path written from the root', async () => {
    vi.stubGlobal('registration', { scope: `${ORIGIN}/base/` });
    servePage('/base/checklist');
    const worker = await start({ basePath: '/base', fallback: undefined });
    await worker.keep(['/checklist', '/base/checklist']);
    expect(network.requestsFor('/base/checklist').length).toBe(4);
    expect(network.requestsFor('/checklist')).toEqual([]);
  });

  it('keep() fails for a page the server does not let it store', async () => {
    servePage('/plain', { offline: false });
    const worker = await start({ fallback: undefined });
    await expect(worker.keep('/plain')).rejects.toThrow(/\/plain/);
  });

  it('keep() stores nothing when clear() came while it fetched', async () => {
    servePage('/p');
    network.hold('/p');
    const worker = await start({ fallback: undefined });
    const kept = worker.keep('/p');
    void kept.catch(() => {});
    await network.arrival('/p');
    await worker.clear();
    network.release('/p');
    await expect(kept).rejects.toThrow(/visitor changed/);
    expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
  });

  it('keep() fails when the visitor changes between the pages it stores', async () => {
    network.route('/manual', (request) => {
      const data = request.headers.get('X-Netjes-Data') === '1';
      const headers = { 'Content-Type': data ? 'application/json' : 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': data ? 'B' : 'A' };
      return new Response(data ? '{"kind":"page"}' : html('/manual'), { headers });
    });
    const worker = await start({ fallback: undefined });
    await expect(worker.keep('/manual')).rejects.toThrow(/visitor changed/);
    expect(storage.holding(`${ORIGIN}/manual`)).toEqual([]);

    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/manual'] });
    worker.message(event);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:failed' }]);
  });

  it('keep() fails when the visitor changes at a later page, and stores nothing of that page', async () => {
    visitor = 'A';
    servePage('/a');
    network.route('/b', () => new Response(html('/b'), { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': 'B' } }));
    const worker = await start({ fallback: undefined });
    await expect(worker.keep(['/a', '/b'])).rejects.toThrow(/\/b/);
    expect(storage.holding(`${ORIGIN}/b`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
  });

  it('keep() fails when the pages are cleared after it stored the last one, before it answers', async () => {
    servePage('/a');
    const worker = await start({ fallback: undefined });
    let cleared: Promise<number> | undefined;
    storage.onWrite = (write) => {
      if (write.op === 'put' && write.cache.endsWith(':payloads') && !cleared) cleared = worker.clear();
    };
    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/a'] });
    worker.message(event);
    await event.done();
    await cleared;
    expect(event.port.messages).toEqual([{ type: 'netjes:failed' }]);
  });

  it('clear() deletes every stored page but keeps the fallback', async () => {
    servePage('/a');
    const worker = await start();
    await open(worker, '/a');
    await worker.clear();
    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('acknowledges netjes:keep on the port once the page is stored', async () => {
    servePage('/a');
    const worker = await start({ fallback: undefined });
    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/a'] });
    let storedWhenAcknowledged: string[] = [];
    event.port.onMessage = () => (storedWhenAcknowledged = storage.holding(`${ORIGIN}/a`));
    expect(worker.message(event)).toBe(true);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:done', generation: expect.any(Number) }]);
    expect(storedWhenAcknowledged).toHaveLength(2);
  });

  it('acknowledges netjes:clear on the port once nothing is stored', async () => {
    servePage('/a');
    const worker = await start({ fallback: undefined });
    await open(worker, '/a');
    const before = await worker.clear();
    await open(worker, '/a');
    const event = new FakeMessageEvent({ type: 'netjes:clear' });
    let storedWhenAcknowledged: string[] | undefined;
    event.port.onMessage = () => (storedWhenAcknowledged = storage.holding(`${ORIGIN}/a`));
    expect(worker.message(event)).toBe(true);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:done', generation: expect.any(Number) }]);
    expect((event.port.messages[0] as { generation: number }).generation).not.toBe(before);
    expect(storedWhenAcknowledged).toEqual([]);
  });

  it('answers netjes:failed when keeping failed', async () => {
    network.state = 'down';
    const worker = await start({ fallback: undefined });
    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/a'] });
    worker.message(event);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:failed' }]);
  });

  it('leaves other messages alone', async () => {
    const worker = await start({ fallback: undefined });
    for (const data of [null, 'netjes:clear', { type: 'app:sync' }, { type: 'netjes:keep', urls: '/a' }, { type: 'netjes:keep', urls: [1] }]) {
      const event = new FakeMessageEvent(data);
      expect(worker.message(event), JSON.stringify(data)).toBe(false);
      await event.done();
      expect(event.port.messages).toEqual([]);
    }
  });
});

describe('assets', () => {
  it('stores the built assets a stored document lists, and no others', async () => {
    servePage('/page', {
      assets: {
        stylesheets: ['/assets/app-AAAA0001.css', 'https://cdn.test/assets/font.css'],
        modulePreloads: ['/assets/chunk&#45;AAAA0001.js'],
        scripts: ['/assets/entry-AAAA0001.js', '/other/script.js'],
      },
    });
    serveAsset('/assets/app-AAAA0001.css');
    serveAsset('/assets/chunk-AAAA0001.js');
    serveAsset('/assets/entry-AAAA0001.js');
    serveAsset('/other/script.js');
    const worker = await start({ fallback: undefined });
    await open(worker, '/page');
    expect(network.requestsFor('/other/script.js')).toEqual([]);
    expect(network.requests.some((r) => r.url.startsWith('https://cdn.test'))).toBe(false);

    network.state = 'down';
    for (const asset of ['/assets/app-AAAA0001.css', '/assets/chunk-AAAA0001.js', '/assets/entry-AAAA0001.js']) {
      expect((await go(worker, new FakeFetchEvent(new Request(ORIGIN + asset), 'cors'))).text).toBe(`/* ${asset} */`);
    }
    expect((await go(worker, new FakeFetchEvent(new Request(`${ORIGIN}/assets/missing-AAAA0009.js`), 'cors'))).response.type).toBe('error');
  });

  it('leaves files under /assets without a build hash, or with a query, to the browser', async () => {
    const worker = await start({ fallback: undefined });
    for (const path of [
      '/assets/readme.txt',
      '/assets/app.js',
      '/assets/app-AAAA0001.js?x=1',
      '/assets/notes-AAAA0001.txt',
      '/assets/sub/app-AAAA0001.js',
      '/assets/sub%2Fapp-AAAA0001.js',
      '/assets/..%2Fapp-AAAA0001.js',
      '/assets/app%2DAAAA0001.js',
    ]) {
      const event = new FakeFetchEvent(new Request(ORIGIN + path), 'cors');
      expect(worker.handle(event), path).toBe(false);
    }
  });

  it('stores no listed asset without a build hash, and none that came by a redirect or with another status', async () => {
    servePage('/page', { assets: { scripts: ['/assets/readme.txt', '/assets/moved-AAAA0003.js', '/assets/made-AAAA0004.js', '/assets/app-AAAA0001.js'] } });
    serveAsset('/assets/readme.txt');
    serveAsset('/assets/app-AAAA0001.js');
    network.route('/assets/made-AAAA0004.js', () => new Response('made', { status: 201 }));
    network.route('/assets/moved-AAAA0003.js', () => {
      const response = new Response('<h1>Sign in</h1>', { headers: { 'Content-Type': 'text/html' } });
      Object.defineProperty(response, 'redirected', { value: true });
      return response;
    });
    const worker = await start({ fallback: undefined });
    await open(worker, '/page');
    expect(network.requestsFor('/assets/readme.txt')).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/moved-AAAA0003.js`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/made-AAAA0004.js`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/app-AAAA0001.js`)).toEqual([`netjes-offline:${ORIGIN}/:assets`]);
    await expect(worker.keep('/page')).rejects.toThrow(/assets/);
  });

  it('keep() fails when an asset fails once, without asking for it again', async () => {
    let answers = 0;
    network.route('/assets/busy-AAAA0010.js', () => (answers++ === 0 ? new Response('busy', { status: 503 }) : new Response('/* busy */', { headers: { 'Content-Type': 'text/javascript' } })));
    servePage('/page', { assets: { scripts: ['/assets/busy-AAAA0010.js'] } });
    const worker = await start({ fallback: undefined });
    await expect(worker.keep('/page')).rejects.toThrow(/assets/);
    expect(network.requestsFor('/assets/busy-AAAA0010.js')).toHaveLength(1);
  });

  it('fetches assets without cookies and stores none the server marked private or not to store', async () => {
    const listed = ['/assets/mine-AAAA0005.js', '/assets/never-AAAA0006.js', '/assets/later-AAAA0007.js', '/assets/field-AAAA0008.js', '/assets/sub%2Fapp-AAAA0001.js', '/assets/app-AAAA0001.js'];
    servePage('/page', { assets: { scripts: listed } });
    serveAsset('/assets/app-AAAA0001.js');
    serveAsset('/assets/sub%2Fapp-AAAA0001.js');
    network.route('/assets/later-AAAA0007.js', () => new Response('personal', { headers: { 'Cache-Control': 'max-age=60, private' } }));
    network.route('/assets/field-AAAA0008.js', () => new Response('personal', { headers: { 'Cache-Control': 'private="Set-Cookie", max-age=60' } }));
    network.route('/assets/mine-AAAA0005.js', () => new Response('personal', { headers: { 'Cache-Control': 'private, max-age=60' } }));
    network.route('/assets/never-AAAA0006.js', () => new Response('personal', { headers: { 'Cache-Control': 'No-Store' } }));
    const worker = await start({ fallback: undefined });
    await open(worker, '/page');
    expect(storage.holding(`${ORIGIN}/assets/mine-AAAA0005.js`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/never-AAAA0006.js`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/later-AAAA0007.js`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/field-AAAA0008.js`)).toEqual([]);
    expect(network.requestsFor('/assets/sub%2Fapp-AAAA0001.js')).toEqual([]);
    expect(storage.holding(`${ORIGIN}/assets/app-AAAA0001.js`)).toHaveLength(1);
    for (const request of network.requests.filter((r) => r.url.includes('/assets/'))) expect(request.credentials, request.url).toBe('omit');
  });

  it("keeps a stored document's assets after a deploy and drops those no stored document lists", async () => {
    servePage('/a', { assets: { scripts: ['/assets/a-AAAA0001.js'] } });
    servePage('/b', { assets: { scripts: ['/assets/b-AAAA0001.js'] } });
    serveAsset('/assets/a-AAAA0001.js');
    serveAsset('/assets/b-AAAA0001.js');
    serveAsset('/assets/b-AAAA0002.js');
    const worker = await start({ fallback: undefined });
    await open(worker, '/a');
    await open(worker, '/b');
    // A deploy: /b now lists its new build.
    servePage('/b', { assets: { scripts: ['/assets/b-AAAA0002.js'] } });
    await open(worker, '/b');

    network.state = 'down';
    const asset = async (path: string) => (await go(worker, new FakeFetchEvent(new Request(ORIGIN + path), 'cors'))).response;
    expect((await asset('/assets/a-AAAA0001.js')).ok).toBe(true);
    expect((await asset('/assets/b-AAAA0002.js')).ok).toBe(true);
    expect((await asset('/assets/b-AAAA0001.js')).type).toBe('error');
  });

  it("keeps the fallback's assets when no page is stored", async () => {
    servePage('/a', { assets: { scripts: ['/assets/a-AAAA0001.js'] } });
    serveAsset('/assets/a-AAAA0001.js');
    const worker = await start();
    await open(worker, '/a');
    await worker.clear();
    const activate = new FakeExtendableEvent();
    worker.activate(activate);
    await activate.done();

    network.state = 'down';
    expect((await go(worker, new FakeFetchEvent(new Request(`${ORIGIN}/assets/app-AAAA0001.css`), 'cors'))).response.ok).toBe(true);
    expect((await go(worker, new FakeFetchEvent(new Request(`${ORIGIN}/assets/a-AAAA0001.js`), 'cors'))).response.type).toBe('error');
  });
});

describe('registrations', () => {
  it('keeps the caches of two apps on one origin apart', async () => {
    servePage('/a/page');
    servePage('/b/page');
    vi.stubGlobal('registration', { scope: `${ORIGIN}/a/` });
    const a = await start({ basePath: '/a', fallback: undefined });
    vi.stubGlobal('registration', { scope: `${ORIGIN}/b/` });
    const b = await start({ basePath: '/b', fallback: undefined });
    await open(a, '/a/page');
    await open(b, '/b/page');

    const names = await storage.keys();
    expect(names.filter((name) => name.startsWith(`netjes-offline:${ORIGIN}/a/:`)).length).toBeGreaterThan(0);
    expect(names.filter((name) => name.startsWith(`netjes-offline:${ORIGIN}/b/:`)).length).toBeGreaterThan(0);
    expect(names.every((name) => name.startsWith(`netjes-offline:${ORIGIN}/a/:`) || name.startsWith(`netjes-offline:${ORIGIN}/b/:`))).toBe(true);

    await a.clear();
    visitor = 'B';
    servePage('/a/other', { offline: false });
    await open(a, '/a/other');
    const activate = new FakeExtendableEvent();
    a.activate(activate);
    await activate.done();

    network.state = 'down';
    expect((await open(b, '/b/page')).text).toContain('<h1>/b/page for anon</h1>');
    expect((await open(a, '/a/page')).response.type).toBe('error');
  });

  it('lists the caches a clear deletes in its state entry', async () => {
    const worker = await start({ fallback: undefined });
    await storeAsEach(worker, 'A', '/a');
    expect(await persisted()).toEqual({
      scope: 'A',
      generation: expect.any(Number),
      caches: [`netjes-offline:${ORIGIN}/:documents`, `netjes-offline:${ORIGIN}/:payloads`],
      changedAt: expect.any(Number),
      dropping: false,
    });
  });

  it('lets the page clear a worker with a cache name of its own, under the lock, while an answer is on its way', async () => {
    const worker = await start({ cacheName: 'my-app', fallback: undefined });
    await storeAsEach(worker, 'A', '/a');
    expect(await persisted('my-app')).toMatchObject({ caches: ['my-app:documents', 'my-app:payloads'] });
    servePage('/p');
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    expect(worker.handle(late)).toBe(true);
    await network.arrival('/p');
    await clearFromThePage();
    network.release('/p');
    await (await late.answer()).text();
    await late.done();

    expect(storage.holding(`${ORIGIN}/a`)).toEqual([]);
    expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
    network.state = 'down';
    expect((await open(worker, '/a')).response.type).toBe('error');
  });

  it('lets the page clear a request on its way before any page is stored', async () => {
    const worker = await start({ cacheName: 'my-app', fallback: undefined });
    servePage('/p');
    network.hold('/p');
    const late = navigation(`${ORIGIN}/p`);
    expect(worker.handle(late)).toBe(true);
    await network.arrival('/p');
    await clearFromThePage();
    network.release('/p');
    await (await late.answer()).text();
    await late.done();
    expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
  });

  it('makes a clear by the page wait for a store under way', async () => {
    const worker = await start({ cacheName: 'my-app', fallback: undefined });
    servePage('/a');
    await open(worker, '/a');
    await worker.clear();
    servePage('/p');
    const event = navigation(`${ORIGIN}/p`);
    // The store reads the state twice under the lock: once for the scope, once before it writes. Pause the second.
    let reads = 0;
    const state = storage.caches.get('my-app:state')!;
    const match = state.match.bind(state);
    let paused!: () => void;
    const reading = new Promise<void>((resolve) => (paused = resolve));
    let resume!: () => void;
    const pause = new Promise<void>((resolve) => (resume = resolve));
    state.match = async (request, options) => {
      const found = await match(request, options);
      if (locks.held.has('my-app:state') && ++reads === 2) {
        paused();
        await pause;
      }
      return found;
    };
    expect(worker.handle(event)).toBe(true);
    await reading;
    const cleared = clearFromThePage();
    await Promise.resolve();
    resume();
    await (await event.answer()).text();
    await event.done();
    await cleared;
    expect(storage.holding(`${ORIGIN}/p`)).toEqual([]);
  });

  it('takes a cache name of its own', async () => {
    servePage('/page');
    const worker = await start({ cacheName: 'my-app', fallback: undefined });
    await open(worker, '/page');
    expect(storage.holding(`${ORIGIN}/page`)).toEqual(['my-app:documents']);
  });
});
