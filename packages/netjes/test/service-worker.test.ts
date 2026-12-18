// @vitest-environment node
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { offlinePages, type OfflinePages, type OfflinePagesOptions } from '../src/service-worker.ts';
import { FakeCache, FakeCacheStorage, type Write } from './fakes/cache-storage.ts';
import { FakeExtendableEvent, FakeFetchEvent, FakeMessageEvent, navigation, payloadRequest } from './fakes/fetch-event.ts';
import { FakeNetwork } from './fakes/network.ts';
import { FakeLocks } from './fakes/web-locks.ts';

const ORIGIN = 'https://app.test';
/** The names the worker gives its caches under the registration `https://app.test/`, written out. */
const PAGES = 'netjes-offline:https://app.test/:pages:';
const LOCK = 'netjes-offline:https://app.test/:pages';
const ASSETS = 'netjes-offline:https://app.test/:assets';
const SHELL = 'netjes-offline:https://app.test/:shell';
const MARK = 'https://app.test/__netjes-offline/mark';

let storage: FakeCacheStorage;
let network: FakeNetwork;
/** Who the server takes the visitor for: the scope it sends on every page response. */
let visitor: string;
let locks: FakeLocks;
/** How many times the server answered each path: the answer's number is in its body. */
let answers: Map<string, number>;

