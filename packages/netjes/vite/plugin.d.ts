import type { DefaultOptions } from '@tanstack/react-query';
import type { Options as ReactOptions } from '@vitejs/plugin-react';
import type { PluginOption } from 'vite';

/** Options for the `netjes()` Vite plugin. */
export type NetjesPluginOptions = {
  /**
   * The directory of page files (Next.js App Router conventions), relative to the Vite root. Must match
   * Netjes:AppDirectory. Default `app`. The client build copies the metadata files at its root (`favicon.ico`,
   * `icon*`, `apple-icon*`, `manifest.webmanifest` or `manifest.json`) into `dist/client` and lists them in
   * `dist/client/.vite/metadata-files.json`, which the .NET app links; a file of the same name in `public/` fails the build.
   */
  appDir?: string;
  /**
   * Like Next.js's `basePath`: the path the app is mounted under with `app.UsePathBase(...)`, e.g. `/docs`.
   * Built asset URLs get it; links, forms, redirects and router calls get it from the server at runtime.
   */
  basePath?: string;
  /** Service worker entry relative to the Vite root. The client build writes it as a classic script at `dist/client/sw.js`. */
  serviceWorker?: string;
  /**
   * Page packages, by npm name: installed packages whose `package.json` has a `netjes` field, and which the .NET app
   * mounts at a prefix. Their convention files join the page module map and both builds, their sources and stylesheet
   * join the app's Tailwind CSS build, and the client build records them in `dist/client/.vite/netjes.json`, where the
   * .NET app finds them in production. Needs Tailwind CSS on.
   */
  packages?: readonly string[];
  /** Options for @vitejs/plugin-react, which netjes() includes. */
  react?: ReactOptions;
  /** Tailwind CSS through @tailwindcss/vite. Default true; `@import "tailwindcss"` in a CSS file a layout imports. */
  tailwind?: boolean;
  /**
   * The built-in TanStack Query client, seeded from C# with `PageResult.WithQuery`. Default true. `false` removes it
   * (and TanStack Query from the bundle); an object configures it. Options are written into the bundle as literals,
   * so plain values (numbers including Infinity, strings, booleans, objects, arrays) work and functions are rejected.
   * In tests, unless `test` is false, `createTestApp()` from `netjes/testing` starts from the same `defaultOptions`,
   * except `retryDelay` and the queries' `gcTime`.
   */
  query?: boolean | { defaultOptions?: DefaultOptions };
  /**
   * Vitest defaults (jsdom, Testing Library cleanup, no e2e/ or build output), each only where the app's own `test`
   * settings leave it unset, with two exceptions that are added to what the app sets: Netjes's own setup file, after
   * the app's own `setupFiles`, and `provide['netjes:query']`, the `query` option's `defaultOptions` for
   * `createTestApp()` (none with `query: false`). Default true; `false` adds none of them. Under Vitest 5, inline
   * `test.projects` that share the root's Vite server get none of them unless the root sets `sharedViteServer: false`.
   */
  test?: boolean;
};

/** The Netjes Vite plugin: page routes, the client and server builds, the dev server, TanStack Query, Tailwind and Vitest defaults. */
export default function netjes(options?: NetjesPluginOptions): PluginOption[];
