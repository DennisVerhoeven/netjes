# HelpCenter: an example page package

A help center that an app mounts at a prefix. It is a page package with two halves of one version, both in this folder.

- The [Blog](../Blog/README.md) mounts it at `/help` and develops it.
- [TaskBoard](../TaskBoard/README.md) mounts it at `/(marketing)/help` and replaces one of its pages.

Neither half is published. `scripts/check-packages.sh` packs both and installs them into a new app, as a registry would.

| Half | Name | What it holds |
|---|---|---|
| npm | `@netjes-examples/help-center` ([package.json](package.json)) | The pages, layouts and boundaries in `app/`, components in `src/`, the design tokens in `styles/help-center.css`, and the package's own generated file, `generated/netjes.ts` |
| NuGet | `Netjes.Examples.HelpCenter` ([HelpCenter.csproj](HelpCenter.csproj)) | The descriptor (`HelpCenterPackage.cs`) and `MapHelpCenter` (`HelpCenterEndpoints.cs`). `MapHelpCenter` mounts the pages and maps their loaders, a page action, the server action `help.vote` and a JSON endpoint below the mount |

## Mounting it

```csharp
builder.Services.AddHelpCenter();
// ...
app.MapHelpCenter("/help");   // before app.MapPages()
app.MapPages();
```

```ts
// vite.config.ts
export default defineConfig({ plugins: [netjes({ packages: ['@netjes-examples/help-center'] })] });
```

The prefix is in folder syntax and can hold a route group or a value: `/help`, `/(marketing)/help`, `/[tenant]/help`.

The package's files merge into the app's folders under the prefix. Its `layout.tsx` wraps the app's own pages in that folder, and its `(center)` group wraps an app page in `app/help/(center)/`.

## The pages

| File | URL below the mount | C# |
|---|---|---|
| `app/layout.tsx` | every page | none. A band with the package's navigation inside the app's layouts, with no page shell. |
| `app/page.tsx` | `/` | `MapPageLoader("/")` returns the articles |
| `app/(center)/layout.tsx` | the `(center)` group | `MapLayoutLoader("app/(center)")` returns the list of articles beside each page |
| `app/(center)/articles/[slug]/page.tsx` | `/articles/[slug]` | `MapPageLoader`, with `Page.NotFound()` for an unknown article. `MapPageAction` takes a note, with and without JavaScript. The "Was this helpful?" buttons call `help.vote`. |
| `app/contact/page.tsx` | `/contact` | `MapPageLoader("/contact")`. Its form posts JSON to `MapPost("/messages")`, which takes a message of up to 2000 characters. |
| `app/not-found.tsx`, `app/error.tsx` | an unknown URL below the mount, and an error in a page | none |

Readers post notes and messages without signing in. The in-memory store in `HelpCenterStore.cs` stands in for a database and keeps the newest 200 notes and the newest 200 messages, and counts every one.

The pages link with the package's own `Link`, `Form` and `useHref` from `generated/netjes.ts`. They put the mount and the app's base path in front of each href, so `<Link href="/contact">` goes to `/help/contact` in the Blog. A redirect from C# goes through `PagePackageMount.Url`, which does the same on the server.

## Developing it

- The Blog writes `generated/netjes.ts`: it mounts the package with `.WriteTypes("../HelpCenter/generated/netjes.ts")`. Start the Blog in Development, or run `npx netjes generate` in `examples/Blog`. `npx netjes generate --check` there fails when the file is out of date. The keys sit below the mount, so the file is the same under any mount. Never edit it by hand.
- `npm run typecheck` checks the package under `packages/netjes/tsconfig.strict-app.json` and `noPropertyAccessFromIndexSignature`. An app's own `tsc` never sees a package's pages, so the package uses the strictest flags an app can set. The root `npm run typecheck` runs it.
- Both halves share the repository's version, in three places: `version` in `package.json`, the `<Version>` the project takes from `Directory.Build.props`, and the peer range `^<version>` on `netjes`. An app stops at startup when its halves differ in version or its Netjes is outside the range. `node scripts/release.mjs check` and `VersionTests` check all three, and a release changes them ([RELEASING.md](../../RELEASING.md)).
- The pages use Tailwind classes made from the package's tokens (`bg-help-accent`, `text-help-muted`). The Vite plugin imports `styles/help-center.css` into the app's Tailwind build and adds `app` and `src` as sources. An app restyles the package by setting the `--help-*` variables in its own stylesheet.
