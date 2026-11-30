import netjes from 'netjes/vite';
import { defineConfig } from 'vite';

export default defineConfig({
  // The help center page package, which Program.cs mounts at /help: its pages join the page module map, and its
  // stylesheet and sources join the Tailwind build. sw.ts is built to /sw.js, the app's service worker.
  plugins: [netjes({ packages: ['@netjes-examples/help-center'], serviceWorker: 'sw.ts' })],
  // Lets a second dev server (the e2e suite's /base copy) keep its own dependency cache.
  cacheDir: process.env.VITE_CACHE_DIR,
});
