# __TITLE__

How this app is built, for coding agents and the people working with them. It is a [Netjes](https://github.com/DennisVerhoeven/netjes) app. ASP.NET Core receives every request and owns routing, data loading, server actions, authorization and caching. A Node sidecar renders the React pages. The browser hydrates them and navigates on the client.

## Netjes docs

- https://raw.githubusercontent.com/DennisVerhoeven/netjes/main/llms.txt: an index of the docs. https://raw.githubusercontent.com/DennisVerhoeven/netjes/main/llms-full.txt has the docs for building apps in one file. The same docs for people are at https://github.com/DennisVerhoeven/netjes/blob/main/docs/README.md.
- `.claude/skills/netjes/`: the conventions in short, with references for routing, data and actions, caching and streaming, testing and deployment. Read `SKILL.md` before you change pages, loaders or actions.
- The docs on main can be ahead of the version this app uses (`npx netjes --version`). The installed package and its types are in `node_modules/netjes/`.

## Layout

| Path | What |
|---|---|
| `app/` | Pages, as in the Next.js App Router: `page.tsx` is `/`, `about/page.tsx` is `/about`, `blog/[slug]/page.tsx` is `/blog/{slug}`. `layout.tsx` wraps the pages below it and stays mounted. Netjes renders `<html>`, `<head>` and `<body>` around the root layout, so the root layout returns only what goes inside `<body>`. `<html lang>` is `NetjesOptions.Lang`, or `PageMetadata.Lang` from a page's or a layout's C# loader. `loading.tsx`, `error.tsx`, `not-found.tsx`, `forbidden.tsx` and `unauthorized.tsx` are boundaries. `(group)` folders add no URL segment, `_private` folders are not routed. A mounted page package's pages, layouts and boundaries merge into these folders under its prefix. `document.test.ts` renders the home page's whole document, as the server sends it, with `renderDocument` from `netjes/testing`. |
| `Features/` | The C# side, one folder per feature (`namespace __NAME__.Features.Home`): page loaders (`MapPageLoader`), layout loaders (`MapLayoutLoader`), server actions (`MapAction`) and JSON endpoints, with records for what they take and return. Each feature has a `Map...` extension method that `Program.cs` calls. |
| `Program.cs` | Services and the pipeline: `AddNetjes`, `UseNetjes`, authentication (when you add it), `UseAntiforgery`, each page package's mount and each feature's `Map...`, and `app.MapPages()` last. |
| `components/` | React components, with their Vitest tests next to them (`*.test.tsx`). |
<!--netjes:if tests-->
| `tests/__NAME__.Tests/` | The C# tests. Put a new test of a loader or an action here. In the project `netjes new` writes, on xUnit v3, `AppFactory.cs` runs the real app in memory with `WebApplicationFactory`, with no Node and no client build, and `HomePageTests.cs` requests the home page and posts its form as the client router does. Do not put the app's C# in the root folders `tests/` and `e2e/`, which `netjes new` leaves out of the app's build (`DefaultItemExcludes` in `__NAME__.csproj`). |
<!--netjes:end-->
<!--netjes:if e2e-->
| `e2e/` | Playwright tests, which `npm run test:e2e` runs. The `playwright.config.ts` that `netjes new` writes runs them against the app twice: in Development (the Vite dev server) and in Production (the build). |
<!--netjes:end-->
| `generated/netjes.ts` | Generated from the C# types and the page files: zod schemas for page and layout props (`pages`, `layouts`), `sharedProps`, typed `serverActions`, `api` schemas for JSON endpoints, `endpointUrl()` for the URLs of the app's endpoints, `route()` and the `Href` type, the pages of mounted page packages included. Never edit it. Regenerate it with `npx netjes generate`. |
| `styles/global.css` | Tailwind CSS (`@import 'tailwindcss'`), imported by `app/layout.tsx`. |
| `app/icon.svg` | The app's icon (the Netjes mark; replace it). Metadata files at the root of `app/` (`favicon.ico`, `icon.*`, `apple-icon.*`, `manifest.webmanifest`) are served at the site root and linked from every page, with no `<link>` tags or `metadata.icons`. Only files at the root of `app/` count. The same name in `public/` stops the app. |
| `public/` | Other static files, served at the site root. Create the folder when you need it. |

## Commands

```bash
npm run dev                 # dotnet watch + Vite HMR on http://localhost:5080; rewrites generated/netjes.ts on start
npm test                    # Vitest
npm run typecheck           # strict TypeScript; in the configs netjes new writes, the app's code without Node's types
dotnet build                # C#, warnings are errors
<!--netjes:if tests-->
dotnet test tests/__NAME__.Tests   # the C# tests; a plain dotnet test here finds only the app's project and runs none
<!--netjes:end-->
<!--netjes:if e2e-->
npm run test:e2e            # Playwright (run npx playwright install chromium once first)
<!--netjes:end-->
npx netjes generate         # rewrite generated/netjes.ts after changing a C# type (--check: fail when stale)
npm run routes              # the route table as ASP.NET Core sees it, with route warnings
npx netjes build            # types, then the client and server bundles
dotnet publish -c Release   # runs the build and ships dist/
```

## Adding a page with data

1. Write the C# loader in `Features/<Feature>/`: a record for the props, and `app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) => ...)` returning `Page.Props(new PostProps(...))`, `Page.NotFound()` or `Page.Redirect(url)`. Route parameters bind by name, as in any minimal API.
2. Call its `Map...` method from `Program.cs`, before `app.MapPages()`.
3. Run `npx netjes generate` (or restart `npm run dev`).
4. Write `app/blog/[slug]/page.tsx`: `export default definePage(pages['/blog/[slug]'], function Post({ post }) { ... })`.
5. Test the loader in C# (in `tests/__NAME__.Tests`, where the app has it) and the component with Vitest and `createTestApp` from `netjes/testing`; run the checks below.

A page without a loader is a plain default export and gets empty props. Forms call server actions: `app.MapAction("posts.like", ...)` in C#, `useAction(serverActions['posts.like'])` and `<Form action={formAction}>` in React. They work without JavaScript too.

## Rules

- C# decides: data access, validation, authorization (`.RequireAuthorization()` on a loader, a layout loader or `MapPages()`; `Page.Forbidden()`), redirects and caching. React renders what the loader sends. Hiding a button is not access control.
- Never edit `generated/netjes.ts`. Change the C# type, regenerate, and commit the file with the change. CI runs `npx netjes generate --check`.
- zod at every boundary: `definePage` and `defineLayout` with the generated schemas (extended, as in `pages['/x'].extend({ link: Href })`, only where no C# type fits), `useSearchParams(schema)` and `useParams(schema)` for the URL, `useHistoryState(name, initial, schema)` for what a history entry holds, `api['GET /api/...'].response.parse(...)` for JSON you fetch from `useHref(endpointUrl('GET /api/...', params))`, `usePublicConfig(schema)` for public config, and `Href` (or `isHref`) from the generated file for URLs that come from data, such as a CMS. Use no `any` and no casts of server data.
- A link that C# sends to one of the app's pages is a `Href` in the C# record (`new Href("/about")`): it is generated as the `Href` schema, checked against the pages when the props are parsed, and goes to `<Link href>` as it is. C# checks only its shape. A root-relative `Href` that no page serves fails the whole page, so a link to an endpoint or a file stays a `string`.
- Server state goes through TanStack Query (`useQuery`), not `useEffect` and `fetch`. Seed it from the loader with `.WithQuery(key, data)` so it is server-rendered. Actions update it with `.Invalidate(key)` or `.WithQuery(key, data)`.
- Internal links are `<Link href={route('/blog/[slug]', { slug })}>`; a typo in an href is a type error. `route(pattern, params, search, { hash })` builds the query from `search` and the `#fragment` from `hash`, the id of an element on the page. Pass `undefined` as `search` for a link with a fragment and no query.
- A form with changes that are not saved holds navigations with `useNavigationGuard({ when: changed, onAttempt })` and asks before the reader leaves: links, forms that navigate, the router's calls and the browser's Back and Forward wait for `attempt.proceed()` or `attempt.stay()`, and a reload or closing the tab gets the browser's own question. The page draws the question; `proceed()` always works. A redirect that answers a post, a server action or `router.refresh()`, such as to the sign-in page after the session expired, is not held: keep a draft in `sessionStorage` where the changes must outlast it.
- A navigation or `router.refresh()` that gets no answer while the browser is online, or a server error (5xx) that is no page, keeps the page on screen and sets `useNavigation().error` (`kind`, `status`, `location`); offline, an answer below 500 that is no page, and a redirect `fetch` cannot follow still load the URL as a document. Nothing shows it until the app does: show it in the app's shell (`app/layout.tsx`), with Try again (`router.refresh()`) for `kind: 'refresh'`, and leave `kind: 'submit'` to the form. `refresh()` never rejects, so read its failure there.
- After a client navigation to another page, the router starts the focus over at the top of the document, as a page load does, and announces the page to screen readers by its title. Keep the "Skip to content" link the first thing in `app/layout.tsx` that takes the focus, with the content in `<main id="content">`, and give each page a title of its own (`metadata`, or `PageMetadata` from C#): the router says nothing for a page whose title is the previous page's.
- Action inputs are records with `init` properties: `public sealed record NoteInput { [Required] public string? Text { get; init; } public bool Pinned { get; init; } }`. A field the post leaves out, such as an unchecked checkbox, keeps its default; form binding refuses (400) a post that lacks one of a positional record's constructor fields. DataAnnotations on them (`[Required]`, `[StringLength]`) are checked before the action runs and come back as field errors, with no setup, also for a post that has none of the input's fields. Return `ServerAction.Invalid(field, message)` for other errors the user can fix.
- Use `.CachePage(...)` only for pages that are the same for every visitor: their loaders and shared props must not depend on cookies or other per-visitor state. In the Development environment pages are never output-cached (each request renders them), so check caching on `npx netjes build && npx netjes start`, or in a `WebApplicationFactory` test in the `Testing` environment with `Netjes:Mode` set to `Development`, as the `AppFactory.cs` that `netjes new` writes runs. Each query string as sent is an entry of its own: name the keys a cached page reads with `.CacheQueryKeys("page")`, or `.CacheQueryKeys()` for none, so other query strings render without being stored. To tag a cached response with the records its loader read, chain `.WithCacheTags(...)` on `Page.Props(...)` or inject `IPageCacheTags` and evict after the change commits (`.claude/skills/netjes/references/caching-and-streaming.md`).
- To redirect old or moved URLs (301, 302, 308) or return 410 Gone, register `app.MapNotFoundHandler(...)`. It runs only when nothing serves the URL: after routing falls through or a page loader returns `Page.NotFound()`. It never intercepts a working page, static file or authorization denial, refuses redirect loops and stays out of caches by default (`.claude/skills/netjes/references/routing.md`).
- In the TypeScript configs `netjes new` writes, `tsconfig.app.json` checks the app's code without Node's types, so a component or page that reads `process` or imports `node:*` fails `npm run typecheck`. Put code that runs only in Node in `scripts/`, which `tsconfig.node.json` checks with Node's types. Do not add `node` to the `types` of `tsconfig.app.json`.
- `<Image aspect="16/9">` uses the optimizer for the cut when the ratio is configured in `Netjes:Images:Aspects` and the processor supports it. Register only public files with `AddNetjesImageSource`, and open their exact revisions. Resize private raster files with `IImageTransformer` after authorization in an app endpoint that is not output-cached.
- The viewport is `export const viewport: Viewport = { ... }` in a layout or page (`themeColor`, `viewportFit`, `colorScheme` and the rest); never render a `<meta name="viewport">`: it would be a second one. For public share images, put `opengraph-image.png` or `twitter-image.jpg` beside a route, with optional `.alt.txt`. Write metadata URLs (`alternates.canonical`, `openGraph.images`) relative and set `Netjes:SiteUrl` in configuration: they resolve against it, under the base path. For a generated card, use `opengraph-image.tsx`, `ImageResponse` from `netjes/og` and an optional `MapMetadataImageLoader`. Install the optional peers only for generated cards. A generated image is available only where its owning page wins routing.
- An `error.tsx` renders `error.message` only when `!error.withheld`, and shows `error.status ?? 500` if it shows a status.
- `Netjes:PublicConfig` is sent to the browser: never put secrets there. Once any component calls `endpointUrl`, the route of each endpoint with an `endpointUrl` key is sent too, including one mapped only in Development. Keep secrets out of routes and authorize on the endpoint ([security](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/security.md#errors-and-configuration)).
- Page packages (pages, layouts, loaders and actions from an npm and NuGet package pair) are mounted, never copied into `app/`: the package's extension in `Program.cs` before `app.MapPages()`, at a prefix in folder syntax (`app.MapHelpCenter("/help")`, `"/(marketing)/help"`), and the npm name in `netjes({ packages })` in `vite.config.ts`. Install both halves at one version. Its files merge into `app/` folder by folder, so an app page in its folder renders inside its layouts. An app page of the same shape as one of its pages stops the app: replace the package's page with `.Override("/help/contact")` on the mount, reading the props from the package's generated file. Conventions on the mount cover only the package's pages; protect the app's own pages under the prefix as usual. For a package that draws its own shell, keep `app/layout.tsx` to providers and the skip link, and put the site's chrome in `app/(site)/layout.tsx`. Run `npx netjes generate` after updating a package ([page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md)).
- Pages that must open without a network opt in with `.AvailableOffline()` and a service worker built with `netjes({ serviceWorker: 'sw.ts' })` (`netjes/service-worker`). Stored pages can hold personal data: read the offline guide in the Netjes docs first. A manifest, icons and `viewport` make the app installable.
- If the app uses pnpm: `pnpm dev` runs on the host, and the image is built with `docker build .` (from the workspace root with `-f <app>/Dockerfile` for an app in a pnpm workspace).
- Write the failing test first, then the change.

## Before you finish

<!--netjes:if tests-->
```bash
npm test && npm run typecheck && dotnet build && dotnet test tests/__NAME__.Tests && npx netjes generate --check
```
<!--netjes:else-->
```bash
npm test && npm run typecheck && dotnet build && npx netjes generate --check
```

No C# test project was at `tests/__NAME__.Tests/` when this file was written. If the app has C# tests elsewhere, run them too; [testing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/testing.md#c-tests-of-loaders-and-actions) says how to add a project there. After adding one, run `npx netjes agents --force`, which writes this file again with it, and `CLAUDE.md` and `.claude/skills/netjes/` too; keep your own additions to them with `git diff`.
<!--netjes:end-->

Then `npm run routes` prints no warnings, and the page works in `npm run dev`, including forms with JavaScript turned off.
<!--netjes:if e2e-->

For a change to a page or a form, also run `npm run test:e2e`.
<!--netjes:end-->
