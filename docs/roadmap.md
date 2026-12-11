# Roadmap

The work in progress, what comes next, what is planned without a date, and what is left out by design. Nothing here is a promise: plans change as people use Netjes and report what they need. To ask for something, or to say that an item matters to you, open a discussion or an issue on GitHub.

## Now

- **The releases after 0.0.6.** More 0.0.x releases of the packages `netjes` on npm and `Netjes` and `Netjes.Images.SkiaSharp` on NuGet, released together under one version, with the documentation, `llms.txt` and the app template. They take up the items under Next, among them what 0.0.3 left open: a route warning for a loader that binds a query key its page's `CacheQueryKeys` leaves out, and exported files written to match `TrailingSlash`, with a `TrailingSlash.Always`. 0.0.4 brought [page packages](guides/page-packages.md), which the [help center example](../examples/HelpCenter/README.md) shows. 0.0.5 brought a state per history entry (`useHistoryState`), a navigation guard that holds Back and Forward too (`useNavigationGuard`), failed navigations reported through `useNavigation().error`, `<html lang>` from loaders, a sign-in redirect that client navigations follow, a form shown again after a rate limit, and test helpers for page packages. What each release changed is in the [changelog](../CHANGELOG.md).
- **What 0.0.6 brought.** [Redirects from paths without a locale](guides/routing.md#the-locale-redirect), the [default locale without a prefix](guides/routing.md#the-default-locale-without-a-prefix) and generated `hreflang` alternates that the sitemap and export follow; [offline pages](guides/offline.md) from `.AvailableOffline()` and a service worker; root [metadata files](guides/metadata.md#icons-and-the-manifest), `export const viewport`, `SiteUrl` and [an installable app](guides/metadata.md#an-installable-app); pnpm workspaces and `netjes new` for pnpm; and unbuffered [streamed responses](guides/deployment.md#streamed-responses-through-proxies).
- **What 0.0.7 brings.** [Redirects and 410 responses for missing addresses](guides/routing.md#redirects-for-missing-addresses) (`MapNotFoundHandler`), run only after routing and page loaders; [tags added by loaders at render time](guides/caching.md#tags-from-loaders) (`IPageCacheTags` and `WithCacheTags`) with eviction-overlap protection; [public image sources](guides/images.md#public-images-from-an-apps-file-store) (`AddNetjesImageSource`), [aspect cuts](guides/images.md#cutting-to-an-aspect) around a source's crop and focal point, and [private raster resizing](guides/images.md#private-images) (`IImageTransformer`); [static](guides/metadata.md#social-image-files) and [generated](guides/metadata.md#generated-social-images) social images beside routes (`opengraph-image`, `twitter-image`) with optional C# loaders and cache tags; and the .NET 10.0.16 runtime and SDK 10.0.405 update.

## Next

- **Apps without Node in production.** An option to render every page in the browser, from the client-rendered document Netjes already serves while no Node process is ready, so an app runs on .NET alone. Loaders, actions, typed props and client navigation keep working. What goes is what server rendering gives: HTML for crawlers and link previews, the metadata in that HTML, forms that work before the JavaScript loads, and caching of documents (a client-rendered document goes out `no-store`; data payloads can still be cached). It revisits [ADR 0001](decisions/0001-react-renders-in-node-sidecars.md), which chose server rendering, so it starts with a new decision record.
- **Instant loading.** On a client navigation, show the target's `loading.tsx` at once inside the layouts it shares with the current page, then stream in the layout loaders' props and the page as they are ready, instead of waiting for the whole payload.
- **Caching depth.** Stale-while-revalidate for cached pages, cache profiles, revalidation by route pattern or layout, a route warning for a loader that binds a query key its page's `CacheQueryKeys` leaves out, and a cached shell that is filled for an anonymous visitor, for pages with a part that differs per visitor.
- **Metadata and images.** Richer sitemaps and `robots.txt`, and more of `<Image>`: `fill`, blur placeholders and static imports.
- **Client navigation in static exports.** Write each page's payload next to its HTML, so exported sites navigate without full page loads, files written to match `TrailingSlash` (and a `TrailingSlash.Always`), and images resized at export time.
- **Bundle size.** Smaller first-load JavaScript: generated schemas split per route and free of side effects, so bundlers can drop what a page does not use, and `dynamic()` chunks preloaded from the build manifest.
- **Error handling.** An id for each server error, logged with the exception and shown to the user, a way to retry the failed segment from `error.tsx`, and a global error boundary in the browser.
- **Internationalisation.** Optional domains per locale.
- **Operations.** An asset prefix for serving the client build from a CDN, a deployment id, and letting renders in progress finish when a Node process is stopped.

## Later

- Partial prerendering: a cached HTML shell, resumed by React with the parts that differ per request.
- valibot as an alternative to zod in the generated file.
- Endpoints with route values in the export: an overload of `.IncludeInExport()` that lists them, as `.StaticParams(...)` does for pages.
- Navigations that keep what an unmatched parallel-route slot showed, as Next.js does after a soft navigation.
- Back and Forward that give the focus back to the element that had it when the user left the entry, found again in the page that renders anew ([ADR 0033](decisions/0033-client-navigations-announce-the-page-and-start-the-focus-over.md)).
- A `__Host-` antiforgery cookie by default. It is an opt-in today for apps served only over HTTPS: as a default it would break plain-HTTP development and `UsePathBase`.
- AVIF output for `<Image>`, from a second image processor.
- Typegen edge cases: item nullability for collection subclasses (`class Tags : List<string?>`), `UnknownDerivedTypeHandling.FallBackToBaseType` in discriminated unions, and read semantics (defaulted properties optional, computed ones left out) for JSON endpoint request schemas, as server action inputs have.
- Agent files that follow the installed version. `netjes new` and `netjes agents` copy the `netjes` skill and `AGENTS.md` into an app with links to the docs on `main`, which can describe a newer version than the app has. Linking the installed version's tag instead needs a way to bring those copies up to date when the app upgrades Netjes; today that is a step by hand ([Coding agents](guides/coding-agents.md#after-upgrading-netjes)).

## Not planned

Netjes leaves these out by design. Taking one up would need a new decision record that supersedes the one named.

- React Server Components. C# loaders do their job: data comes from C# as props, and every component ships to the browser ([ADR 0010](decisions/0010-app-router-with-csharp-layout-loaders.md)).
- The pages router, and its hooks for code moving from `pages/`: `useRouter().query`, `asPath`, router events and shallow routing ([ADR 0010](decisions/0010-app-router-with-csharp-layout-loaders.md)).
- Serverless and edge hosts. Pages render in long-lived Node processes next to the .NET app ([ADR 0001](decisions/0001-react-renders-in-node-sidecars.md)).

