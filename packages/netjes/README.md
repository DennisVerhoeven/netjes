# netjes

The npm half of [Netjes](https://github.com/DennisVerhoeven/netjes), a React framework for building apps and sites on ASP.NET Core: pages in `app/` with the Next.js App Router conventions, C# loaders and server actions, server rendering, client navigation. This package holds the Vite plugin, the client router and components, the Node sidecar that renders pages for the .NET app, the `netjes` command and the app template. The ASP.NET Core half is the [`Netjes`](https://www.nuget.org/packages/Netjes) NuGet package, released at the same version.

## Start an app

You need Node.js `^22.22.2 || ^24.15.0 || >=26.0.0` (Node.js 22.22.2 or a later 22, 24.15.0 or a later 24, or 26 or newer) and the .NET 10 SDK.

```bash
npx netjes new my-app
cd my-app
npm run dev          # http://localhost:5080
```

`netjes new` writes an ASP.NET Core app with React pages, Tailwind CSS, TanStack Query, zod, Vitest, a C# test project, a Playwright suite and Docker files, and references `netjes` and `Netjes` at the same exact version.

## Add it to a project

```bash
npm install netjes@0.0.6 react react-dom zod @tanstack/react-query
npm install -D vite tailwindcss @tailwindcss/vite
```

```ts
// vite.config.ts
import netjes from 'netjes/vite';
import { defineConfig } from 'vite';

export default defineConfig({ plugins: [netjes()] });
```

Tailwind CSS and the TanStack Query client are on by default; `netjes({ tailwind: false, query: false })` turns them off, and then they need not be installed. `vitest`, `jsdom`, `@testing-library/react` and `web-vitals` are optional peers, used when installed. Use the version of `netjes` that matches the app's `Netjes` NuGet package; `npx netjes info` checks it.

Icons and a web app manifest in `app/` and social images in route folders are served and linked by the server, `export const viewport` sets the viewport and theme color, `netjes({ serviceWorker: 'sw.ts' })` builds the app's service worker, which the app registers and wires to `offlinePages()` to keep pages for offline use, and the plugin and `netjes new` work in a pnpm workspace ([Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md), [Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md)).

A page package, an npm package that brings pages for the app to mount at a prefix, is listed in the plugin's options, `netjes({ packages: ['@acme/help-center'] })`, so the app's build compiles its pages and its Tailwind classes, with Tailwind on ([Page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md)).

## Entry points

| Import | What it holds |
|---|---|
| `netjes` | Components and hooks: `Link`, `Form`, `Image`, `Script`, `definePage`, `useAction`, `useRouter` and the rest, `mounted`, which a page package's generated file calls for links below its mount, and `CSP_SCRIPT_HASHES`, the hashes of Netjes's inline scripts for a Content-Security-Policy without a nonce |
| `netjes/og` | Server-only `ImageResponse` for generated social images. Uses the optional MPL-2.0 peers Satori and resvg-wasm, and the SIL Open Font License font Geist. |
| `netjes/vite` | The Vite plugin |
| `netjes/testing` | `createTestApp()`, for rendering pages and components in Vitest, and `renderDocument()` and `inlineScriptHashes()`, for a page's whole document and the inline scripts in it |
| `netjes/vitals` | `useReportWebVitals` and `<WebVitals />` |
| `netjes/zod` | `deferred(schema)`, for values that loaders stream with `Page.Defer` |
| `netjes/service-worker` | `offlinePages()`, which gives an app's own service worker offline pages: it stores the pages the server marked `.AvailableOffline()`, one cache per visitor, and shows them when the network fails ([Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md)) |
| `netjes/tsconfig.strict-app.json` | The strict TypeScript options, for a page package's `tsconfig` to extend by package name |
| `netjes` (bin) | The command: `new`, `dev`, `build`, `start`, `generate`, `routes`, `export`, `info`, `agents` |

Each import is an ES module with its type declarations, so an app's `tsc` reads the declarations and checks only the app's own code, also under stricter compiler options such as `exactOptionalPropertyTypes` or `noPropertyAccessFromIndexSignature` (see [TypeScript setup](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/vite-plugin.md#typescript-setup)). The TypeScript sources are in the package too, for the source maps: an editor's go to definition and a stack trace lead to them.

## Documentation

`<Image>` can request an aspect cut for public images, including files an app makes available through a registered source. It uses CSS when a server cut is not available. See the [images guide](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/images.md).

- [Getting started](https://github.com/DennisVerhoeven/netjes/blob/main/docs/getting-started.md)
- [All guides](https://github.com/DennisVerhoeven/netjes/blob/main/docs/README.md)
- [React API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/react-api.md)
- [Vite plugin](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/vite-plugin.md)
- [The netjes command](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/cli.md)

Report bugs in the [issue tracker](https://github.com/DennisVerhoeven/netjes/issues), and security problems privately, as the [security policy](https://github.com/DennisVerhoeven/netjes/security/policy) describes. MIT licensed.
