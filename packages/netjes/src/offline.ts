/// <reference types="vite/client" />

import { type Href, isHrefShape } from './href.ts';
import { DATA_ELEMENT_ID } from './payload.ts';
import { withBasePath } from './router.tsx';

declare const __NETJES_DEV__: boolean;

const CLEAR_TIMEOUT_MS = 5_000;
const KEEP_TIMEOUT_MS = 30_000;
type OfflineMessage = { type: 'netjes:keep'; urls: string[] } | { type: 'netjes:clear' };

function basePath(): string {
  const json = document.getElementById(DATA_ELEMENT_ID)?.textContent;
  if (!json) return '';
  const data: unknown = JSON.parse(json);
  const path = data && typeof data === 'object' && 'basePath' in data ? data.basePath : undefined;
  return typeof path === 'string' && path.startsWith('/') && isHrefShape(path) && !/[?#\\]/.test(path)
    ? path.replace(/\/+$/, '')
    : '';
}

function serviceWorkers(): ServiceWorkerContainer | undefined {
  return typeof window === 'undefined' ? undefined : navigator.serviceWorker;
}

/** Registers the app's production worker under the current Netjes base path. */
export async function registerServiceWorker(url?: string): Promise<ServiceWorkerRegistration | undefined> {
  const development = typeof __NETJES_DEV__ === 'undefined' ? import.meta.env?.DEV : __NETJES_DEV__;
  if (development) return undefined;
  const workers = serviceWorkers();
  if (!workers) return undefined;
  const base = basePath();
  return workers.register(url ?? `${base}/sw.js`, { scope: `${base}/` });
}

async function registrationFor(workers: ServiceWorkerContainer, base: string): Promise<ServiceWorkerRegistration | undefined> {
  const scope = new URL(`${base}/`, window.location.href).href;
  const registration = await workers.getRegistration(scope);
  // getRegistration can return a parent registration that also covers this URL.
  return registration?.scope === scope ? registration : undefined;
}

async function send(worker: ServiceWorker | null, message: OfflineMessage, timeoutMs: number): Promise<void> {
  if (!worker) throw new Error('netjes: the service worker is not active');
  const channel = new MessageChannel();
  let timeout: ReturnType<typeof setTimeout> | undefined;
  try {
    await new Promise<void>((resolve, reject) => {
      timeout = setTimeout(() => reject(new Error('netjes: the service worker did not acknowledge the offline request')), timeoutMs);
      channel.port1.onmessage = ({ data }: MessageEvent<unknown>) => {
        if (typeof data !== 'object' || data === null || !('type' in data)) return;
        if (data.type === 'netjes:failed') reject(new Error('netjes: the service worker could not complete the offline request'));
        if (data.type === 'netjes:done' && 'generation' in data && Number.isSafeInteger(data.generation)) resolve();
      };
      worker.postMessage(message, [channel.port2]);
    });
  } finally {
    clearTimeout(timeout);
    channel.port1.close();
  }
}

/** Match the worker's reader, which accepts older entries and does not read the cache list. */
function isOfflineState(value: unknown): value is { scope: string | null; generation: number; caches?: unknown } {
  if (typeof value !== 'object' || value === null) return false;
  const { scope, generation, changedAt, dropping } = value as {
    scope?: unknown; generation?: unknown; changedAt?: unknown; dropping?: unknown;
  };
  return (
    (scope === null || typeof scope === 'string') &&
    typeof generation === 'number' && Number.isSafeInteger(generation) && generation >= 0 &&
    (changedAt === undefined || (typeof changedAt === 'number' && Number.isFinite(changedAt))) &&
    (dropping === undefined || typeof dropping === 'boolean')
  );
}

function nextGeneration(current: number): number {
  const words = new Uint32Array(2);
  for (;;) {
    crypto.getRandomValues(words);
    const generation = ((words[0] ?? 0) & 0x1fffff) * 2 ** 32 + (words[1] ?? 0);
    if (generation !== current && generation !== 0) return generation;
  }
}

async function clearCaches(registration: ServiceWorkerRegistration): Promise<void> {
  const key = new URL('__netjes-offline-state', registration.scope).href;
  for (const name of await caches.keys()) {
    if (!name.endsWith(':state')) continue;
    const clear = async () => {
      const state = await caches.open(name);
      const stored = await state.match(key);
      if (!stored) return;

      const current: unknown = await stored.json();
      if (!isOfflineState(current)) throw new Error('netjes: the offline cache state is invalid');
      const prefix = name.slice(0, -':state'.length);
      const pages = Array.isArray(current.caches) && current.caches.every((cache) => typeof cache === 'string')
        ? current.caches
        : [`${prefix}:documents`, `${prefix}:payloads`];
      const next = {
        scope: current.scope,
        generation: nextGeneration(current.generation),
        caches: pages,
        changedAt: Date.now(),
        dropping: true,
      };
      // The worker can finish a clear whose deletes fail after this write.
      await state.put(key, Response.json(next));
      for (const pageCache of pages) await caches.delete(pageCache);
      await state.put(key, Response.json({ ...next, dropping: false }));
    };
    if (navigator.locks) {
      await navigator.locks.request(name, clear);
    } else {
      await clear();
    }
  }
}

/** Asks this app's worker to keep one or more pages, and waits for it to finish. */
export async function keepOffline(href: Href | readonly Href[]): Promise<void> {
  const workers = serviceWorkers();
  if (!workers) return;
  const base = basePath();
  const registration = await registrationFor(workers, base);
  if (!registration) return;
  const urls = (typeof href === 'string' ? [href] : href).map((url) => {
    if (!url.startsWith('?') && !url.startsWith('#')) return withBasePath(url, base);
    const current = new URL(url, window.location.href);
    return current.pathname + current.search + current.hash;
  });
  await send(registration.active, { type: 'netjes:keep', urls }, KEEP_TIMEOUT_MS);
}

/** Clears this app's stored pages. Await this before signing a visitor out. */
export async function clearOffline(): Promise<void> {
  const workers = serviceWorkers();
  if (!workers) return;
  const registration = await registrationFor(workers, basePath());
  if (!registration) return;
  try {
    await send(registration.active, { type: 'netjes:clear' }, CLEAR_TIMEOUT_MS);
  } catch {
    await clearCaches(registration);
  }
}
