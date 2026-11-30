import { offlinePages } from 'netjes/service-worker';

declare const self: ServiceWorkerGlobalScope;

// The app's base path is where this worker was registered (registerServiceWorker() registers it at the base path), so
// the same build works at the site's root and under a PathBase.
const basePath = new URL(self.registration.scope).pathname.replace(/\/+$/, '');

// The home page and the docs are `.AvailableOffline()` in C#: the server marks them, and this keeps them. /offline is
// shown for a page that was never kept.
const offline = offlinePages({ fallback: '/offline', networkTimeout: 3000, basePath });

self.addEventListener('install', (event) => {
  offline.install(event);
  // Take over from an older worker, and over the pages already open, without waiting for them to close: the first
  // visit's pages are kept too.
  void self.skipWaiting();
});
self.addEventListener('activate', (event) => {
  offline.activate(event);
  event.waitUntil(self.clients.claim());
});
self.addEventListener('fetch', (event) => {
  if (offline.handle(event)) return;
  // Everything else goes to the network as it would without a worker.
});
self.addEventListener('message', (event) => offline.message(event));
