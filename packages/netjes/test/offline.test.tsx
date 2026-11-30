import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import * as netjes from '../src/index.ts';
import { DATA_ELEMENT_ID } from '../src/payload.ts';

const scope = new URL('/base/', window.location.href).href;
const prefix = `netjes-offline:${scope}`;
const stateKey = new URL('__netjes-offline-state', scope).href;
const done = { type: 'netjes:done', generation: 8 };
const failed = { type: 'netjes:failed' };

class TestMessageChannel {
  port1 = { onmessage: (_event: { data: unknown }) => {}, close: vi.fn() };
  port2 = { postMessage: (data: unknown) => this.port1.onmessage({ data }) };
}

type ReplyPort = TestMessageChannel['port2'];
const postMessage = vi.fn<(_message: unknown, _ports: [ReplyPort]) => void>();
const registration = { scope, active: { postMessage } };
const getRegistration = vi.fn<(_scope: string) => Promise<typeof registration | undefined>>();
const register = vi.fn(async () => registration);

function storage(savedGeneration: number | null = 7) {
  const state = new Map(
    savedGeneration === null ? [] : [[stateKey, Response.json({ scope: 'visitor', generation: savedGeneration })]],
  );
  const names = new Set([
    ...['documents', 'payloads', 'assets', 'shell'].map((kind) => `${prefix}:${kind}`),
    `${prefix}:state`,
    `${prefix}:nested/:documents`,
    `netjes-offline:${new URL('/other/', scope).href}:documents`,
    'app-data',
  ]);
  const cacheStorage = {
    keys: vi.fn(async () => [...names]),
    open: vi.fn(async (_name: string) => ({
      match: async (key: string) => state.get(key)?.clone(),
      put: async (key: string, response: Response) => void state.set(key, response),
    })),
    delete: vi.fn(async (name: string) => names.delete(name)),
  };
  vi.stubGlobal('caches', cacheStorage);
  return { cacheStorage, names, state };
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
  data.textContent = JSON.stringify({ basePath: '/base' });
  document.body.append(data);
  vi.stubEnv('DEV', false);
  vi.stubGlobal('navigator', { serviceWorker: { register, getRegistration, controller: registration.active } });
  vi.stubGlobal('MessageChannel', TestMessageChannel);
  getRegistration.mockResolvedValue(registration);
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
    expect(register).toHaveBeenLastCalledWith('/base/sw.js', { scope: '/base/' });

    await expect(netjes.registerServiceWorker('/base/custom.js')).resolves.toBe(registration);
    expect(register).toHaveBeenLastCalledWith('/base/custom.js', { scope: '/base/' });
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
    ['/page', ['/base/page']],
    [['/page', '/base/other?size=2'], ['/base/page', '/base/other?size=2']],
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

  it('resolves a query or fragment href against the current page', async () => {
    const previous = window.location.href;
    window.history.replaceState(null, '', '/base/page?old=1');
    try {
      const posted = messages();
      const keeping = netjes.keepOffline(['?size=2', '#details']);
      const { message, reply } = await posted;
      expect(message).toEqual({ type: 'netjes:keep', urls: ['/base/page?size=2', '/base/page?old=1#details'] });
      reply(done);
      await keeping;
    } finally {
      window.history.replaceState(null, '', previous);
    }
  });

  it('clears the active worker and waits for the acknowledgement', async () => {
    const posted = messages();
    const resolved = vi.fn();
    const clearing = netjes.clearOffline().then(resolved);
    const { message, reply } = await posted;

    expect(message).toEqual({ type: 'netjes:clear' });
    expect(resolved).not.toHaveBeenCalled();
    reply(done);
    await clearing;
    expect(resolved).toHaveBeenCalledOnce();
  });

  it('clears and keeps pages through an existing registration in development', async () => {
    vi.stubEnv('DEV', true);
    postMessage.mockImplementation((_message, [port]) => port.postMessage(done));

    await netjes.clearOffline();
    expect(postMessage).toHaveBeenLastCalledWith({ type: 'netjes:clear' }, [expect.any(Object)]);

    await netjes.keepOffline('/page');
    expect(postMessage).toHaveBeenLastCalledWith({ type: 'netjes:keep', urls: ['/base/page'] }, [expect.any(Object)]);
  });

  it('does nothing without an exact registration for the app, even when another worker controls the page', async () => {
    const { cacheStorage } = storage();
    getRegistration.mockResolvedValueOnce(undefined).mockResolvedValueOnce({ ...registration, scope: new URL('/', scope).href });
    await expect(netjes.keepOffline('/page')).resolves.toBeUndefined();
    await expect(netjes.clearOffline()).resolves.toBeUndefined();
    expect(postMessage).not.toHaveBeenCalled();
    expect(cacheStorage.open).not.toHaveBeenCalled();
  });

  it.each(['timeout', 'failed'])('clears only its registration caches and bumps the stored generation after %s', async (failure) => {
    vi.useFakeTimers();
    const { names, state } = storage();
    const posted = messages();
    const clearing = netjes.clearOffline();
    const { reply } = await posted;
    expect(names.has(`${prefix}:documents`)).toBe(true);
    if (failure === 'timeout') await vi.runAllTimersAsync();
    else reply(failed);
    await clearing;

    expect([...names]).toEqual([
      `${prefix}:state`,
      `${prefix}:nested/:documents`,
      `netjes-offline:${new URL('/other/', scope).href}:documents`,
      'app-data',
    ]);
    await expect(state.get(stateKey)?.json()).resolves.toEqual({ scope: 'visitor', generation: 8 });
  });

  it('persists a bumped generation even if the worker has never written one', async () => {
    const { state } = storage(null);
    const posted = messages();
    const clearing = netjes.clearOffline();
    (await posted).reply(failed);
    await clearing;

    await expect(state.get(stateKey)?.json()).resolves.toEqual({ scope: null, generation: 1 });
  });

  it('invalidates a pending worker write after a page-side clear', async () => {
    vi.useFakeTimers();
    const { cacheStorage } = storage();
    const state = await cacheStorage.open(`${prefix}:state`);
    const started = await (await state.match(stateKey))?.json();
    const posted = messages();
    const clearing = netjes.clearOffline();
    await posted;
    await vi.runAllTimersAsync();
    await clearing;

    // The worker checks the persisted generation again before storing its response.
    const current = await (await state.match(stateKey))?.json();
    expect(current.generation).toBeGreaterThan(started.generation);
  });

  it.each(['timeout', 'failed'])('rejects a keep request after %s without clearing any caches', async (failure) => {
    vi.useFakeTimers();
    const { cacheStorage } = storage();
    const posted = messages();
    const keeping = expect(netjes.keepOffline('/page')).rejects.toThrow(/netjes:/);
    const { reply } = await posted;
    if (failure === 'timeout') await vi.runAllTimersAsync();
    else reply(failed);
    await keeping;
    expect(cacheStorage.delete).not.toHaveBeenCalled();
  });
});