beforeEach(() => {
  storage = new FakeCacheStorage();
  network = new FakeNetwork(ORIGIN);
  visitor = 'anon';
  answers = new Map();
  serveFallback();
  vi.stubGlobal('caches', storage);
  vi.stubGlobal('fetch', network.fetch);
  vi.stubGlobal('registration', { scope: `${ORIGIN}/` });
  // Web Locks, as every current browser has them in a worker; a test without them says so.
  locks = new FakeLocks();
  vi.stubGlobal('navigator', { locks });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

type Assets = { stylesheets?: string[]; modulePreloads?: string[]; scripts?: string[] };

/** A document as Netjes renders one: React writes the asset tags in the head, with a nonce. */
function html(title: string, assets: Assets = {}, body = '') {
  const tags = [
    ...(assets.stylesheets ?? []).map((href) => `<link rel="stylesheet" href="${href}" nonce="n0"/>`),
    ...(assets.modulePreloads ?? []).map((href) => `<link rel="modulepreload" href="${href}" nonce="n0"/>`),
    ...(assets.scripts ?? []).map((src) => `<script type="module" src="${src}" async="" nonce="n0"></script>`),
  ];
  return `<!DOCTYPE html><html lang="en"><head><meta charSet="utf-8"/>${tags.join('')}</head><body><h1>${title}</h1>${body}</body></html>`;
}

type PageSpec = {
  /** `X-Netjes-Offline: 1`, as on an opted-in page; true by default. */
  offline?: boolean;
  /** The scope header; by default the current visitor's, `null` for none. */
  scope?: string | null;
  assets?: Assets;
};

/** A page that answers both a document and a payload request, as Netjes does at one URL, numbering its answers. */
function servePage(path: string, spec: PageSpec = {}) {
  network.route(path, pageAnswer(path, spec));
}

/** How the server answers `path` as `servePage` serves it, for a route that answers some requests otherwise. */
function pageAnswer(path: string, spec: PageSpec = {}) {
  return (request: Request) => {
    const answer = (answers.get(path) ?? 0) + 1;
    answers.set(path, answer);
    const scope = spec.scope === undefined ? visitor : spec.scope;
    const headers = new Headers({ 'Cache-Control': 'no-store, private', Vary: 'X-Netjes-Data, X-Netjes-Segments' });
    if (scope !== null) headers.set('X-Netjes-Offline-Scope', scope);
    if (spec.offline ?? true) headers.set('X-Netjes-Offline', '1');
    if (request.headers.get('X-Netjes-Data')) {
      headers.set('Content-Type', 'application/json; charset=utf-8');
      headers.set('X-Netjes-Now', String(Date.now()));
      return new Response(JSON.stringify({ kind: 'page', url: path, visitor: scope, answer }), { headers });
    }
    headers.set('Content-Type', 'text/html; charset=utf-8');
    return new Response(html(`${path} for ${scope}`, spec.assets, `<p>answer ${answer}</p>`), { headers });
  };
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

/** The page caches that exist, as `caches.keys()` lists them. */
const pageCaches = (prefix = PAGES) => [...storage.caches.keys()].filter((name) => name.startsWith(prefix));

/** The keys a page cache holds a page under: never the page's own URL. */
const documentKey = (path: string) => `${ORIGIN}/__netjes-offline/document?url=${encodeURIComponent(ORIGIN + path)}`;
const payloadKey = (path: string) => `${ORIGIN}/__netjes-offline/payload?url=${encodeURIComponent(ORIGIN + path)}`;

/** Every cache, reachable by name, that holds the document or the payload of `path`. */
const storedIn = (path: string) => [...new Set([...storage.holding(documentKey(path)), ...storage.holding(payloadKey(path)), ...storage.holding(ORIGIN + path)])];

/** Whether `name` is, as a whole, a page cache of the registration whose page caches start with `prefix`. */
const isPageCache = (name: string, prefix = PAGES) => name.startsWith(prefix) && /^[A-Za-z0-9_-]{1,64}:[0-9a-f]{32}$/.test(name.slice(prefix.length));

/** What `clearOffline()` does in the page: deletes the app's page caches by name until a listing shows none. */
async function clearByThePage(prefix = PAGES) {
  for (;;) {
    const names = (await storage.keys()).filter((name) => isPageCache(name, prefix));
    if (names.length === 0) return;
    await Promise.all(names.map((name) => storage.delete(name)));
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

/** Loads each page and its payload as `who`, so they are stored. */
async function storeAs(worker: OfflinePages, who: string, ...paths: string[]) {
  visitor = who;
  for (const path of paths) {
    servePage(path);
    await open(worker, path);
    await data(worker, path);
  }
}

/** A page load of `/p` the server answered as `visitor`, held on its way back until `release(event)`. */
async function heldOnItsWay(worker: OfflinePages, path = '/p') {
  servePage(path);
  network.hold(path);
  const event = navigation(ORIGIN + path);
  expect(worker.handle(event)).toBe(true);
  await network.arrival(path);
  return event;
}

async function release(event: FakeFetchEvent, path = '/p') {
  network.release(path);
  await (await event.answer()).text();
  await event.done();
}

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
  it('keeps a document and a payload of one URL apart, apart from a document whose query looks like a payload, and apart from the mark', async () => {
    servePage('/page');
    servePage('/page?__netjes-data=1');
    servePage('/__netjes-offline/mark');
    const worker = await start();
    await open(worker, '/page');
    await data(worker, '/page');
    await open(worker, '/page?__netjes-data=1');
    await open(worker, '/__netjes-offline/mark');
    await data(worker, '/__netjes-offline/mark');

    network.state = 'down';
    expect((await open(worker, '/page')).text).toContain('<h1>/page for anon</h1>');
    expect(JSON.parse((await data(worker, '/page')).text)).toMatchObject({ kind: 'page', url: '/page', visitor: 'anon' });
    expect((await open(worker, '/page?__netjes-data=1')).text).toContain('<h1>/page?__netjes-data=1 for anon</h1>');
    expect((await open(worker, '/__netjes-offline/mark')).text).toContain('<h1>/__netjes-offline/mark for anon</h1>');
    expect(JSON.parse((await data(worker, '/__netjes-offline/mark')).text).url).toBe('/__netjes-offline/mark');
    // The mark is still the worker's: the cache still takes pages.
    network.state = 'up';
    servePage('/later');
    await open(worker, '/later');
    expect(storedIn('/later')).toEqual(pageCaches());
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
    expect(await (await storage.match(documentKey('/page'), { cacheName: pageCaches()[0] }))?.text()).toContain('answer 2');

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
    expect(network.requestsFor('/page')).toHaveLength(3);
    expect(await (await storage.match(documentKey('/page'), { cacheName: pageCaches()[0] }))?.text()).toContain('answer 3');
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
    await vi.advanceTimersByTimeAsync(5000);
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
      expect(storedIn(path)).toEqual([]);
    }
  });

  it('stores only on the exact mark, and no answer that came by a redirect', async () => {
    servePage('/first');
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
    await open(worker, '/first');
    for (const path of ['/zero', '/true', '/twice', '/moved']) await open(worker, path);
    for (const path of ['/zero', '/true', '/twice', '/moved']) expect(storedIn(path), path).toEqual([]);
    expect(storedIn('/first')).toHaveLength(1);
  });

  it('stores no marked page that answered anything but a 200', async () => {
    servePage('/first');
    const statuses = [201, 203, 404, 500];
    for (const status of statuses) {
      network.route(`/status-${status}`, (request) => {
        const json = request.headers.get('X-Netjes-Data') === '1';
        const headers = { 'Content-Type': json ? 'application/json' : 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': 'anon' };
        return new Response(json ? '{"kind":"page"}' : html(`status ${status}`), { status, headers });
      });
    }
    const worker = await start();
    await open(worker, '/first');
    expect(storedIn('/first')).toHaveLength(1);
    for (const status of statuses) {
      await open(worker, `/status-${status}`);
      await data(worker, `/status-${status}`);
    }
    for (const status of statuses) expect(storedIn(`/status-${status}`), String(status)).toEqual([]);
    expect(pageCaches()).toHaveLength(1);
  });

  it('stores a streamed payload once its last line arrived', async () => {
    servePage('/first');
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
    await open(worker, '/first');
    const event = payloadRequest(`${ORIGIN}/streamed`);
    worker.handle(event);
    const response = await event.answer();
    const reader = response.body!.getReader();
    push('{"kind":"page"}');
    await reader.read();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(storedIn('/streamed')).toEqual([]);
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

describe('one visitor at a time', () => {
  it('clears the previous visitor’s pages on a streamed response without storing the parts', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    network.route('/other', () => new Response('{"kind":"layout"}\n{"kind":"page"}\n', {
      headers: { 'Content-Type': 'application/x-ndjson', 'Cache-Control': 'no-store, private', 'X-Netjes-Offline-Scope': 'B' },
    }));
    expect((await data(worker, '/other', { 'X-Netjes-Parts': '1' })).text).toContain('"layout"');
    expect(storage.holding(payloadKey('/other'))).toEqual([]);
    expect(storage.holding(documentKey('/a'))).toEqual([]);
    expect(storage.holding(payloadKey('/a'))).toEqual([]);
    network.state = 'down';
    expect((await data(worker, '/a')).text).not.toContain('"visitor":"A"');
  });

  it.each(['A', 'B', 'anon'])('checks visitor %s before the end of a layout stream', async scope => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    let body!: ReadableStreamDefaultController<Uint8Array>;
    network.route('/other', () => new Response(new ReadableStream<Uint8Array>({
      start(controller) {
        body = controller;
        controller.enqueue(new TextEncoder().encode('{"kind":"layout"}\n'));
      },
    }), { headers: { 'Content-Type': 'application/x-ndjson', 'X-Netjes-Offline-Scope': scope } }));
    const event = payloadRequest(ORIGIN + '/other', { 'X-Netjes-Parts': '1' });
    expect(worker.handle(event)).toBe(true);
    const response = await event.answer();
    await event.done();
    expect(storage.holding(payloadKey('/a')).length).toBe(scope === 'A' ? 1 : 0);
    expect(storage.holding(payloadKey('/other'))).toEqual([]);
    body.error(new Error('interrupted'));
    await expect(response.text()).rejects.toThrow();
  });

  it("stores a visitor's pages in one cache named after the scope", async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a', '/b');
    const names = pageCaches();
    expect(names).toHaveLength(1);
    expect(names[0]).toMatch(/^netjes-offline:https:\/\/app\.test\/:pages:A:[0-9a-f]{32}$/);
    for (const path of ['/a', '/b']) {
      expect(storage.holding(documentKey(path))).toEqual(names);
      expect(storage.holding(payloadKey(path))).toEqual(names);
    }
    expect(storage.holding(MARK)).toEqual(names);
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>/a for A</h1>');
    expect(JSON.parse((await data(worker, '/b')).text).visitor).toBe('A');
  });

  it('opens a cache for a new visitor without storing the answer that opened it, and stores the answer it asks for next', async () => {
    const worker = await start();
    const event = await heldOnItsWay(worker);
    network.release('/p');
    expect((await (await event.answer()).text())).toContain('answer 1');
    await network.arrival('/p');
    const [name] = pageCaches();
    expect(pageCaches()).toHaveLength(1);
    expect(name).toMatch(/:pages:anon:[0-9a-f]{32}$/);
    expect([...storage.caches.get(name!)!.entries.keys()]).toEqual([MARK]);
    network.release('/p');
    await event.done();

    expect(network.requestsFor('/p')).toHaveLength(2);
    expect(network.requestsFor('/p')[1]?.headers.get('Accept')).toContain('text/html');
    expect(await (await storage.match(documentKey('/p'), { cacheName: name! }))?.text()).toContain('answer 2');
  });

  it('stores the first marked page as it comes when an unmarked page opened the cache before its request began', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    visitor = 'B';
    servePage('/other', { offline: false });
    await open(worker, '/other');
    const [name] = pageCaches();
    expect(name).toContain(':pages:B:');
    expect([...storage.caches.get(name!)!.entries.keys()]).toEqual([MARK]);

    servePage('/m');
    await open(worker, '/m');
    expect(network.requestsFor('/m')).toHaveLength(1);
    expect(pageCaches()).toEqual([name]);
    expect(await (await storage.match(documentKey('/m'), { cacheName: name! }))?.text()).toContain('answer 1');
    await data(worker, '/m');
    expect(network.requestsFor('/m')).toHaveLength(2);
    expect(storage.holding(payloadKey('/m'))).toEqual([name]);
  });

  it('asks once more for the first marked page when an unmarked page opened the cache while it was on its way, and stores that answer', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    await worker.clear();
    // Begun with no cache; an unmarked page for the same visitor opens one before the answer arrives.
    const first = await heldOnItsWay(worker, '/first');
    servePage('/other', { offline: false });
    await open(worker, '/other');
    const [name] = pageCaches();
    expect(name).toContain(':pages:A:');

    network.release('/first');
    expect(await (await first.answer()).text()).toContain('answer 1');
    // The worker asks again (held too, so released here), or finishes without asking.
    const askedAgain = await Promise.race([network.arrival('/first').then(() => true), first.done().then(() => false)]);
    if (askedAgain) network.release('/first');
    await first.done();

    expect(network.requestsFor('/first')).toHaveLength(2);
    expect(pageCaches()).toEqual([name]);
    expect(await (await storage.match(documentKey('/first'), { cacheName: name! }))?.text()).toContain('answer 2');
  });

  it('asks once more for a marked page begun before its visitor\'s cache existed when a second marked page opened it and was stored first', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/before');
    await clearByThePage();
    // /first begins with no cache, and its body stays open while /second opens A's cache and is stored.
    let finish = () => {};
    network.route('/first', () => new Response(new ReadableStream({
      start(controller) {
        controller.enqueue(new TextEncoder().encode(html('first')));
        finish = () => controller.close();
      },
    }), { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline-Scope': 'A', 'X-Netjes-Offline': '1' } }));
    const first = navigation(ORIGIN + '/first');
    expect(worker.handle(first)).toBe(true);
    const reader = (await first.answer()).body!.getReader();
    expect(new TextDecoder().decode((await reader.read()).value)).toContain('<h1>first</h1>');
    servePage('/second');
    await open(worker, '/second');
    const [name] = pageCaches();
    expect(storage.holding(documentKey('/second'))).toEqual([name]);

    servePage('/first');
    finish();
    await first.done();
    expect(network.requestsFor('/first')).toHaveLength(2);
    expect(pageCaches()).toEqual([name]);
    expect(await (await storage.match(documentKey('/first'), { cacheName: name! }))?.text()).toContain('answer 1');
  });

  it('asks again once, and not again when that answer opens a cache too', async () => {
    network.route('/p', () => {
      const answer = (answers.get('/p') ?? 0) + 1;
      answers.set('/p', answer);
      return new Response(html(`answer ${answer}`), { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': answer === 1 ? 'A' : 'B' } });
    });
    const worker = await start();
    await open(worker, '/p');
    expect(network.requestsFor('/p')).toHaveLength(2);
    const names = pageCaches();
    expect(names).toHaveLength(1);
    expect(names[0]).toContain(':pages:B:');
    expect(storedIn('/p')).toEqual([]);
  });

  it('deletes every stored page when a page arrives for another visitor, before it opens their cache', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a', '/b');
    const [before] = pageCaches();
    const writes: Write[] = [];
    storage.onWrite = (write) => writes.push(write);
    visitor = 'B';
    servePage('/other', { offline: false });
    await open(worker, '/other');

    const [after] = pageCaches();
    expect(pageCaches()).toHaveLength(1);
    expect(after).toContain(':pages:B:');
    const dropped = writes.findIndex((w) => w.op === 'drop' && w.cache === before);
    const created = writes.findIndex((w) => w.op === 'create' && w.cache === after);
    expect(dropped).toBeGreaterThanOrEqual(0);
    expect(dropped).toBeLessThan(created);
    network.state = 'down';
    for (const path of ['/a', '/b']) {
      expect((await open(worker, path)).text).toContain('You are offline');
      expect((await data(worker, path)).response.type).toBe('error');
      expect(storedIn(path)).toEqual([]);
    }
  });

  it('deletes every stored page when a marked page for another visitor arrives and its body fails on the way', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    expect(pageCaches()).toHaveLength(1);
    network.route('/broken', () => {
      const body = new ReadableStream<Uint8Array>({
        start(controller) {
          controller.enqueue(new TextEncoder().encode('<!DOCTYPE html><html><body><h1>for B'));
          controller.error(new TypeError('network error'));
        },
      });
      return new Response(body, { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': 'B' } });
    });
    const event = navigation(`${ORIGIN}/broken`);
    expect(worker.handle(event)).toBe(true);
    await (await event.answer()).text().catch(() => '');
    await event.done();

    const names = pageCaches();
    expect(names.every((name) => name.includes(':pages:B:'))).toBe(true);
    expect(storedIn('/broken')).toEqual([]);
    // Not stored because its body failed, not only because B had no cache as it began: not asked for again.
    expect(network.requestsFor('/broken')).toHaveLength(1);
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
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

  it('deletes every stored page on the scope unknown and on a scope it cannot read, and opens no cache', async () => {
    for (const scope of ['unknown', 'a:b', 'x y', '', 'a'.repeat(65), 'é']) {
      storage = new FakeCacheStorage();
      vi.stubGlobal('caches', storage);
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      expect(pageCaches(), scope).toHaveLength(1);
      network.route('/odd', () => new Response(html('/odd'), { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': scope } }));
      await open(worker, '/odd');
      expect(pageCaches(), scope).toEqual([]);
    }
  });

  it('does nothing for a response without a scope', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const names = pageCaches();
    servePage('/none', { scope: null });
    await open(worker, '/none');
    await data(worker, '/none');
    expect(pageCaches()).toEqual(names);
    expect(storedIn('/none')).toEqual([]);
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>/a for A</h1>');
  });

  it("stores no answer whose request began before its visitor's cache existed, and asks for that page once more", async () => {
    const worker = await start();
    visitor = 'A';
    const late = await heldOnItsWay(worker);
    await storeAs(worker, 'A', '/q');
    const names = pageCaches();
    network.release('/p');
    expect(await (await late.answer()).text()).toContain('answer 1');
    // The answer that came is not stored: the worker asks again, and that request begins with A's cache there.
    await network.arrival('/p');
    expect(storedIn('/p')).toEqual([]);
    network.release('/p');
    await late.done();

    expect(pageCaches()).toEqual(names);
    expect(network.requestsFor('/p')).toHaveLength(2);
    expect(await (await storage.match(documentKey('/p'), { cacheName: names[0]! }))?.text()).toContain('answer 2');
  });

  describe("leaves a newer visitor's pages when a late answer for the visitor before arrives", () => {
    it('begun under A, arriving after an anonymous answer', async () => {
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      const late = await heldOnItsWay(worker);
      await storeAs(worker, 'anon', '/r');
      const names = pageCaches();
      await release(late);

      expect(pageCaches()).toEqual(names);
      expect(storedIn('/p')).toEqual([]);
      network.state = 'down';
      expect((await open(worker, '/p')).text).toContain('You are offline');
      expect((await open(worker, '/a')).text).toContain('You are offline');
      expect((await open(worker, '/r')).text).toContain('<h1>/r for anon</h1>');
    });

    it('begun under A, arriving after an answer for B', async () => {
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      const late = await heldOnItsWay(worker);
      await storeAs(worker, 'B', '/r');
      const names = pageCaches();
      await release(late);

      expect(pageCaches()).toEqual(names);
      expect(storedIn('/p')).toEqual([]);
      network.state = 'down';
      expect((await open(worker, '/r')).text).toContain('<h1>/r for B</h1>');
    });

    it('begun under A in one worker, arriving after a second worker over the same caches saw an anonymous answer', async () => {
      const first = await start();
      await storeAs(first, 'A', '/a');
      const late = await heldOnItsWay(first);
      const second = offlinePages({ fallback: '/offline' });
      await storeAs(second, 'anon', '/r');
      const names = pageCaches();
      await release(late);

      expect(pageCaches()).toEqual(names);
      expect(storedIn('/p')).toEqual([]);
      network.state = 'down';
      expect((await open(second, '/p')).text).toContain('You are offline');
      expect((await open(first, '/r')).text).toContain('<h1>/r for anon</h1>');
    });
  });

  it('serves no stored page when two page caches exist, and replaces both at the next answer, which it does not store', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const [first] = pageCaches();
    const second = `${PAGES}B:${'f'.repeat(32)}`;
    const other = await storage.open(second);
    await other.put(MARK, new Response(''));
    await other.put(documentKey('/a'), new Response(html('/a for B'), { headers: { 'Content-Type': 'text/html' } }));

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(worker, '/a')).response.type).toBe('error');

    network.state = 'up';
    visitor = 'A';
    servePage('/x');
    await open(worker, '/x');
    const names = pageCaches();
    expect(names).toHaveLength(1);
    expect(names[0]).toContain(':pages:A:');
    expect(names).not.toContain(first);
    expect(names).not.toContain(second);
    // A cache of A was one of the two as /x began: its answer is not stored, and not asked for again.
    expect(network.requestsFor('/x')).toHaveLength(1);
    expect(storedIn('/x')).toEqual([]);
  });

  it.each([
    ['', false],
    [', also when the page cleared every page cache while the worker replaced them', true],
  ])('does not ask again for a marked page when a cache of its visitor was one of two as its request began%s', async (_when, clearMeanwhile) => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const other = await storage.open(`${PAGES}B:${'b'.repeat(32)}`);
    await other.put(MARK, new Response(''));
    expect(pageCaches()).toHaveLength(2);
    let cleared = false;
    if (clearMeanwhile) {
      const drop = storage.delete.bind(storage);
      vi.spyOn(storage, 'delete').mockImplementation(async (name) => {
        if (!cleared) {
          cleared = true;
          await clearByThePage();
          expect(pageCaches()).toEqual([]);
        }
        return drop(name);
      });
    }

    servePage('/x');
    await open(worker, '/x');

    expect(cleared).toBe(clearMeanwhile);
    expect(network.requestsFor('/x')).toHaveLength(1);
    expect(pageCaches()).toEqual([expect.stringContaining(':pages:A:')]);
    expect(storedIn('/x')).toEqual([]);
  });

  it('serves a stored page after a restart, and drops it when the first answer after it is for another visitor', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const restarted = offlinePages({ fallback: '/offline' });
    network.state = 'down';
    expect((await open(restarted, '/a')).text).toContain('<h1>/a for A</h1>');

    network.state = 'up';
    const again = offlinePages({ fallback: '/offline' });
    visitor = 'B';
    servePage('/other', { offline: false });
    await open(again, '/other');
    expect(storedIn('/a')).toEqual([]);
    network.state = 'down';
    expect((await open(again, '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('deletes a cache its own open re-created, and stores nothing in it', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    let once = true;
    storage.before = (call, name) => {
      if (call === 'open' && name.startsWith(PAGES) && once) {
        once = false;
        storage.deleteNow(PAGES);
      }
    };
    // A payload: storing a document also reads the page cache for its assets, which would find the empty cache too.
    servePage('/b');
    await data(worker, '/b');
    expect(once).toBe(false);
    expect(pageCaches()).toEqual([]);
    expect(storedIn('/b')).toEqual([]);
  });
});

describe('a clear', () => {
  it('clear() deletes every page cache and keeps the fallback and the assets', async () => {
    servePage('/a', { assets: { scripts: ['/assets/a-AAAA0001.js'] } });
    serveAsset('/assets/a-AAAA0001.js');
    const worker = await start();
    await open(worker, '/a');
    expect(pageCaches()).toHaveLength(1);
    await worker.clear();
    expect(pageCaches()).toEqual([]);
    expect(storage.caches.has(SHELL)).toBe(true);
    expect(storage.caches.has(ASSETS)).toBe(true);
    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await go(worker, new FakeFetchEvent(new Request(`${ORIGIN}/assets/app-AAAA0001.css`), 'cors'))).response.ok).toBe(true);
  });

  it('clear() lists again after deleting, and deletes a cache that appeared meanwhile', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const appeared = `${PAGES}B:${'e'.repeat(32)}`;
    let once = true;
    storage.onWrite = (write) => {
      if (write.op === 'drop' && once) {
        once = false;
        storage.caches.set(appeared, new FakeCache(appeared, storage));
      }
    };
    await worker.clear();
    expect(once).toBe(false);
    expect(pageCaches()).toEqual([]);
  });

  /**
   * A page of A on its way while the pages are cleared, at three points: then nothing of it may be stored. A clear that
   * takes the lock (`waits`) cannot run between two steps of a write: asked for there, it runs once the write is done.
   */
  async function clearedOnItsWay(clear: (worker: OfflinePages) => Promise<void>, waits = false) {
    // Between the request and the answer.
    {
      network = new FakeNetwork(ORIGIN);
      vi.stubGlobal('fetch', network.fetch);
      serveFallback();
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      const late = await heldOnItsWay(worker);
      await clear(worker);
      await release(late);
      expect(pageCaches(), 'between the request and the answer').toEqual([]);
      expect(storedIn('/p')).toEqual([]);
    }
    // Between the listing under the lock and the open.
    {
      storage = new FakeCacheStorage();
      vi.stubGlobal('caches', storage);
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      let once = true;
      let cleared: Promise<void> | undefined;
      storage.before = async (call, name) => {
        if (call === 'open' && name.startsWith(PAGES) && once) {
          once = false;
          cleared = clear(worker);
          if (!waits) await cleared;
        }
      };
      servePage('/q');
      await data(worker, '/q');
      await cleared;
      expect(once).toBe(false);
      expect(pageCaches(), 'between the listing and the open').toEqual([]);
      expect(storedIn('/q')).toEqual([]);
    }
    // Between the mark check and the put: the entry lands in the deleted cache, which no name reaches.
    {
      storage = new FakeCacheStorage();
      vi.stubGlobal('caches', storage);
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      let once = true;
      let cleared: Promise<void> | undefined;
      storage.before = async (call, name, key) => {
        if (call === 'put' && name.startsWith(PAGES) && key === documentKey('/r') && once) {
          once = false;
          cleared = clear(worker);
          if (!waits) await cleared;
        }
      };
      servePage('/r');
      await open(worker, '/r');
      await cleared;
      expect(once).toBe(false);
      expect((await storage.keys()).filter((name) => name.startsWith(PAGES)), 'between the mark check and the put').toEqual([]);
      expect(storedIn('/r')).toEqual([]);
    }
  }

  it('stores no answer that was on its way when the pages were cleared', async () => {
    await clearedOnItsWay((worker) => worker.clear(), true);
  });

  it('a clear by the page, with no lock and no message, gives the same', async () => {
    await clearedOnItsWay(() => clearByThePage());
    expect(locks.requested.filter((name) => name !== LOCK)).toEqual([]);
  });

  it('stores no answer that was on its way when nothing was stored yet and the pages were cleared', async () => {
    for (const clear of [(worker: OfflinePages) => worker.clear(), () => clearByThePage()]) {
      storage = new FakeCacheStorage();
      vi.stubGlobal('caches', storage);
      answers = new Map();
      const worker = await start();
      const late = await heldOnItsWay(worker);
      await clear(worker);
      network.release('/p');
      await (await late.answer()).text();
      // The answer on its way opens an empty cache, and the worker asks for the page again.
      await network.arrival('/p');
      const [name] = pageCaches();
      expect([...storage.caches.get(name!)!.entries.keys()]).toEqual([MARK]);
      network.release('/p');
      await late.done();
      expect(await (await storage.match(documentKey('/p'), { cacheName: name! }))?.text()).toContain('answer 2');
    }
  });

  it("does not ask again for an answer that was on its way when the pages were cleared, when a later page opened the visitor's cache again", async () => {
    for (const clear of [(worker: OfflinePages) => worker.clear(), () => clearByThePage()]) {
      storage = new FakeCacheStorage();
      vi.stubGlobal('caches', storage);
      network = new FakeNetwork(ORIGIN);
      vi.stubGlobal('fetch', network.fetch);
      serveFallback();
      answers = new Map();
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      // /p begins while A's cache is there; the clear deletes it, and /q, loaded after the clear, opens A's cache again.
      const late = await heldOnItsWay(worker);
      await clear(worker);
      await storeAs(worker, 'A', '/q');
      const names = pageCaches();
      expect(names).toHaveLength(1);

      network.release('/p');
      await (await late.answer()).text();
      const next = await Promise.race([late.done().then(() => 'done'), network.arrival('/p').then(() => 'asked again')]);
      if (next === 'asked again') {
        network.release('/p');
        await late.done();
      }

      expect(next).toBe('done');
      expect(network.requestsFor('/p')).toHaveLength(1);
      expect(pageCaches()).toEqual(names);
      expect(storedIn('/p')).toEqual([]);
    }
  });

  it("asks once more for a page begun with no cache of its visitor when a cache of its visitor was opened and cleared on its way, and stores that answer by the same rule as any other", async () => {
    const worker = await start();
    visitor = 'A';
    const late = await heldOnItsWay(worker, '/late');
    await storeAs(worker, 'A', '/other');
    expect(storedIn('/other')).toHaveLength(1);
    await clearByThePage();
    expect(pageCaches()).toEqual([]);

    network.release('/late');
    expect(await (await late.answer()).text()).toContain('answer 1');
    // No cache of A as /late began, and one once its answer arrived (that answer opened it): one new request, begun after
    // the clear, with A's cache there alone, so it is stored.
    await network.arrival('/late');
    expect(storedIn('/late')).toEqual([]);
    network.release('/late');
    await late.done();

    expect(network.requestsFor('/late')).toHaveLength(2);
    const [name] = pageCaches();
    expect(pageCaches()).toHaveLength(1);
    expect(await (await storage.match(documentKey('/late'), { cacheName: name! }))?.text()).toContain('answer 2');
  });

  it('two clears at once leave nothing', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const late = await heldOnItsWay(worker);
    await Promise.all([worker.clear(), clearByThePage(), worker.clear()]);
    await release(late);
    expect(pageCaches()).toEqual([]);
    expect(storedIn('/a')).toEqual([]);
    expect(storedIn('/p')).toEqual([]);
  });
});

describe('Web Locks', () => {
  it('creates, deletes and stores into page caches only under the lock; the page deletes without one', async () => {
    const outside: string[] = [];
    storage.onWrite = (write) => {
      if (write.cache.startsWith(PAGES) && !locks.held.has(LOCK)) outside.push(`${write.op} ${write.cache}`);
    };
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    await worker.clear();
    await storeAs(worker, 'B', '/b');
    servePage('/c');
    await worker.keep('/c');
    const activate = new FakeExtendableEvent();
    worker.activate(activate);
    await activate.done();
    expect(outside).toEqual([]);
    expect(locks.requested).toContain(LOCK);

    await clearByThePage();
    expect(outside).toEqual([expect.stringMatching(/^drop .*:pages:B:[0-9a-f]{32}$/)]);
  });

  it('runs no two steps on the page caches at once: each runs under the lock, from its first call to its last', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    // Every call on a page cache, with the grant of the lock it ran under.
    const calls: { holder: number | undefined; call: string }[] = [];
    const record = (call: string) => calls.push({ holder: locks.holders.get(LOCK), call });
    const listing = storage.keys.bind(storage);
    vi.spyOn(storage, 'keys').mockImplementation(async () => {
      record('list');
      return listing();
    });
    const reading = storage.match.bind(storage);
    vi.spyOn(storage, 'match').mockImplementation(async (request, options) => {
      if (options?.cacheName?.startsWith(PAGES)) record('read');
      return reading(request, options);
    });
    storage.onWrite = (write) => {
      if (write.cache.startsWith(PAGES) && write.op !== 'put') record(write.op);
    };
    // A write of /b, held between its open and its put, while an offline read, a change of visitor, a clear, keep() and
    // the asset clean-up are asked for.
    servePage('/b');
    servePage('/c', { scope: 'B', offline: false });
    servePage('/k');
    network.route('/a', () => {
      throw new TypeError('Failed to fetch');
    });
    const overlapping: Promise<unknown>[] = [];
    storage.before = async (call, name, key) => {
      if (!name.startsWith(PAGES)) return;
      record(call);
      if (call !== 'put' || key !== payloadKey('/b') || overlapping.length > 0) return;
      const waiting = locks.contended(LOCK);
      const activate = new FakeExtendableEvent();
      worker.activate(activate);
      overlapping.push(data(worker, '/a'), open(worker, '/c'), worker.clear(), worker.keep('/k').catch(() => {}), activate.done());
      await Promise.race([Promise.all(overlapping), waiting]);
    };
    await data(worker, '/b');
    await Promise.all(overlapping);

    expect(overlapping).toHaveLength(5);
    expect(calls.filter(({ holder }) => holder === undefined)).toEqual([]);
    // Each grant's calls come in one run: none comes back after another grant's.
    const runs = calls.map(({ holder }) => holder).filter((holder, i, all) => i === 0 || holder !== all[i - 1]);
    expect(new Set(runs).size).toBe(runs.length);
  });

  it('without Web Locks stores no page, serves none that is there, and still shows the fallback', async () => {
    const first = await start();
    await storeAs(first, 'A', '/a');
    const names = pageCaches();
    vi.stubGlobal('navigator', {});
    const restarted = await start();
    await storeAs(restarted, 'A', '/b');
    await storeAs(restarted, 'B', '/c');
    expect(pageCaches()).toEqual(names);
    expect(storedIn('/b')).toEqual([]);
    expect(storedIn('/c')).toEqual([]);

    network.state = 'down';
    expect((await open(restarted, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(restarted, '/a')).response.type).toBe('error');
    expect((await go(restarted, new FakeFetchEvent(new Request(`${ORIGIN}/assets/app-AAAA0001.css`), 'cors'))).response.ok).toBe(true);
  });

  it('keep() rejects without Web Locks', async () => {
    vi.stubGlobal('navigator', {});
    servePage('/a');
    const worker = await start({ fallback: undefined });
    await expect(worker.keep('/a')).rejects.toThrow(/Web Locks/);
    expect(network.requestsFor('/a')).toEqual([]);
    expect(pageCaches()).toEqual([]);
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

  it('still answers from the network, and stores nothing, when the caches cannot be listed', async () => {
    servePage('/page');
    const worker = await start({ fallback: undefined });
    storage.failNext('keys', 100);
    expect((await open(worker, '/page')).text).toContain('<h1>/page for anon</h1>');
    expect(JSON.parse((await data(worker, '/page')).text).url).toBe('/page');
    expect(pageCaches()).toEqual([]);
    expect(storedIn('/page')).toEqual([]);
  });

  it('serves no stored page after it could not list the caches, and deletes them all at the next request', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    storage.failNext('keys');
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    expect((await open(worker, '/signed-out')).text).toContain('/signed-out for anon');
    expect(pageCaches()).toHaveLength(1);

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect(pageCaches()).toEqual([]);
  });

  it('serves no stored page while a delete keeps failing, and deletes once it can', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    storage.failNext('delete', 100);
    visitor = 'anon';
    servePage('/signed-out', { offline: false });
    await open(worker, '/signed-out');
    expect(storedIn('/a')).toHaveLength(1);

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(worker, '/a')).response.type).toBe('error');
    expect(storedIn('/a')).toHaveLength(1);

    storage.heal();
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect(pageCaches()).toEqual([]);
  });

  it('stores no answer that arrives after another request could not list the caches', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const event = await heldOnItsWay(worker, '/p');
    storage.failNext('keys');
    servePage('/x', { offline: false });
    await open(worker, '/x');
    await release(event, '/p');
    expect(storage.holding(documentKey('/p'))).toEqual([]);

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('serves no stored page after it could not list the caches, or open the page cache, while dropping unlisted assets', async () => {
    for (const failing of ['keys', 'open'] as const) {
      storage = new FakeCacheStorage();
      vi.stubGlobal('caches', storage);
      network.state = 'up';
      const worker = await start();
      await storeAs(worker, 'A', '/a');
      servePage('/b');
      // After the document of /b is stored, the next listing and the next open of a page cache are the asset clean-up's.
      let armed = false;
      storage.before = (call, name, key) => {
        if (call === 'put' && key === documentKey('/b')) {
          if (failing === 'keys') storage.failNext('keys');
          else armed = true;
        }
        if (call === 'open' && armed && name.startsWith(PAGES)) {
          armed = false;
          storage.failNext('open');
        }
      };
      await open(worker, '/b');
      expect(storage.holding(documentKey('/b')), failing).toHaveLength(1);

      network.state = 'down';
      expect((await open(worker, '/a')).text, failing).toContain('<h1>You are offline</h1>');
      expect((await data(worker, '/a')).response.type, failing).toBe('error');
    }
  });

  it('serves no stored page after keep() could not list the caches at its end', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    servePage('/b');
    // The listing after the payload of /b, the batch's last page, is stored is the batch's last.
    storage.before = (call, _name, key) => {
      if (call === 'put' && key === payloadKey('/b')) storage.failNext('keys');
    };
    await expect(worker.keep('/b')).rejects.toThrow();

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
    expect((await data(worker, '/b')).response.type).toBe('error');
  });

  it('serves no stored page from a listing that answered before another listing failed', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    network.state = 'down';
    // The request's own listing answers, and its answer is held back while a clear is asked for.
    const listing = storage.keys.bind(storage);
    let arrived = () => {};
    let resume = () => {};
    const reached = new Promise<void>((resolve) => (arrived = resolve));
    const resumed = new Promise<void>((resolve) => (resume = resolve));
    let calls = 0;
    vi.spyOn(storage, 'keys').mockImplementation(async () => {
      const names = await listing();
      if (++calls === 1) {
        arrived();
        await resumed;
      }
      return names;
    });
    const read = data(worker, '/a');
    await reached;
    storage.failNext('keys');
    const failing = expect(worker.clear()).rejects.toThrow('keys failed');
    resume();
    await failing;

    expect((await read).response.type).toBe('error');
  });

  it('lets no older recovery clear a newer failure', async () => {
    const worker = await start();
    storage.failNext('keys');
    await expect(worker.clear()).rejects.toThrow('keys failed');
    // The next request's recovery lists the caches, and that listing's answer is held back.
    const listing = storage.keys.bind(storage);
    let entered = () => {};
    let resume = () => {};
    const reached = new Promise<void>((resolve) => (entered = resolve));
    const resumed = new Promise<void>((resolve) => (resume = resolve));
    vi.spyOn(storage, 'keys').mockImplementationOnce(async () => {
      const names = await listing();
      entered();
      await resumed;
      return names;
    });
    // That request's own answer is a lost connection, once the rest is done, so it looks for a stored copy.
    visitor = 'A';
    const answer = pageAnswer('/a');
    let lose = (_error: Error) => {};
    let asked = () => {};
    const lost = new Promise<Response>((_resolve, reject) => (lose = reject));
    void lost.catch(() => {});
    const reachedNetwork = new Promise<void>((resolve) => (asked = resolve));
    network.route('/a', (request) => {
      if (request.headers.get('X-Test') !== 'held') return answer(request);
      asked();
      return lost;
    });
    const pending = data(worker, '/a', { 'X-Test': 'held' });
    await reached;

    // Meanwhile /a is stored for A, then a listing fails again; with the recovery on its way, they wait for it.
    const waiting = locks.contended(LOCK);
    const later = (async () => {
      await open(worker, '/a');
      await data(worker, '/a');
      expect(storage.holding(payloadKey('/a'))).toHaveLength(1);
      storage.failNext('keys');
      await expect(worker.clear()).rejects.toThrow('keys failed');
    })();
    await Promise.race([later, waiting]);
    resume();
    await later;
    await reachedNetwork;
    lose(new TypeError('Failed to fetch'));

    const read = await pending;
    expect({ type: read.response.type, body: read.text }).toEqual({ type: 'error', body: '' });
  });

  it('lets a listing that fails while a page is written wait for the write, then serves that page to no one and deletes it at the next request', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const [name] = pageCaches();
    // Taking a single entry out of the cache fails as well.
    vi.spyOn(storage.caches.get(name!)!, 'delete').mockRejectedValue(new DOMException('entry deletion failed', 'UnknownError'));
    const log: string[] = [];
    const listing = storage.keys.bind(storage);
    vi.spyOn(storage, 'keys').mockImplementation(async () => {
      log.push('list');
      return listing();
    });
    storage.onWrite = (write) => {
      if (write.op === 'put') log.push('put');
    };
    let failing: Promise<void> | undefined;
    servePage('/b');
    storage.before = async (call, _cache, key) => {
      if (call !== 'put' || key !== payloadKey('/b') || failing) return;
      log.push('put /b begins');
      storage.failNext('keys');
      const waiting = locks.contended(LOCK);
      failing = expect(worker.clear()).rejects.toThrow('keys failed');
      await Promise.race([failing, waiting]);
    };
    await data(worker, '/b');
    await failing;

    const begins = log.indexOf('put /b begins');
    expect(log.slice(begins, begins + 2)).toEqual(['put /b begins', 'put']);
    network.state = 'down';
    expect((await data(worker, '/b')).response.type).toBe('error');
    expect(storage.holding(payloadKey('/b'))).toEqual([]);
    expect((await open(worker, '/a')).text).toContain('<h1>You are offline</h1>');
  });

  it('stores nothing, and keeps the pages it has, when storing one page fails', async () => {
    const worker = await start();
    await storeAs(worker, 'A', '/a');
    const names = pageCaches();
    storage.failNext('put');
    servePage('/b');
    await open(worker, '/b');
    expect(pageCaches()).toEqual(names);
    expect(storage.holding(documentKey('/b'))).toEqual([]);

    network.state = 'down';
    expect((await open(worker, '/a')).text).toContain('<h1>/a for A</h1>');
    expect((await open(worker, '/b')).text).toContain('<h1>You are offline</h1>');
  });

  it.each([
    ['a clear', 'clear'],
    ['the deletes after a storage failure', 'recover'],
    ['a change of visitor', 'change'],
  ] as const)('keeps the lock through %s until every page-cache delete it started has settled, when one of them fails', async (_name, operation) => {
    const worker = await start();
    const failing = `${PAGES}A:${'a'.repeat(32)}`;
    const slow = `${PAGES}B:${'b'.repeat(32)}`;
    await storage.open(failing);
    await storage.open(slow);
    if (operation === 'recover') {
      storage.failNext('keys');
      await expect(worker.clear()).rejects.toThrow('keys failed');
    }
    servePage('/c', { scope: 'C', offline: false });
    const drop = storage.delete.bind(storage);
    let entered = () => {};
    let finish = () => {};
    const reached = new Promise<void>((resolve) => (entered = resolve));
    const finished = new Promise<void>((resolve) => (finish = resolve));
    let startedUnder: number | undefined;
    let endedUnder: number | undefined;
    let refused = false;
    vi.spyOn(storage, 'delete').mockImplementation(async (name) => {
      if (name === failing && !refused) {
        refused = true;
        throw new Error('cannot delete A');
      }
      if (name !== slow) return drop(name);
      startedUnder = locks.holders.get(LOCK);
      entered();
      await finished;
      endedUnder = locks.holders.get(LOCK);
      return drop(name);
    });
    const operationDone = operation === 'clear' ? expect(worker.clear()).rejects.toThrow('cannot delete A') : open(worker, '/c');
    await reached;

    // A step that waits for the lock (the asset clean-up) must not run while the slow delete is still on its way.
    const activate = new FakeExtendableEvent();
    worker.activate(activate);
    let activated = false;
    const activation = activate.done().then(() => (activated = true));
    await new Promise<void>((resolve) => setImmediate(resolve));
    const overlapped = activated && storage.caches.has(slow);
    finish();
    await Promise.all([operationDone, activation]);

    expect(startedUnder).toBeDefined();
    expect({ overlapped, endedUnder }).toEqual({ overlapped: false, endedUnder: startedUnder });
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

describe('keep', () => {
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
    servePage('/base/first');
    const worker = await start({ basePath: '/base', fallback: undefined });
    await open(worker, '/base/first');
    await worker.keep(['/checklist', '/base/checklist']);
    expect(network.requestsFor('/base/checklist').length).toBe(4);
    expect(network.requestsFor('/checklist')).toEqual([]);
  });

  it('keep() asks once more for the first page when it opened the visitor\'s cache', async () => {
    servePage('/a');
    servePage('/b');
    const worker = await start({ fallback: undefined });
    await worker.keep(['/a', '/b']);
    expect(network.requestsFor('/a').map((r) => r.headers.get('X-Netjes-Data'))).toEqual([null, null, '1']);
    expect(network.requestsFor('/b')).toHaveLength(2);
    const names = pageCaches();
    expect(names).toHaveLength(1);
    for (const path of ['/a', '/b']) {
      expect(storage.holding(documentKey(path))).toEqual(names);
      expect(storage.holding(payloadKey(path))).toEqual(names);
    }
  });

  it('keep() fails for a page the server does not let it store', async () => {
    servePage('/plain', { offline: false });
    const worker = await start({ fallback: undefined });
    await expect(worker.keep('/plain')).rejects.toThrow(/\/plain/);
  });

  it('keep() fails when the visitor changes between the pages, and at a later page', async () => {
    network.route('/manual', (request) => {
      const json = request.headers.get('X-Netjes-Data') === '1';
      const headers = { 'Content-Type': json ? 'application/json' : 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': json ? 'B' : 'A' };
      return new Response(json ? '{"kind":"page"}' : html('/manual'), { headers });
    });
    const worker = await start({ fallback: undefined });
    await expect(worker.keep('/manual')).rejects.toThrow(/\/manual/);
    expect(storedIn('/manual')).toEqual([]);

    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/manual'] });
    worker.message(event);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:failed' }]);

    // At a later page, once the first page is stored for A.
    await storeAs(worker, 'A', '/a');
    network.route('/b', () => new Response(html('/b'), { headers: { 'Content-Type': 'text/html', 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': 'B' } }));
    await expect(worker.keep(['/a', '/b'])).rejects.toThrow(/\/b/);
    expect(storedIn('/a')).toEqual([]);
  });

  it('keep() fails when the pages are cleared while it fetched, and after it stored the last one', async () => {
    const worker = await start({ fallback: undefined });
    await storeAs(worker, 'A', '/a');
    servePage('/p');
    network.hold('/p');
    const kept = worker.keep('/p');
    void kept.catch(() => {});
    await network.arrival('/p');
    await worker.clear();
    network.release('/p');
    await expect(kept).rejects.toThrow(/\/p/);
    expect(storedIn('/p')).toEqual([]);

    // After the last store, before the batch ends.
    await storeAs(worker, 'A', '/a');
    servePage('/q');
    // Once the payload, the batch's last page, is written: `onWrite` runs just before the entry is set.
    let armed = false;
    storage.before = (call, name, key) => {
      if (call === 'put' && name.startsWith(PAGES) && key === payloadKey('/q')) armed = true;
    };
    storage.onWrite = (write) => {
      if (armed && write.op === 'put') {
        armed = false;
        queueMicrotask(() => {
          expect(storage.holding(payloadKey('/q'))).toHaveLength(1);
          storage.deleteNow(PAGES);
        });
      }
    };
    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/q'] });
    worker.message(event);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:failed' }]);
  });

  it('acknowledges netjes:keep with netjes:done once stored, and netjes:failed otherwise', async () => {
    servePage('/a');
    const worker = await start({ fallback: undefined });
    const event = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/a'] });
    let storedWhenAcknowledged: string[] = [];
    event.port.onMessage = () => (storedWhenAcknowledged = storedIn('/a'));
    expect(worker.message(event)).toBe(true);
    await event.done();
    expect(event.port.messages).toEqual([{ type: 'netjes:done' }]);
    expect(storedWhenAcknowledged).toEqual(pageCaches());
    expect(storage.holding(payloadKey('/a'))).toEqual(pageCaches());

    network.state = 'down';
    const failed = new FakeMessageEvent({ type: 'netjes:keep', urls: ['/b'] });
    worker.message(failed);
    await failed.done();
    expect(failed.port.messages).toEqual([{ type: 'netjes:failed' }]);
  });

  it('leaves other messages alone, netjes:clear included', async () => {
    servePage('/a');
    const worker = await start({ fallback: undefined });
    await open(worker, '/a');
    const names = pageCaches();
    for (const data of [null, 'netjes:clear', { type: 'netjes:clear' }, { type: 'app:sync' }, { type: 'netjes:keep', urls: '/a' }, { type: 'netjes:keep', urls: [1] }]) {
      const event = new FakeMessageEvent(data);
      expect(worker.message(event), JSON.stringify(data)).toBe(false);
      await event.done();
      expect(event.port.messages).toEqual([]);
    }
    expect(pageCaches()).toEqual(names);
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
    expect(storage.holding(`${ORIGIN}/assets/app-AAAA0001.js`)).toEqual([ASSETS]);
    await expect(worker.keep('/page')).rejects.toThrow(/assets/);
  });

  it('keep() fails when an asset fails once, without asking for it again', async () => {
    let answered = 0;
    network.route('/assets/busy-AAAA0010.js', () => (answered++ === 0 ? new Response('busy', { status: 503 }) : new Response('/* busy */', { headers: { 'Content-Type': 'text/javascript' } })));
    servePage('/page', { assets: { scripts: ['/assets/busy-AAAA0010.js'] } });
    servePage('/first');
    const worker = await start({ fallback: undefined });
    await open(worker, '/first');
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

  it('fetches a built asset it has no copy of without cookies, whatever the request asked', async () => {
    serveAsset('/assets/late-AAAA0011.js');
    serveAsset('/assets/own-AAAA0012.js');
    const worker = await start({ fallback: undefined });
    const asked = [new Request(`${ORIGIN}/assets/late-AAAA0011.js`), new Request(`${ORIGIN}/assets/own-AAAA0012.js`, { credentials: 'include' })];
    for (const request of asked) {
      expect((await go(worker, new FakeFetchEvent(request, 'cors'))).text).toBe(`/* ${new URL(request.url).pathname} */`);
    }
    for (const path of ['/assets/late-AAAA0011.js', '/assets/own-AAAA0012.js']) {
      expect(network.requestsFor(path).map((r) => r.credentials), path).toEqual(['omit']);
    }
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

    expect(pageCaches(`netjes-offline:${ORIGIN}/a/:pages:`)).toHaveLength(1);
    expect(pageCaches(`netjes-offline:${ORIGIN}/b/:pages:`)).toHaveLength(1);
    expect([...storage.caches.keys()].every((name) => name.startsWith(`netjes-offline:${ORIGIN}/a/:`) || name.startsWith(`netjes-offline:${ORIGIN}/b/:`))).toBe(true);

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

  it('keeps a nested base path apart from the one around it, and the root apart from both', async () => {
    const apps: [string, OfflinePages][] = [];
    for (const base of ['', '/docs', '/docs/v2']) {
      vi.stubGlobal('registration', { scope: `${ORIGIN}${base}/` });
      servePage(`${base}/page`);
      const worker = await start({ basePath: base, fallback: undefined });
      await open(worker, `${base}/page`);
      apps.push([base, worker]);
    }
    expect(pageCaches(`netjes-offline:${ORIGIN}/:pages:`)).toHaveLength(1);
    expect(pageCaches(`netjes-offline:${ORIGIN}/docs/:pages:`)).toHaveLength(1);
    expect(pageCaches(`netjes-offline:${ORIGIN}/docs/v2/:pages:`)).toHaveLength(1);

    await apps[1]![1].clear();
    await clearByThePage(`netjes-offline:${ORIGIN}/:pages:`);
    expect(pageCaches(`netjes-offline:${ORIGIN}/:pages:`)).toEqual([]);
    expect(pageCaches(`netjes-offline:${ORIGIN}/docs/:pages:`)).toEqual([]);
    expect(pageCaches(`netjes-offline:${ORIGIN}/docs/v2/:pages:`)).toHaveLength(1);
  });

  it('takes no cache of a nested app whose path begins as its page caches do', async () => {
    const apps: OfflinePages[] = [];
    for (const base of ['/docs', '/docs/:pages:x']) {
      vi.stubGlobal('registration', { scope: `${ORIGIN}${base}/` });
      servePage(`${base}/page`);
      const worker = await start({ basePath: base, fallback: undefined });
      await open(worker, `${base}/page`);
      apps.push(worker);
    }
    const [parent, nested] = apps as [OfflinePages, OfflinePages];
    const nestedCaches = () => [...storage.caches.keys()].filter((name) => name.startsWith(`netjes-offline:${ORIGIN}/docs/:pages:x/:`));
    const before = nestedCaches();
    expect(before).toEqual(expect.arrayContaining([`netjes-offline:${ORIGIN}/docs/:pages:x/:assets`, expect.stringMatching(/\/docs\/:pages:x\/:pages:anon:[0-9a-f]{32}$/)]));

    network.state = 'down';
    expect((await open(parent, '/docs/page')).text).toContain('<h1>/docs/page for anon</h1>');
    await parent.clear();
    await clearByThePage(`netjes-offline:${ORIGIN}/docs/:pages:`);
    expect(nestedCaches()).toEqual(before);
    expect((await open(parent, '/docs/page')).response.type).toBe('error');
    expect((await open(nested, '/docs/:pages:x/page')).text).toContain('<h1>/docs/:pages:x/page for anon</h1>');
  });
});

describe('the fake caches', () => {
  it('a put through a cache deleted by name is not reachable by that name', async () => {
    const cache = await storage.open('c');
    await storage.delete('c');
    await cache.put(`${ORIGIN}/x`, new Response('x'));
    expect(await storage.has('c')).toBe(false);
    expect(await storage.keys()).toEqual([]);
    expect(await (await storage.open('c')).match(`${ORIGIN}/x`)).toBeUndefined();
  });

  it('match with a cache name creates no cache', async () => {
    expect(await storage.match(`${ORIGIN}/x`, { cacheName: 'absent' })).toBeUndefined();
    expect(await storage.keys()).toEqual([]);
  });
});
