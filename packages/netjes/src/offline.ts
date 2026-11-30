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

async function clearCaches(scope: string): Promise<void> {
  const prefix = `netjes-offline:${scope}`;
  const state = await caches.open(`${prefix}:state`);
  const key = new URL('__netjes-offline-state', scope).href;
  const stored = await state.match(key);
  let scopeValue: string | null = null;
  let generation = 0;
  if (stored) {
    const current: unknown = await stored.json();
    if (typeof current !== 'object' || current === null || !('scope' in current) || !('generation' in current) ||
      (current.scope !== null && typeof current.scope !== 'string') ||
      typeof current.generation !== 'number' || !Number.isSafeInteger(current.generation) || current.generation < 0) {
      throw new Error('netjes: the offline cache state is invalid');
    }
    scopeValue = current.scope;
    generation = current.generation;
  }
  // Fence out earlier requests before deleting the caches they might otherwise refill.
  await state.put(key, Response.json({ scope: scopeValue, generation: generation + 1 }));
  await Promise.all(['documents', 'payloads', 'assets', 'shell'].map((kind) => caches.delete(`${prefix}:${kind}`)));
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
    await clearCaches(registration.scope);
  }
}
