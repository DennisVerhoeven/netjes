// @vitest-environment-options {"url":"https://example.com/docs/page"}

// clearOffline() in the page and offlinePages() in the worker over one Cache Storage: the page deletes the worker's
// caches by name, with no message and no lock, and the worker still stores nothing that was on its way.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { clearOffline } from '../src/offline.ts';
import { DATA_ELEMENT_ID } from '../src/payload.ts';
import { offlinePages, type OfflinePages } from '../src/service-worker.ts';
import { FakeCacheStorage } from './fakes/cache-storage.ts';
import { FakeExtendableEvent, type FakeFetchEvent, navigation, payloadRequest } from './fakes/fetch-event.ts';
import { FakeNetwork } from './fakes/network.ts';
import { FakeLocks } from './fakes/web-locks.ts';

const ORIGIN = 'https://example.com';
/** The worker's names under the registration `https://example.com/docs/`, written out. */
const PAGES = 'netjes-offline:https://example.com/docs/:pages:';
const SHELL = 'netjes-offline:https://example.com/docs/:shell';
const SIGNED_IN = 'Xy3_-AbCdEfGhIjKlMnOpQ';
const documentKey = (path: string) => `${ORIGIN}/docs/__netjes-offline/document?url=${encodeURIComponent(ORIGIN + path)}`;

type Kind = 'document' | 'payload';

let storage: FakeCacheStorage;
let network: FakeNetwork;
/** Who the server takes the visitor for when a request reaches it. */
let visitor: string;
let answers: number;
const held = new Map<string, { reached: () => void; gate: Promise<void> }>();

beforeEach(() => {
  const data = document.createElement('script');
  data.id = DATA_ELEMENT_ID;
  data.type = 'application/json';
  data.textContent = JSON.stringify({ basePath: '/docs' });
  document.body.append(data);
  storage = new FakeCacheStorage();
  network = new FakeNetwork(ORIGIN);
  visitor = SIGNED_IN;
  answers = 0;
  held.clear();
  network.route('/docs/offline', () => new Response('<h1>You are offline</h1>', { headers: { 'Content-Type': 'text/html' } }));
  vi.stubGlobal('caches', storage);
  vi.stubGlobal('fetch', network.fetch);
  vi.stubGlobal('registration', { scope: `${ORIGIN}/docs/` });
  vi.stubGlobal('navigator', { locks: new FakeLocks() });
});

afterEach(() => {
  document.getElementById(DATA_ELEMENT_ID)?.remove();
  vi.unstubAllGlobals();
});

/** A page the server renders for whoever the visitor is when the request reaches it, numbering its answers. */
function servePage(path: string) {
  network.route(path, async (request) => {
    const kind: Kind = request.headers.get('X-Netjes-Data') ? 'payload' : 'document';
    const answer = ++answers;
    const headers = new Headers({ 'X-Netjes-Offline': '1', 'X-Netjes-Offline-Scope': visitor, 'Cache-Control': 'no-store, private' });
    const body = `${path} ${kind} for ${visitor}, answer ${answer}`;
    const wait = held.get(`${kind} ${path}`);
    if (wait) {
      held.delete(`${kind} ${path}`);
      wait.reached();
      await wait.gate;
    }
    return new Response(kind === 'payload' ? JSON.stringify({ body }) : `<p>${body}</p>`, { headers });
  });
}

/** Holds the server's next answer to `path` on its way back, once the server has written it. */
function holdNext(kind: Kind, path: string) {
  let reached!: () => void;
  let release!: () => void;
  const arrived = new Promise<void>((resolve) => { reached = resolve; });
  const gate = new Promise<void>((resolve) => { release = resolve; });
  held.set(`${kind} ${path}`, { reached, gate });
  return { arrived, release };
}

async function start(): Promise<OfflinePages> {
  const worker = offlinePages({ fallback: '/offline', networkTimeout: 3000, basePath: '/docs' });
  const install = new FakeExtendableEvent();
  worker.install(install);
  await install.done();
  const activate = new FakeExtendableEvent();
  worker.activate(activate);
  await activate.done();
  return worker;
}

