# netjes

The npm half of [Netjes](https://netjes.io), a React framework for apps and sites on ASP.NET Core. Pages live in `app/` with the Next.js App Router conventions. C# loaders and server actions supply the data.

This package holds the Vite plugin, the client router and components, the Node sidecar that renders pages for the .NET app, the `netjes` command and the app template. The ASP.NET Core half is the [`Netjes`](https://www.nuget.org/packages/Netjes) NuGet package, released at the same version.

## Start an app

Requirements: the .NET 10 SDK and Node.js `^22.22.2 || ^24.15.0 || >=26.0.0`.

```bash
npx netjes new my-app
cd my-app
npm run dev          # http://localhost:5080
```

`netjes new` writes an ASP.NET Core app with React pages, Tailwind CSS, TanStack Query, zod, Vitest, a C# test project, a Playwright suite and Docker files. The app pins `netjes` and `Netjes` to the same exact version.

## Add it to a project

```bash
npm install netjes@0.0.7 react react-dom zod @tanstack/react-query
npm install -D vite tailwindcss @tailwindcss/vite
```

```ts
// vite.config.ts
import netjes from 'netjes/vite';
import { defineConfig } from 'vite';

export default defineConfig({ plugins: [netjes()] });
```

Tailwind CSS and the TanStack Query client are on by default. `netjes({ tailwind: false, query: false })` turns them off, and then you do not install them. `vitest`, `jsdom`, `@testing-library/react` and `web-vitals` are optional peers that Netjes uses when they are installed.

Keep `netjes` at the version of the app's `Netjes` NuGet package. `npx netjes info` checks it.

- Icons and a web app manifest in `app/`, and social images in route folders, are served and linked by the server.
- `export const viewport` sets the viewport and theme color.
- `netjes({ serviceWorker: 'sw.ts' })` builds the app's service worker. The app registers it and wires it to `offlinePages()` to keep pages for offline use.
- The plugin and `netjes new` work in a pnpm workspace.

See [Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md) and [Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md).

A page package is an npm package whose pages the app mounts at a prefix. Name it in the plugin's `packages` option so the build compiles its pages, and with Tailwind on, its Tailwind classes:

```ts
netjes({ packages: ['@acme/help-center'] })
```

See [Page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md).

## Navigation feedback

React and React DOM 19.2 or later in the 19.x series are required. With instant loading enabled and a `loading.tsx` file, Netjes wraps pages and layouts in `div` elements with `display: contents`. Check direct-child CSS selectors and layouts that restrict which elements can appear inside them, such as tables. A matching `loading.tsx` appears after 100 ms during client navigation. Use `useLinkStatus()` inside a `Link` to show which link was clicked. The server sends whole pages unless a loader opts in with `.AnswerInParts()`.

## Entry points

| Import | What it holds |
|---|---|
| `netjes` | Components and hooks: `Link`, `Form`, `Image`, `Script`, `definePage`, `useAction`, `useRouter` and the rest. Also `mounted`, which a page package's generated file calls for links below its mount, and `CSP_SCRIPT_HASHES`, the hashes of Netjes's inline scripts for a Content-Security-Policy without a nonce. |
| `netjes/og` | Server-only `ImageResponse` for generated social images. Needs the optional MPL-2.0 peers Satori and resvg-wasm. The font is Geist, under the SIL Open Font License. |
| `netjes/vite` | The Vite plugin |
| `netjes/testing` | `createTestApp()` renders pages and components in Vitest. `renderDocument()` renders a page's whole document, and `inlineScriptHashes()` lists the inline scripts in it. |
| `netjes/vitals` | `useReportWebVitals` and `<WebVitals />` |
| `netjes/zod` | `deferred(schema)`, for values that loaders stream with `Page.Defer` |
| `netjes/service-worker` | `offlinePages()` gives the app's own service worker offline pages. It stores the pages the server marked `.AvailableOffline()`, one cache per visitor, and shows them when the network fails. See [Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md). |
| `netjes/tsconfig.strict-app.json` | The strict TypeScript options. A page package's `tsconfig` extends it by package name. |
| `netjes` (bin) | The command: `new`, `dev`, `build`, `start`, `generate`, `routes`, `export`, `info`, `agents` |

Each import is an ES module with type declarations. An app's `tsc` reads the declarations and checks only the app's own code. This holds under stricter options such as `exactOptionalPropertyTypes` and `noPropertyAccessFromIndexSignature`. See [TypeScript setup](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/vite-plugin.md#typescript-setup).

The package ships its TypeScript sources for the source maps, so go to definition and stack traces lead to them.

`<Image>` requests an aspect cut for public images, including files from a registered image source. It falls back to CSS when no server cut is available. See the [images guide](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/images.md).

## Documentation

- [Getting started](https://github.com/DennisVerhoeven/netjes/blob/main/docs/getting-started.md)
- [All guides](https://github.com/DennisVerhoeven/netjes/blob/main/docs/README.md)
- [React API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/react-api.md)
- [Vite plugin](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/vite-plugin.md)
- [The netjes command](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/cli.md)

Report bugs in the [issue tracker](https://github.com/DennisVerhoeven/netjes/issues), and security problems privately, as the [security policy](https://github.com/DennisVerhoeven/netjes/security/policy) describes. MIT licensed.
