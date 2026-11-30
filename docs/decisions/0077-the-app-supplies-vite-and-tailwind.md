# 0077 – The app supplies Vite and Tailwind

Status: accepted

## Context

An app builds with its Vite installation. When `netjes` is linked into a workspace, resolving Vite from the sidecar's location can start a second copy for development. Resolving `@tailwindcss/vite` from the linked package can also select a different installation from the app's.

Vite compiles a linked page package's TypeScript from its real path. A `tsconfig.json` that extends a config available only in the app, or refers to a relative path from a different checkout, fails during the transform with little context about the page package.

## Decision

- The sidecar resolves Vite from the app root. It falls back to the Vite it resolves from `netjes` if it cannot find one from the app. A version outside the `vite` peer range (`>=7`) gets one warning and the same fallback.
- The Vite plugin resolves `@tailwindcss/vite` from the app's Vite root, with the same package-local fallback when the app cannot find it. The React plugin stays a dependency of `netjes`.
- Netjes exports its strict TypeScript compiler options as `netjes/tsconfig.strict-app.json`. A linked page package's `tsconfig.json` is checked at build start. Each step of its `extends` chain resolves from the config that declares it. A missing base reports the page package, the config, the reference and how to fix it.

## Alternatives considered

- **Resolve tools from `netjes`.** A linked checkout's dependencies would determine the dev server and Tailwind versions even when the app declares its own.
- **Require hoisting or relative workspace paths.** Either would tie dependency resolution to a specific install layout and leave a page package's config harder to reuse.

## Consequences

The app can declare the tools it runs in development and production builds. Page packages can declare their shared configs as development dependencies and extend them by name. The package-local fallback keeps setups that already rely on that resolution working. [pnpm workspaces](../guides/page-packages.md#pnpm-workspaces)
