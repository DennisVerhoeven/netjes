# Roadmap

Work in progress, what comes next, what is planned without a date, and what Netjes leaves out by design. Items change as people report what they need. To ask for something or vote for an item, open a discussion or an issue on GitHub.

## Now

- **The releases after 0.0.7.** More 0.0.x releases of `netjes` on npm, and of `Netjes` and `Netjes.Images.SkiaSharp` on NuGet. They share one version with the documentation, `llms.txt` and the app template. They take up the items under Next, including two that 0.0.3 left open:
  - A route warning for a loader that binds a query key its page's `CacheQueryKeys` leaves out.
  - Exported files written to match `TrailingSlash`, with a `TrailingSlash.Always`.

  Earlier releases brought:
  - 0.0.4: [page packages](guides/page-packages.md), shown by the [help center example](../examples/HelpCenter/README.md).
  - 0.0.5: a state per history entry (`useHistoryState`), a navigation guard that holds Back and Forward too (`useNavigationGuard`), failed navigations reported through `useNavigation().error`, `<html lang>` from loaders, a sign-in redirect that client navigations follow, a form shown again after a rate limit, and test helpers for page packages.

  The [changelog](../CHANGELOG.md) lists what each release changed.
- **What 0.0.6 brought.**
  - [Redirects from paths without a locale](guides/routing.md#the-locale-redirect), the [default locale without a prefix](guides/routing.md#the-default-locale-without-a-prefix), and generated `hreflang` alternates that the sitemap and export follow.
  - [Offline pages](guides/offline.md) from `.AvailableOffline()` and a service worker.
  - Root [metadata files](guides/metadata.md#icons-and-the-manifest), `export const viewport`, `SiteUrl` and [an installable app](guides/metadata.md#an-installable-app).
  - pnpm workspaces, and `netjes new` for pnpm.
  - Unbuffered [streamed responses](guides/deployment.md#streamed-responses-through-proxies).
- **What 0.0.7 brought.**
  - [Redirects and 410 responses for missing addresses](guides/routing.md#redirects-for-missing-addresses) (`MapNotFoundHandler`). They run only after routing and page loaders.
  - [Tags added by loaders at render time](guides/caching.md#tags-from-loaders) (`IPageCacheTags` and `WithCacheTags`), with eviction-overlap protection.
  - [Public image sources](guides/images.md#public-images-from-an-apps-file-store) (`AddNetjesImageSource`), [aspect cuts](guides/images.md#cutting-to-an-aspect) around a source's crop and focal point, and [private raster resizing](guides/images.md#private-images) (`IImageTransformer`).
  - [Static](guides/metadata.md#social-image-files) and [generated](guides/metadata.md#generated-social-images) social images beside routes (`opengraph-image`, `twitter-image`), with optional C# loaders and cache tags.
  - The .NET 10.0.16 runtime and SDK 10.0.405 update.

- **Page packages at two prefixes.** An app can put [some of a package's pages at a second prefix](guides/page-packages.md#some-of-the-pages-at-a-second-prefix), and keep one package with one set of links.
- **Instant loading.** [Loading components](guides/routing.md#while-a-page-loads) appear during client navigation. Pages can opt in to sending layout data before the page.

## Next

- **Apps without Node in production.** An option to render every page in the browser, so an app runs on .NET alone. It uses the client-rendered document Netjes already serves while no Node process is ready.
  - Kept: loaders, actions, typed props and client navigation.
  - Lost: HTML for crawlers and link previews, the metadata in that HTML, forms that work before the JavaScript loads, and caching of documents. A client-rendered document goes out `no-store`. Data payloads can still be cached.
  - It revisits [ADR 0001](decisions/0001-react-renders-in-node-sidecars.md), which chose server rendering, so it starts with a new decision record.
- **Caching depth.**
  - Stale-while-revalidate for cached pages, and cache profiles.
  - Revalidation by route pattern or layout.
  - A route warning for a loader that binds a query key its page's `CacheQueryKeys` leaves out.
  - A cached shell, filled in for an anonymous visitor, for pages with a part that differs per visitor.
- **Metadata and images.** Richer sitemaps and `robots.txt`. More of `<Image>`: `fill`, blur placeholders and static imports.
- **Client navigation in static exports.** Each page's payload written next to its HTML, so exported sites navigate without full page loads. Also files written to match `TrailingSlash` (and a `TrailingSlash.Always`), and images resized at export time.
- **Bundle size.** Smaller first-load JavaScript.
  - Generated schemas split per route and free of side effects, so bundlers drop what a page does not use.
  - `dynamic()` chunks preloaded from the build manifest.
- **Error handling.** An id for each server error, logged with the exception and shown to the user. A way to retry the failed segment from `error.tsx`. A global error boundary in the browser.
- **Internationalisation.** Domains per locale, as an option.
- **Operations.** An asset prefix for serving the client build from a CDN, a deployment id, and letting renders in progress finish when a Node process is stopped.

## Later

- Partial prerendering: a cached HTML shell, resumed by React with the parts that differ per request.
- valibot as an alternative to zod in the generated file.
- Endpoints with route values in the export: an overload of `.IncludeInExport()` that lists them, as `.StaticParams(...)` does for pages.
- Navigations that keep what an unmatched parallel-route slot showed, as Next.js does after a soft navigation.
- Back and Forward that return the focus to the element that had it when the user left the entry, found again in the page that renders anew. See [ADR 0033](decisions/0033-client-navigations-announce-the-page-and-start-the-focus-over.md).
- A `__Host-` antiforgery cookie by default. It is opt-in today, for apps served only over HTTPS. As a default it would break plain-HTTP development and `UsePathBase`.
- AVIF output for `<Image>`, from a second image processor.
- Typegen edge cases:
  - Item nullability for collection subclasses (`class Tags : List<string?>`).
  - `UnknownDerivedTypeHandling.FallBackToBaseType` in discriminated unions.
  - Read semantics for JSON endpoint request schemas, as server action inputs have them: defaulted properties optional, computed ones left out.
- Agent files that follow the installed version. `netjes new` and `netjes agents` copy the `netjes` skill and `AGENTS.md` into an app, with links to the docs on `main`. Those docs can describe a newer version than the app has. Linking the installed version's tag needs a way to update the copies when the app upgrades Netjes. Today that is a step by hand: see [Coding agents](guides/coding-agents.md#after-upgrading-netjes).

## Not planned

Netjes leaves these out by design. Taking one up needs a new decision record that supersedes the one named.

- React Server Components. C# loaders do the job: data comes from C# as props, and every component ships to the browser. See [ADR 0010](decisions/0010-app-router-with-csharp-layout-loaders.md).
- The pages router and its hooks for code moving from `pages/`: `useRouter().query`, `asPath`, router events and shallow routing. See [ADR 0010](decisions/0010-app-router-with-csharp-layout-loaders.md).
- Serverless and edge hosts. Pages render in long-lived Node processes next to the .NET app. See [ADR 0001](decisions/0001-react-renders-in-node-sidecars.md).
