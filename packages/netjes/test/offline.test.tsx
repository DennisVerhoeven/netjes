// @vitest-environment-options {"url":"https://example.com/"}

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import * as netjes from '../src/index.ts';
import { DATA_ELEMENT_ID } from '../src/payload.ts';

const scope = 'https://example.com/docs/';
const stateKey = 'https://example.com/docs/__netjes-offline-state';
const stateName = 'netjes-offline:https://example.com/docs/:state';
const documentsName = 'netjes-offline:https://example.com/docs/:documents';
const payloadsName = 'netjes-offline:https://example.com/docs/:payloads';
const assetsName = 'netjes-offline:https://example.com/docs/:assets';
const shellName = 'netjes-offline:https://example.com/docs/:shell';
const initialState = {
  scope: 'visitor',
  generation: 7,
  caches: [documentsName, payloadsName],
  changedAt: 1_767_225_600_000,
  dropping: false,
};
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

function storage(entry: unknown = initialState) {
  const names = new Set([documentsName, payloadsName, assetsName, shellName, 'app-data']);
  const entries = new Map<string, Map<string, Response>>();
  const changes: {
    operation: 'match' | 'put' | 'delete';
    name: string;
    lock: string | undefined;
    key?: string;
    dropping?: boolean;
  }[] = [];
  let heldLock: string | undefined;
  const request = vi.fn(async (name: string, callback: () => Promise<void>) => {
    heldLock = name;
    try {
      await callback();
    } finally {
      heldLock = undefined;
    }
  });
  const addState = (name: string, key: string, value: unknown) => {
    names.add(name);
    entries.set(name, new Map([[key, Response.json(value)]]));
  };
  addState(stateName, stateKey, entry);

  const cacheStorage = {
    keys: vi.fn(async () => [...names]),
    open: vi.fn(async (name: string) => {
      names.add(name);
      const state = entries.get(name) ?? new Map<string, Response>();
      entries.set(name, state);
      return {
        match: async (key: string) => {
          changes.push({ operation: 'match', name, lock: heldLock, key });
          return state.get(key)?.clone();
        },
        put: async (key: string, response: Response) => {
          const { dropping }: { dropping?: boolean } = await response.clone().json();
          changes.push({ operation: 'put', name, lock: heldLock, dropping });
          state.set(key, response);
        },
      };
    }),
    delete: vi.fn(async (name: string) => {
      changes.push({ operation: 'delete', name, lock: heldLock });
      return names.delete(name);
    }),
  };
  vi.stubGlobal('caches', cacheStorage);
  return {
    addState,
    cacheStorage,
    changes,
    names,
    state: (name = stateName, key = stateKey) => entries.get(name)?.get(key)?.clone(),
    withLocks: () => {
      vi.stubGlobal('navigator', { serviceWorker: navigator.serviceWorker, locks: { request } });
      return request;
    },
  };
}

function messages() {
  let sent: (value: { message: unknown; reply: (data: unknown) => void }) => void;
  const posted = new Promise<{ message: unknown; reply: (data: unknown) => void }>((resolve) => { sent = resolve; });
  postMessage.mockImplementation((message, [port]) => sent({ message, reply: port.postMessage }));
  return posted;
}

async function fallbackClear(failure: 'timeout' | 'failed' = 'failed') {
  if (failure === 'timeout') vi.useFakeTimers();
  const posted = messages();
  const clearing = netjes.clearOffline();
  const { reply } = await posted;
  if (failure === 'timeout') await vi.runAllTimersAsync();
  else reply(failed);
  return clearing;
}

