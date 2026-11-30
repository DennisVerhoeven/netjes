// @vitest-environment-options {"url":"https://example.com/"}

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import * as netjes from '../src/index.ts';
import { DATA_ELEMENT_ID } from '../src/payload.ts';

const scope = 'https://example.com/docs/';
const done = { type: 'netjes:done' };
const failed = { type: 'netjes:failed' };

/** The worker's cache names, written out: an app at /docs, the app at the root of the origin, and one at /docs/v2. */
const names = {
  anon: 'netjes-offline:https://example.com/docs/:pages:anon:0123456789abcdef0123456789abcdef',
  signedIn: 'netjes-offline:https://example.com/docs/:pages:Xy3_-AbCdEfGhIjKlMnOpQ:fedcba9876543210fedcba9876543210',
  assets: 'netjes-offline:https://example.com/docs/:assets',
  shell: 'netjes-offline:https://example.com/docs/:shell',
  rootPages: 'netjes-offline:https://example.com/:pages:anon:0123456789abcdef0123456789abcdef',
  rootAssets: 'netjes-offline:https://example.com/:assets',
  rootShell: 'netjes-offline:https://example.com/:shell',
  nestedPages: 'netjes-offline:https://example.com/docs/v2/:pages:anon:0123456789abcdef0123456789abcdef',
  nestedAssets: 'netjes-offline:https://example.com/docs/v2/:assets',
  other: 'app-data',
};

/** The caches of an app at /docs/:pages:x, nested in /docs: each name begins as the /docs app's page caches do. */
const colliding = {
  pages: 'netjes-offline:https://example.com/docs/:pages:x/:pages:anon:0123456789abcdef0123456789abcdef',
  assets: 'netjes-offline:https://example.com/docs/:pages:x/:assets',
  shell: 'netjes-offline:https://example.com/docs/:pages:x/:shell',
};

class TestMessageChannel {
  port1 = { onmessage: (_event: { data: unknown }) => {}, close: vi.fn() };
  port2 = { postMessage: (data: unknown) => this.port1.onmessage({ data }) };
}

type ReplyPort = TestMessageChannel['port2'];
const postMessage = vi.fn<(_message: unknown, _ports: [ReplyPort]) => void>();
const registration = { scope, active: { postMessage } };
const getRegistration = vi.fn<(_scope: string) => Promise<typeof registration | undefined>>();
const register = vi.fn(async () => registration);
const request = vi.fn();

/** Cache Storage holding `existing` by name: only listing and deleting, the two calls `clearOffline()` may make. */
function cacheStorage(existing: string[]) {
  const held = new Set(existing);
  const storage = {
    keys: vi.fn(async () => [...held]),
    delete: vi.fn(async (name: string) => held.delete(name)),
    open: vi.fn(async () => { throw new Error('clearOffline() opened a cache'); }),
    match: vi.fn(async () => { throw new Error('clearOffline() read a cache'); }),
  };
  vi.stubGlobal('caches', storage);
  return { held, storage };
}

function setBasePath(basePath: string) {
  document.getElementById(DATA_ELEMENT_ID)!.textContent = JSON.stringify({ basePath });
}

function messages() {
  let sent: (value: { message: unknown; reply: (data: unknown) => void }) => void;
  const posted = new Promise<{ message: unknown; reply: (data: unknown) => void }>((resolve) => { sent = resolve; });
  postMessage.mockImplementation((message, [port]) => sent({ message, reply: port.postMessage }));
  return posted;
}

beforeEach(() => {
  const data = document.createElement('script');
  data.id = DATA_ELEMENT_ID;
  data.type = 'application/json';
  document.body.append(data);
  setBasePath('/docs');
  vi.stubEnv('DEV', false);
  vi.stubGlobal('navigator', { serviceWorker: { register, getRegistration, controller: registration.active }, locks: { request } });
  vi.stubGlobal('MessageChannel', TestMessageChannel);
  getRegistration.mockResolvedValue(registration);
  // A worker that answers every message it gets, unless a test listens with messages().
  postMessage.mockImplementation((_message, [port]) => port.postMessage(failed));
});

