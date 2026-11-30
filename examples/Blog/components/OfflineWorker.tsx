import { registerServiceWorker } from 'netjes';
import { useEffect } from 'react';

/**
 * Registers the app's service worker (sw.ts, built to /sw.js) once the page is interactive, at the app's base path.
 * It does nothing in development, where there is no worker, and a browser that refuses one leaves the pages as they are.
 */
export function OfflineWorker() {
  useEffect(() => {
    registerServiceWorker().catch((error: unknown) => console.warn('The offline worker could not be registered.', error));
  }, []);
  return null;
}
