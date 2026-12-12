---
name: netjes
description: Use when building or changing a Netjes app (React pages in app/ served by ASP.NET Core): adding pages, layouts, C# loaders, server actions, JSON endpoints, caching, streaming, tests or deployment. Covers the app/ and Features/ conventions, generated/netjes.ts, and the commands that check the work.
---

# Building a Netjes app

Netjes renders React pages from ASP.NET Core. C# receives every request and owns routing, loaders, actions, authorization and caching. A Node sidecar renders the React tree to HTML. The browser hydrates it, and later navigations fetch the next page's props as JSON from the same C# endpoints.

The file conventions in `app/` are the Next.js App Router's. There are no React Server Components and no `route.ts`: data comes from C# loaders, and APIs are minimal API endpoints.

## Where things go

- `app/**/page.tsx`: a page. `app/blog/[slug]/page.tsx` serves `/blog/{slug}`. Layouts, boundaries and folder rules: [references/routing.md](references/routing.md).
- `Features/<Feature>/*.cs`: the C# side of a feature. An extension method maps it, and `Program.cs` calls that method before `app.MapPages()`. Loaders and actions: [references/data-and-actions.md](references/data-and-actions.md).
- `generated/netjes.ts`: zod schemas and typed references generated from the C# types and the page files. Read it to see what a page receives.
- Page packages: pages, layouts and loaders from an npm and NuGet package pair. The package's extension in `Program.cs` mounts them at a prefix, as in `app.MapHelpCenter("/help")` before `app.MapPages()`. `netjes({ packages })` in `vite.config.ts` lists them. Their files stay in `node_modules` and merge into `app/` folder by folder. Never copy them into `app/`. Mounting, replacing a page and the root layout: [references/routing.md](references/routing.md#page-packages).
- `components/`: React components and their tests. See [references/testing.md](references/testing.md).
- `tests/<App>.Tests/`: the C# tests (xUnit v3 and `WebApplicationFactory`). An app made with `netjes new` has them.
- `e2e/`: the Playwright specs, which `npm run test:e2e` runs.
- The root `tests/` and `e2e/` are outside the app's build (`DefaultItemExcludes`). Put the app's own C# elsewhere.
- `scripts/`: code that runs only in Node.

`netjes new` writes two TypeScript projects. `tsconfig.app.json` checks the app's code without Node's types, so a component that reads `process` or imports `node:*` fails `npm run typecheck`. `tsconfig.node.json` checks `scripts/`, `e2e/`, `vite.config.ts` and `playwright.config.ts` with Node's types. Do not add `node` to the `types` of `tsconfig.app.json`.

## The loop for any change

1. Write the failing test first: a Vitest component test, or a C# test for loader and action logic.
2. Change the C# record, loader or action. Run `npx netjes generate` so `generated/netjes.ts` matches. A running `npm run dev` rewrites it on restart. Run it after updating a page package too, because the app's file routes the package's pages.
3. Use the generated names in React: `pages['/pattern']`, `layouts['app/folder']`, `serverActions['name']`, `api['GET /api/...']`, `route('/pattern', params)`, `endpointUrl('GET /api/...', params)`.
4. Check with `npm test`, `npm run typecheck`, `dotnet build` (warnings are errors), `npx netjes generate --check` and `npm run routes` (route warnings). An app made with `netjes new` also has `dotnet test tests/<App>.Tests` for the C# tests and `npm run test:e2e`, which a page or form change needs.

## A page with data, end to end

```csharp
// Features/Posts/PostPages.cs
namespace MyApp.Features.Posts;

public static class PostPages
{
    public sealed record PostProps(string Slug, string Title, string Body);

    public static void MapPostPages(this IEndpointRouteBuilder app)
    {
        // The parameter name matches [slug]; Page.Props names the props type for the generated schema.
        app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) =>
            posts.Find(slug) is { } post
                ? Page.Props(new PostProps(post.Slug, post.Title, post.Body))
                    .WithMetadata(new PageMetadata { Title = post.Title })
                : Page.NotFound());
    }
}
```

```tsx
// app/blog/[slug]/page.tsx
import { Link, definePage } from 'netjes';
import { pages, route } from '../../../generated/netjes.ts';

export default definePage(pages['/blog/[slug]'], function Post({ title, body }) {
  return (
    <article>
      <Link href={route('/blog')}>All posts</Link>
      <h1>{title}</h1>
      <p>{body}</p>
    </article>
  );
});
```

`Program.cs` calls `app.MapPostPages();` before `app.MapPages();`. A page without a loader is a plain default export with no props.

## Rules

Data and decisions
- Decisions live in C#: data access, validation, authorization (`.RequireAuthorization()`, `Page.Forbidden()`), redirects and caching. React renders what it is sent.
- Loaders and actions return Netjes results (`Page.Props(...)`, `Page.NotFound()`, `ServerAction.Ok(...)`), so their types reach `generated/netjes.ts`. Use records for everything that crosses to the browser.
- Server state goes through TanStack Query, seeded from the loader with `.WithQuery(key, data)`. No `useEffect` fetching.
- Never edit `generated/netjes.ts`. Regenerate it and commit it with the change.
- `Netjes:PublicConfig` and shared props are sent to the browser.
- Once any component calls `endpointUrl`, every route with an `endpointUrl` key is sent too, including Development-only endpoints. Keep secrets out of routes and authorize on the endpoint.