afterEach(() => {
  document.getElementById(DATA_ELEMENT_ID)?.remove();
  vi.resetAllMocks();
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe('offline client helpers', () => {
  it('registers the default or custom script with the scope of the current app', async () => {
    expect(typeof netjes.registerServiceWorker).toBe('function');
    await expect(netjes.registerServiceWorker()).resolves.toBe(registration);
    expect(register).toHaveBeenLastCalledWith('/docs/sw.js', { scope: '/docs/' });

    await expect(netjes.registerServiceWorker('/docs/custom.js')).resolves.toBe(registration);
    expect(register).toHaveBeenLastCalledWith('/docs/custom.js', { scope: '/docs/' });
  });

  it('does nothing in development or without service worker support', async () => {
    vi.stubEnv('DEV', true);
    await expect(netjes.registerServiceWorker()).resolves.toBeUndefined();
    expect(register).not.toHaveBeenCalled();
    vi.stubEnv('DEV', false);
    vi.stubGlobal('navigator', {});
    await expect(netjes.registerServiceWorker()).resolves.toBeUndefined();
  });

  it.each([
    ['/page', ['/docs/page']],
    [['/page', '/docs/other?size=2'], ['/docs/page', '/docs/other?size=2']],
  ] as const)('keeps %j and waits for the acknowledgement', async (href, urls) => {
    const posted = messages();
    const resolved = vi.fn();
    const keeping = netjes.keepOffline(href).then(resolved);
    const { message, reply } = await posted;

    expect(getRegistration).toHaveBeenCalledWith(scope);
    expect(message).toEqual({ type: 'netjes:keep', urls });
    expect(resolved).not.toHaveBeenCalled();
    reply(done);
    await keeping;
    expect(resolved).toHaveBeenCalledOnce();
  });

  it('keepOffline() resolves on netjes:done', async () => {
    const posted = messages();
    const settled = vi.fn();
    const keeping = netjes.keepOffline('/page').then(() => settled('resolved'), () => settled('rejected'));
    const { reply } = await posted;
    reply({ type: 'netjes:done' });
    await vi.waitFor(() => expect(settled).toHaveBeenCalledWith('resolved'), { timeout: 500 });
    await keeping;
  });

  it('resolves a query or fragment href against the current page', async () => {
    const previous = window.location.href;
    window.history.replaceState(null, '', '/docs/page?old=1');
    try {
      const posted = messages();
      const keeping = netjes.keepOffline(['?size=2', '#details']);
      const { message, reply } = await posted;
      expect(message).toEqual({ type: 'netjes:keep', urls: ['/docs/page?size=2', '/docs/page?old=1#details'] });
      reply(done);
      await keeping;
    } finally {
      window.history.replaceState(null, '', previous);
    }
  });

  it('keeps pages through an existing registration in development', async () => {
    vi.stubEnv('DEV', true);
    postMessage.mockImplementation((_message, [port]) => port.postMessage(done));

    await netjes.keepOffline('/page');
    expect(postMessage).toHaveBeenLastCalledWith({ type: 'netjes:keep', urls: ['/docs/page'] }, [expect.any(Object)]);
  });

  it('keeps nothing without an exact registration for the app, even when another worker controls the page', async () => {
    getRegistration.mockResolvedValueOnce(undefined).mockResolvedValueOnce({ ...registration, scope: new URL('/', scope).href });
    await expect(netjes.keepOffline('/page')).resolves.toBeUndefined();
    await expect(netjes.keepOffline('/page')).resolves.toBeUndefined();
    expect(postMessage).not.toHaveBeenCalled();
  });

  it.each(['timeout', 'failed'])('rejects a keep request after %s', async (failure) => {
    vi.useFakeTimers();
    const posted = messages();
    const keeping = expect(netjes.keepOffline('/page')).rejects.toThrow(/netjes:/);
    const { reply } = await posted;
    if (failure === 'timeout') await vi.runAllTimersAsync();
    else reply(failed);
    await keeping;
  });
});

describe('clearOffline', () => {
  it('clearOffline() deletes every page cache of the app and resolves', async () => {
    const { held, storage } = cacheStorage([names.anon, names.signedIn, names.assets, names.shell]);

    await expect(netjes.clearOffline()).resolves.toBeUndefined();

    expect(storage.delete.mock.calls.map(([name]) => name).sort()).toEqual([names.anon, names.signedIn].sort());
    expect([...held]).toEqual([names.assets, names.shell]);
  });

  it.each([
    ['/docs', [names.anon], [names.assets, names.shell, names.rootPages, names.rootAssets, names.rootShell, names.nestedPages, names.nestedAssets, names.other]],
    ['', [names.rootPages], [names.anon, names.assets, names.shell, names.rootAssets, names.rootShell, names.nestedPages, names.nestedAssets, names.other]],
    ['/docs/v2', [names.nestedPages], [names.anon, names.assets, names.shell, names.rootPages, names.rootAssets, names.rootShell, names.nestedAssets, names.other]],
  ])("keeps the app's assets and shell, another app's caches on the origin, and a nested base path's (base path '%s')", async (basePath, deleted, kept) => {
    setBasePath(basePath);
    const { held, storage } = cacheStorage([...deleted, ...kept]);

    await netjes.clearOffline();

    expect(storage.delete.mock.calls.map(([name]) => name)).toEqual(deleted);
    expect([...held]).toEqual(kept);
  });

  it('takes no cache of a nested app whose path begins as its page caches do', async () => {
    const nested = [colliding.pages, colliding.assets, colliding.shell];
    const { held, storage } = cacheStorage([names.anon, names.signedIn, names.assets, names.shell, ...nested]);

    await netjes.clearOffline();

    expect(storage.delete.mock.calls.map(([name]) => name)).toEqual([names.anon, names.signedIn]);
    expect([...held]).toEqual([names.assets, names.shell, ...nested]);

    // The nested app's own clear takes its page cache only.
    setBasePath('/docs/:pages:x');
    held.add(names.anon);
    await netjes.clearOffline();
    expect([...held]).toEqual([names.assets, names.shell, colliding.assets, colliding.shell, names.anon]);
  });

  it.each([
    ['an id in capitals', 'netjes-offline:https://example.com/docs/:pages:anon:0123456789ABCDEF0123456789ABCDEF'],
    ['a short id', 'netjes-offline:https://example.com/docs/:pages:anon:0123456789abcdef'],
    ['no scope', 'netjes-offline:https://example.com/docs/:pages::0123456789abcdef0123456789abcdef'],
    ['a scope of 65 characters', `netjes-offline:https://example.com/docs/:pages:${'a'.repeat(65)}:0123456789abcdef0123456789abcdef`],
    ['a name that goes on', 'netjes-offline:https://example.com/docs/:pages:anon:0123456789abcdef0123456789abcdef:x'],
  ])('keeps a cache the worker would not name: %s', async (_case, name) => {
    const { held } = cacheStorage([names.anon, name]);

    await netjes.clearOffline();

    expect([...held]).toEqual([name]);
  });

  it('lists again after deleting, and deletes a cache that appeared meanwhile', async () => {
    const { held, storage } = cacheStorage([names.anon, names.assets]);
    const remove = storage.delete.getMockImplementation()!;
    // A worker opens the next visitor's cache between the first listing and its delete.
    storage.delete.mockImplementationOnce(async (name) => {
      held.add(names.signedIn);
      return remove(name);
    });

    await netjes.clearOffline();

    expect(storage.delete.mock.calls.map(([name]) => name)).toEqual([names.anon, names.signedIn]);
    expect(storage.keys).toHaveBeenCalledTimes(3);
    expect([...held]).toEqual([names.assets]);
  });

  it('resolves at once without Cache Storage, and rejects when a delete throws', async () => {
    vi.stubGlobal('caches', undefined);
    await expect(netjes.clearOffline()).resolves.toBeUndefined();

    const { held, storage } = cacheStorage([names.anon]);
    const error = new DOMException('storage unavailable', 'UnknownError');
    storage.delete.mockRejectedValueOnce(error);
    await expect(netjes.clearOffline()).rejects.toBe(error);
    expect(held.has(names.anon)).toBe(true);

    storage.keys.mockRejectedValueOnce(error);
    await expect(netjes.clearOffline()).rejects.toBe(error);
  });

  it('needs no worker, no registration and no Web Locks, also in development', async () => {
    vi.stubEnv('DEV', true);
    vi.stubGlobal('navigator', {});
    const { held } = cacheStorage([names.anon, names.shell]);
    await netjes.clearOffline();
    expect([...held]).toEqual([names.shell]);

    vi.stubGlobal('navigator', { serviceWorker: { register, getRegistration } });
    getRegistration.mockResolvedValue(undefined);
    held.add(names.signedIn);
    await netjes.clearOffline();
    expect([...held]).toEqual([names.shell]);
  });

  it('posts no message to the worker', async () => {
    const { held } = cacheStorage([names.anon]);

    await netjes.clearOffline();

    expect(held.size).toBe(0);
    expect(postMessage).not.toHaveBeenCalled();
    expect(getRegistration).not.toHaveBeenCalled();
    expect(request).not.toHaveBeenCalled();
  });
});