async function go(worker: OfflinePages, event: FakeFetchEvent) {
  expect(worker.handle(event)).toBe(true);
  const response = await event.answer();
  const text = response.type === 'error' ? '' : await response.text();
  await event.done();
  return { response, text };
}

const open = (worker: OfflinePages, path: string) => go(worker, navigation(ORIGIN + path));
const data = (worker: OfflinePages, path: string) => go(worker, payloadRequest(ORIGIN + path));

/** The page caches a name still reaches. */
const pageCaches = () => [...storage.caches.keys()].filter((name) => name.startsWith(PAGES));

/** Every answer a page cache that a name still reaches holds, the mark left out. */
async function stored(): Promise<string[]> {
  const texts: string[] = [];
  for (const name of pageCaches()) {
    for (const entry of storage.caches.get(name)!.entries.values()) {
      const text = new TextDecoder().decode(entry.body);
      if (text !== '') texts.push(text);
    }
  }
  return texts;
}

/** What the worker shows for `path` with the network down. */
async function offline(worker: OfflinePages, path: string) {
  network.state = 'down';
  try {
    return { document: (await open(worker, path)).text, payload: (await data(worker, path)).response.type };
  } finally {
    network.state = 'up';
  }
}

describe('clearOffline() with the worker', () => {
  it('after clearOffline(), the worker serves no stored page, offline', async () => {
    const worker = await start();
    servePage('/docs/page');
    await open(worker, '/docs/page');
    await data(worker, '/docs/page');
    expect(await offline(worker, '/docs/page')).toEqual({ document: expect.stringContaining(`for ${SIGNED_IN}`), payload: 'default' });

    await clearOffline();

    expect(pageCaches()).toEqual([]);
    expect(storage.caches.has(SHELL)).toBe(true);
    expect(await offline(worker, '/docs/page')).toEqual({ document: expect.stringContaining('You are offline'), payload: 'error' });
  });

  it('takes no cache of a nested app whose path begins as its page caches do', async () => {
    const worker = await start();
    servePage('/docs/page');
    await open(worker, '/docs/page');
    await data(worker, '/docs/page');
    // An app nested at /docs/:pages:x: every cache of its worker starts with this app's page prefix.
    const NESTED = `${PAGES}x/`;
    vi.stubGlobal('registration', { scope: `${ORIGIN}/docs/:pages:x/` });
    network.route('/docs/:pages:x/offline', () => new Response('<h1>Nested offline</h1>', { headers: { 'Content-Type': 'text/html' } }));
    const nested = offlinePages({ fallback: '/offline', networkTimeout: 3000, basePath: '/docs/:pages:x' });
    const install = new FakeExtendableEvent();
    nested.install(install);
    await install.done();
    const activate = new FakeExtendableEvent();
    nested.activate(activate);
    await activate.done();
    servePage('/docs/:pages:x/page');
    await open(nested, '/docs/:pages:x/page');
    await data(nested, '/docs/:pages:x/page');
    const nestedCaches = [...storage.caches.keys()].filter((name) => name.startsWith(NESTED));
    expect(nestedCaches).toEqual(expect.arrayContaining([`${NESTED}:shell`, expect.stringMatching(/^netjes-offline:https:\/\/example\.com\/docs\/:pages:x\/:pages:/)]));

    await clearOffline();

    expect([...storage.caches.keys()].filter((name) => name.startsWith(PAGES)).sort()).toEqual(nestedCaches.sort());
    expect(storage.caches.has(SHELL)).toBe(true);
    expect(await offline(worker, '/docs/page')).toEqual({ document: expect.stringContaining('You are offline'), payload: 'error' });
    expect(await offline(nested, '/docs/:pages:x/page')).toEqual({ document: expect.stringContaining(`/docs/:pages:x/page document for ${SIGNED_IN}`), payload: 'default' });
  });

  it.each([
    ['before the answer arrived', 'wait'],
    ['between the listing and the open', 'open'],
    ['between the mark check and the put', 'put'],
  ] as const)('an answer on its way while clearOffline() ran is not stored: cleared %s', async (_when, point) => {
    const worker = await start();
    servePage('/docs/page');
    await open(worker, '/docs/page');
    await data(worker, '/docs/page');
    const before = answers;

    let cleared = false;
    const hold = holdNext('document', '/docs/page');
    storage.before = async (call, cache, key) => {
      const due = (point === 'open' && call === 'open' && cache.startsWith(PAGES)) || (point === 'put' && call === 'put' && key === documentKey('/docs/page'));
      if (due && !cleared) {
        cleared = true;
        await clearOffline();
      }
    };
    const loading = open(worker, '/docs/page');
    await hold.arrived;
    if (point === 'wait') {
      await clearOffline();
      cleared = true;
    }
    hold.release();
    await loading;

    expect(cleared).toBe(true);
    expect(answers).toBe(before + 1);
    expect(pageCaches()).toEqual([]);
    expect(await offline(worker, '/docs/page')).toEqual({ document: expect.stringContaining('You are offline'), payload: 'error' });
  });

  it("an answer on its way while clearOffline() ran is not stored: a later page opened the visitor's cache again", async () => {
    const worker = await start();
    servePage('/docs/page');
    servePage('/docs/other');
    await open(worker, '/docs/page');
    await data(worker, '/docs/page');

    const hold = holdNext('document', '/docs/page');
    const loading = open(worker, '/docs/page');
    await hold.arrived;
    const late = answers;
    await clearOffline();
    // A page loaded after the clear opens a new cache for the same visitor, and its next answer is stored there.
    await open(worker, '/docs/other');
    expect(await stored()).toEqual([expect.stringContaining('/docs/other document')]);
    hold.release();
    await loading;

    expect(await stored()).toEqual([expect.stringContaining('/docs/other document')]);
    expect((await stored()).join('\n')).not.toContain(`answer ${late}<`);
    expect(await offline(worker, '/docs/page')).toEqual({ document: expect.stringContaining('You are offline'), payload: 'error' });
  });

  it('an answer on its way while clearOffline() ran is not stored: nothing was stored yet', async () => {
    const worker = await start();
    servePage('/docs/page');
    const hold = holdNext('document', '/docs/page');
    const loading = open(worker, '/docs/page');
    await hold.arrived;
    await clearOffline();
    hold.release();
    await loading;

    // The answer on its way opened the visitor's cache and is not in it; the worker asked again after the clear.
    expect(answers).toBe(2);
    expect(await stored()).toEqual([`<p>/docs/page document for ${SIGNED_IN}, answer 2</p>`]);
  });

  it.each([
    ['while their pages were stored', true],
    ['when nothing was stored yet', false],
  ])('after the server signed the visitor out and clearOffline() resolved, nothing of that visitor is stored, whatever was on its way (%s)', async (_when, storedBefore) => {
    const worker = await start();
    servePage('/docs/page');
    servePage('/docs/other');
    if (storedBefore) {
      for (const path of ['/docs/page', '/docs/other']) {
        await open(worker, path);
        await data(worker, path);
      }
      expect((await stored()).length).toBe(4);
    }

    // Two answers for the signed-in visitor on their way back, then the sign-out, then the clear.
    const page = holdNext('document', '/docs/page');
    const other = holdNext('payload', '/docs/other');
    const loading = [open(worker, '/docs/page'), data(worker, '/docs/other')];
    await Promise.all([page.arrived, other.arrived]);
    visitor = 'anon';
    await clearOffline();
    page.release();
    other.release();
    await Promise.all(loading);
    expect((await stored()).filter((text) => text.includes(SIGNED_IN))).toEqual([]);
    expect((await offline(worker, '/docs/page')).document).not.toContain(SIGNED_IN);

    // The next page, rendered for the signed-out visitor.
    await open(worker, '/docs/page');
    expect(pageCaches().filter((name) => name.startsWith(`${PAGES}${SIGNED_IN}:`))).toEqual([]);
    expect((await stored()).filter((text) => text.includes(SIGNED_IN))).toEqual([]);
    const shown = [await offline(worker, '/docs/page'), await offline(worker, '/docs/other')];
    expect(shown.map(({ document }) => document).join('\n')).not.toContain(SIGNED_IN);
    expect(shown[1]).toEqual({ document: expect.stringContaining('You are offline'), payload: 'error' });
  });
});