zod at every boundary
- `definePage` and `defineLayout` take the generated schemas.
- `useSearchParams(schema)` and `useParams(schema)` take schemas defined at module level.
- `useHistoryState(name, initial, schema)` types what a history entry holds.
- `api[...].response.parse(...)` checks fetched JSON. Take the URL from `useHref(endpointUrl(...))`, never by hand.
- `usePublicConfig(schema)` reads public config.
- `Href.parse(...)` or `isHref(...)` checks URLs from a CMS.
- A link that C# sends to one of the app's pages is a `Href` in the record, as in `new Href("/about")`. It is generated as the `Href` schema, so `<Link href>` receives it checked. A link to an endpoint or a file stays a `string`.
- No `any`, and no casts of server data.

Links, forms and pages
- Internal links use `<Link>` and `route()`. Forms use `<Form>` with `useAction` and work without JavaScript.
- A form whose changes would be lost by leaving holds navigations with `useNavigationGuard` and asks the visitor. See [references/routing.md](references/routing.md).
- Give each page its own title with `metadata`, or `PageMetadata` from C#.
- Keep the "Skip to content" link first in the root layout `app/layout.tsx`, even when the site's chrome is in a group layout such as `app/(site)/layout.tsx`.
- After a client navigation the router announces the page by its title and restarts the focus at the top. See [references/routing.md](references/routing.md).

Metadata, images and redirects
- Put icons, `apple-icon.png` and `manifest.webmanifest` at the root of `app/`. Netjes serves and links them.
- Put `opengraph-image.png` or `twitter-image.jpg`, plus an optional `.alt.txt`, in a route folder for share images.
- Set the viewport with `export const viewport`, never a `<meta>` of your own. See [routing](references/routing.md#metadata).
- For a generated share card, put `opengraph-image.tsx` or `twitter-image.tsx` in an app route folder and return `ImageResponse` from `netjes/og`. Install `satori` and `@resvg/resvg-wasm`. Give the image its own C# loader with `MapMetadataImageLoader`. Use `CachePage` only for public image data, tagged with the record it reads.
- To redirect old addresses with 301, 302 or 308, or answer 410 Gone when nothing serves them, register `MapNotFoundHandler`. It never intercepts a working page, a static file or an authorization denial. See [routing](references/routing.md#redirects-for-missing-addresses).
- For images from an app's file store, register `AddNetjesImageSource` with a stable cache namespace and return only public files. Open the exact public revision with an immutable key or a conditional read. Set `Netjes:Images:Aspects` to the cuts the app needs.
- Transform private raster images with `IImageTransformer` after the app's own authorization, outside output caching. The transformer rejects SVG input.

Caching, offline and shipping
- Tag cached output at render time with `Page.Props(...).WithCacheTags(...)` or `IPageCacheTags`. This works in cached loaders, deferred tasks and other output-cached endpoints. See [caching](references/caching-and-streaming.md#output-cached-pages).
- Read [references/caching-and-streaming.md](references/caching-and-streaming.md) before using `.CachePage`, `Page.Defer`, `netjes export` or `netjes/service-worker`.
- A page that opens offline opts in with `.AvailableOffline()` and needs a worker built on `netjes/service-worker`. See [offline pages](references/caching-and-streaming.md#offline-pages).
- With pnpm, `netjes new` writes a pnpm Dockerfile and the app runs on the host. See [deployment](references/deployment.md#docker).
- Shipping: [references/deployment.md](references/deployment.md).

## Commands

| Command | What it does |
|---|---|
| `npm run dev` | `dotnet watch` with Vite HMR on http://localhost:5080 |
| `npm test`, `npm run typecheck` | Vitest, and strict TypeScript |
| `dotnet test tests/<App>.Tests` | The C# tests, in an app that has that project. No Node and no client build. |
| `npm run test:e2e` | Playwright, in an app that has that script. Run `npx playwright install chromium` once first. |
| `npx netjes generate [--check]` | Rewrite `generated/netjes.ts`. `--check` fails when it is stale. |
| `npm run routes` (`netjes routes [--json]`) | The route table and route warnings, as ASP.NET Core sees them |
| `npx netjes build` | Types, then the client and server bundles |
| `npx netjes start` | Run in Production |
| `npx netjes export [dir]` | Write the site as static HTML |
| `npx netjes info` | Versions and a check of the project setup |

## More

The guides go deeper: [routing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/routing.md), [data loading](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/data-loading.md), [actions and forms](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/actions-and-forms.md), [page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md), [rendering and streaming](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/rendering-and-streaming.md), [caching](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/caching.md), [images](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/images.md), [metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md), [security](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/security.md), [testing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/testing.md) and [deployment](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/deployment.md). Reference: the [React API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/react-api.md), the [C# API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/csharp-api.md) and the [options](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/options.md).

The same docs as plain text: an index in [llms.txt](https://raw.githubusercontent.com/DennisVerhoeven/netjes/main/llms.txt) and everything in [llms-full.txt](https://raw.githubusercontent.com/DennisVerhoeven/netjes/main/llms-full.txt). They follow the main branch. The installed version's sources and types are in `node_modules/netjes/`.