beforeEach(() => {
  const data = document.createElement('script');
  data.id = DATA_ELEMENT_ID;
  data.type = 'application/json';
  data.textContent = JSON.stringify({ basePath: '/docs' });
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
    expect(postMessage).toHaveBeenLastCalledWith({ type: 'netjes:keep', urls: ['/docs/page'] }, [expect.any(Object)]);
  });

  it('does nothing without an exact registration for the app, even when another worker controls the page', async () => {
    const { cacheStorage } = storage();
    getRegistration.mockResolvedValueOnce(undefined).mockResolvedValueOnce({ ...registration, scope: new URL('/', scope).href });
    await expect(netjes.keepOffline('/page')).resolves.toBeUndefined();
    await expect(netjes.clearOffline()).resolves.toBeUndefined();
    expect(postMessage).not.toHaveBeenCalled();
    expect(cacheStorage.open).not.toHaveBeenCalled();
  });

  it.each(['timeout', 'failed'] as const)('clears only the page caches without Web Locks after %s', async (failure) => {
    const { names, state } = storage();

    await fallbackClear(failure);

    expect(names).toEqual(new Set([stateName, assetsName, shellName, 'app-data']));
    await expect(state()?.json()).resolves.toEqual({
      ...initialState, generation: expect.any(Number), changedAt: expect.any(Number),
    });
  });

  it('clears a custom worker and the default worker for the same registration after a timeout', async () => {
    const customStateName = 'my-app::state';
    const customPages = ['my-app::documents', 'my-app::payloads'];
    const customPublic = ['my-app::assets', 'my-app::shell'];
    const customState = { ...initialState, caches: customPages };
    const { addState, names, state, withLocks } = storage();
    addState(customStateName, stateKey, customState);
    for (const name of [...customPages, ...customPublic]) names.add(name);
    const request = withLocks();

    await fallbackClear('timeout');

    expect.soft(request.mock.calls.map(([name]) => name)).toEqual([stateName, customStateName]);
    expect(names).toEqual(new Set([stateName, assetsName, shellName, 'app-data', customStateName, ...customPublic]));
    const stored = state(customStateName);
    expect(stored?.headers.get('Content-Type')).toBe('application/json');
    const updated = await stored?.json();
    expect(updated).toEqual({ ...customState, generation: expect.any(Number), changedAt: expect.any(Number) });
    expect(Number.isSafeInteger(updated.generation)).toBe(true);
    expect(updated.generation).toBeGreaterThan(0);
    expect(updated.generation).not.toBe(customState.generation);
    expect(updated.changedAt).toBeGreaterThan(customState.changedAt);
  });

  it('skips a state cache that has only another registration’s key', async () => {
    const otherKey = 'https://example.com/other/__netjes-offline-state';
    const otherPages = [documentsName, payloadsName];
    const otherState = { ...initialState, caches: otherPages };
    const { addState, cacheStorage, names, state } = storage();
    addState(stateName, otherKey, otherState);

    await fallbackClear();

    expect(names).toEqual(new Set([stateName, assetsName, shellName, 'app-data', ...otherPages]));
    expect(cacheStorage.delete).not.toHaveBeenCalled();
    expect(state()).toBeUndefined();
    await expect(state(stateName, otherKey)?.json()).resolves.toEqual(otherState);
  });

  it('reads and updates the state and deletes the published caches under the state cache lock', async () => {
    const publishedPages = ['kept-pages:documents', 'kept-pages:payloads'];
    const { changes, names, withLocks } = storage({ ...initialState, caches: publishedPages });
    for (const name of publishedPages) names.add(name);
    const request = withLocks();

    await fallbackClear();

    expect.soft(request.mock.calls.map(([name]) => name)).toEqual([stateName]);
    expect(changes).toEqual([
      { operation: 'match', name: stateName, lock: stateName, key: stateKey },
      { operation: 'put', name: stateName, lock: stateName, dropping: true },
      ...publishedPages.map((name) => ({ operation: 'delete', name, lock: stateName })),
      { operation: 'put', name: stateName, lock: stateName, dropping: false },
    ]);
  });

  it('rejects after a failed delete and leaves the state dropping for the worker to finish', async () => {
    const { cacheStorage, changes, names, state, withLocks } = storage();
    withLocks();
    const error = new Error('storage unavailable');
    const remove = cacheStorage.delete.getMockImplementation();
    cacheStorage.delete.mockImplementationOnce(async (name) => remove?.(name) ?? false).mockRejectedValueOnce(error);

    await expect(fallbackClear()).rejects.toThrow(error);

    expect(names.has(documentsName)).toBe(false);
    expect(names.has(payloadsName)).toBe(true);
    expect(changes.filter(({ operation }) => operation === 'put')).toEqual([
      { operation: 'put', name: stateName, lock: stateName, dropping: true },
    ]);
    await expect(state()?.json()).resolves.toMatchObject({ scope: 'visitor', caches: initialState.caches, dropping: true });
  });

  it.each([{ caches: undefined }, { caches: ['wrong:documents', 42] }])('uses the prefix for a worker entry with cache list $caches', async ({ caches }) => {
    const { cacheStorage, state } = storage({ scope: null, generation: 7, caches });

    await fallbackClear();

    expect(cacheStorage.delete.mock.calls).toEqual([[documentsName], [payloadsName]]);
    await expect(state()?.json()).resolves.toMatchObject({ scope: null, caches: initialState.caches, dropping: false });
  });

  it.each([{ changedAt: null }, { dropping: 'true' }])('rejects the invalid state %j before deleting pages', async (invalid) => {
    const { cacheStorage, changes } = storage({ ...initialState, ...invalid });

    await expect(fallbackClear()).rejects.toThrow('netjes: the offline cache state is invalid');
    expect(cacheStorage.delete).not.toHaveBeenCalled();
    expect(changes.filter(({ operation }) => operation !== 'match')).toEqual([]);
  });

  it('redraws zero and the current generation to invalidate a pending worker write', async () => {
    const { state } = storage();
    const getRandomValues = vi.fn((words: Uint32Array) => {
      words.set([0xffe00001, 3]);
      return words;
    }).mockImplementationOnce((words) => words).mockImplementationOnce((words) => {
      words.set([0, initialState.generation]);
      return words;
    });
    vi.stubGlobal('crypto', { getRandomValues });

    await fallbackClear();

    await expect(state()?.json()).resolves.toMatchObject({ generation: 4_294_967_299 });
    expect(getRandomValues).toHaveBeenCalledTimes(3);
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
