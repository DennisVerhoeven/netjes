// The worker docs/guides/offline.md shows, as an app writes it.
import { offlinePages } from '../../../src/service-worker.ts';

declare const self: ServiceWorkerGlobalScope;

const offline = offlinePages({ fallback: '/offline', networkTimeout: 3000, basePath: '' });

self.addEventListener('install', (event) => offline.install(event));
self.addEventListener('activate', (event) => offline.activate(event));
self.addEventListener('fetch', (event) => {
  if (offline.handle(event)) return;
  // The app's own rules for everything else.
});
self.addEventListener('message', (event) => offline.message(event));
