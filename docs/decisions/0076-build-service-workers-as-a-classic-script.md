# 0076 – Build service workers as a classic script

Status: accepted

## Context

An app that wants offline pages needs a worker under its own URL scope. Browsers check the registered script URL for updates, and the worker can use the client build ID to identify assets from the same deployment.

## Decision

`netjes({ serviceWorker: 'sw.ts' })` takes a worker entry relative to the Vite root. Once Vite writes the client manifest, the plugin bundles the worker into a single classic script at `dist/client/sw.js`. It keeps the files from the client build and defines `__NETJES_BUILD__` using the same manifest hash as the server. Vite serve and the SSR build skip the worker.

`registerServiceWorker()` uses the base path from the document to register the script within the app's scope. The client entry reads the worker's `netjes-stored` navigation timing marker to preserve seeded query timestamps on hard reload, just as a stored navigation payload keeps its timestamps.

## Alternatives considered

- **A hashed worker filename.** An already registered worker would keep checking its old script URL until a page registered the new one.
- **An ES module build.** A classic bundle loads as a single script through the browser's default service worker registration.
- **A copy in `public/`.** An app can maintain its own worker that way. A plugin build lets the app import TypeScript modules and use the manifest hash.

## Consequences

- An app opts in by setting the Vite option and calling `registerServiceWorker()` from the browser in production.
- The production build publishes the worker alongside the client assets under the app's base path.
