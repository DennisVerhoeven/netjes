# 0072 – Metadata files live at the app root, are served at the site root and are linked by the server

Status: accepted

## Context

An installable web app needs icons, a home screen icon and a web app manifest, linked from every page with the right `type` and `sizes`. Apps wrote those `<link>` tags by hand in their root layout, or set `metadata.icons`, with files in `public/`. Under a base path each `href` needed the base path in front, so layouts called `useBasePath()` just to link an icon, and a changed icon kept its URL, which browsers cache hard. Next.js recognises `favicon.ico`, `icon*`, `apple-icon*` and `manifest.*` in `app/` and links them itself. Netjes renders the head from React, but the document .NET writes when no sidecar is ready (ADR 0013) cannot run page code, and `app/` holds the app's source, which must never be served.

## Decision

- `favicon.ico`, `icon.{ico,png,svg,jpg,jpeg}` and `icon1.png` and on, `apple-icon.{png,jpg,jpeg}` and on, and `manifest.webmanifest` or `manifest.json` count as metadata files at the root of the app directory only, by those names in lower case.
- They are served at the site root. In development a file provider over `app/` serves exactly those names, and nothing else: no other file, no nested folder, no other case, no percent-encoded spelling. The build copies them into `dist/client`, where the static files serve them.
- The server links them: `MetadataFiles` reads each file's content type from its extension, its `sizes` from its header (a PNG's IHDR, an ICO's directory, a JPEG's frame, `any` for an SVG) and a hash of its content, and sends the links as `document.head` in the payload, under the base path. `Document` writes them after the charset, and the client-render shell writes the same ones. An icon's URL carries `?` and the hash; `favicon.ico` and the manifest keep plain URLs, which browsers and installs request by name.
- Production links only the files the plugin listed in `dist/client/.vite/metadata-files.json`, never a file merely because it sits in `dist/client`, which also holds what Vite copied from `public/`: so development and production link the same files.
- A file of the same name in `public/` would shadow one: it stops the start in development and fails the build. A metadata file below the root of `app/`, or in a page package, is a route warning and is ignored.
- `metadata.icons` still writes its own links; with both, development warns once.

## Alternatives considered

- **Recognising the files in nested folders, as Next.js does for segment icons.** A page's icon would differ per route, which few apps need, and every nested name would need serving rules of its own. Left for later.
- **Linking from the route tree in React.** The client-render shell would have no icons, and a route without metadata would need the files' list sent anyway.
- **Linking every metadata-named file in `dist/client` in production.** An existing `public/manifest.json` would gain a link in production only.
- **A general static file server over `app/` with a deny list.** One missed pattern exposes source; an allow list of exact names cannot.

## Consequences

- An app puts `icon.svg`, `apple-icon.png` and `manifest.webmanifest` in `app/` and writes no `<link>` tags; under a base path they carry it.
- The template's icon is `app/icon.svg`, and its root layout sets no `icons`. Existing apps with `public/favicon.svg` and `metadata.icons` keep working.
- An app with the same name in `public/` and `app/` has to remove one.
