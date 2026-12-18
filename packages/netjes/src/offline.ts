/// <reference types="vite/client" />

import { type Href, isHrefShape } from './href.ts';
import { DATA_ELEMENT_ID } from './payload.ts';
import { committedAddress, withBasePath } from './router.tsx';

declare const __NETJES_DEV__: boolean;

const KEEP_TIMEOUT_MS = 30_000;
type OfflineMessage = { type: 'netjes:keep'; urls: string[] };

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
        if (data.type === 'netjes:done') resolve();
      };
      worker.postMessage(message, [channel.port2]);
    });
  } finally {
    clearTimeout(timeout);
    channel.port1.close();
  }
}

/** Asks this app's worker to keep one or more pages, and waits for it to finish. */
export async function keepOffline(href: Href | readonly Href[]): Promise<void> {
  const workers = serviceWorkers();
  if (!workers) return;
  const base = basePath();
  const address = committedAddress();
  const registration = await registrationFor(workers, base);
  if (!registration) return;
  const urls = (typeof href === 'string' ? [href] : href).map((url) => {
    if (!url.startsWith('?') && !url.startsWith('#')) return withBasePath(url, base);
    const current = new URL(url, address);
    return current.pathname + current.search + current.hash;
  });
  await send(registration.active, { type: 'netjes:keep', urls }, KEEP_TIMEOUT_MS);
}

/** What follows `<prefix>:pages:` in a page cache's name: the visitor's scope and the cache's random id, nothing more. */
const PAGE_CACHE_REST = /^[A-Za-z0-9_-]{1,64}:[0-9a-f]{32}$/;

/**
 * Deletes this app's stored pages: every cache the worker named as a page cache of the app's base path, listed again
 * until none is left. It needs no worker and sends no message. Sign the visitor out first, then await it.
 */
export async function clearOffline(): Promise<void> {
  if (typeof caches === 'undefined') return;
  // The worker names a visitor's cache `netjes-offline:<registration scope>:pages:<scope>:<id>`, registered at the base
  // path. The whole name counts: a nested app at `/docs/:pages:x` has caches that start with this prefix too.
  const prefix = `netjes-offline:${new URL(`${basePath()}/`, window.location.href).href}:pages:`;
  const isPageCache = (name: string) => name.startsWith(prefix) && PAGE_CACHE_REST.test(name.slice(prefix.length));
  // A worker can open a cache after a listing; it opens at most one per page response, so this ends.
  for (;;) {
    const names = (await caches.keys()).filter(isPageCache);
    if (names.length === 0) return;
    await Promise.all(names.map((name) => caches.delete(name)));
  }
}
