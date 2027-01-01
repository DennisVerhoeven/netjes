# Netjes documentation

The same pages are on [netjes.io/docs](https://netjes.io/docs). Below is every documentation page, with a line on what it covers. New to Netjes? Start with [Getting started](getting-started.md). Each guide covers one topic. The reference pages list every API and option. The architecture page and the design decisions are for people who change Netjes itself.

## Start here

- [Getting started](getting-started.md): a tutorial from `npx netjes new` to an app running in Docker, with a page, a C# loader, a server action, tests and debugging from an IDE.
- [Coming from Next.js](coming-from-nextjs.md): each App Router concept next to its Netjes counterpart, and where the two differ.

## Guides

Four groups follow how an app is made: build, render, publish, run.

### Build

- [Existing apps](guides/existing-apps.md): keep the app’s endpoints, cookie sign-in and tests.
- [Routing](guides/routing.md): the `app/` file conventions, dynamic and catch-all segments, one URL per page, parallel and intercepting routes, base paths, endpoints next to pages and route warnings. Also redirects and 410 responses for missing addresses (`MapNotFoundHandler`), the client router and its hooks, and focus and announcements after a navigation. Locales cover the redirect to the visitor's locale, the default locale without a prefix and `hreflang` alternates.
- [Data loading](guides/data-loading.md): page and layout loaders, shared props, public configuration, generated types and schemas, typed URLs for the app's endpoints, and TanStack Query seeded from C#.
- [Actions and forms](guides/actions-and-forms.md): server actions, validation, `<Form>` and page actions, forms without JavaScript, antiforgery, revalidation, signing in and out, uploads and downloads.
- [Page packages](guides/page-packages.md): mounting a package's pages, loaders and actions at a prefix, and how its folders merge with the app's. Also putting some of its pages at a second prefix, replacing one of its pages, protecting it, its 404 and writing your own.

### Render

- [Rendering and streaming](guides/rendering-and-streaming.md): the Node processes that render pages, streamed documents, `loading.tsx` and `Page.Defer`, crawlers, the client-rendered fallback, `dynamic()` and error pages.
- [Caching](guides/caching.md): the default `Cache-Control`, output-cached pages and why none is cached in the Development environment, what keys an entry, and the query keys a page reads. Also endpoints that are not pages, revalidation, draft mode and CDNs. Loaders add tags at render time with `IPageCacheTags` and `WithCacheTags`.
- [Offline pages](guides/offline.md): the pages a service worker keeps for a visitor, from `netjes/service-worker`. It covers what the server marks, one cache per visitor and when pages are dropped. Also keeping pages ahead, clearing them after a sign-out, the fallback page and the rules for a worker of your own.
- [Images](guides/images.md): `<Image>`, the image endpoint and its limits, and public files from an app's file store (`AddNetjesImageSource`). Also aspect cuts around a crop and focal point, private raster resizing (`IImageTransformer`) and image processing with SkiaSharp.

### Publish

- [Metadata](guides/metadata.md): titles and head tags from page files and from C#, and static and generated social images beside routes (`opengraph-image`, `twitter-image`). Also icon and manifest files, the viewport, the metadata base, an installable app, the sitemap, `robots.txt` and `<Script>`.
- [Static export](guides/static-export.md): `netjes export`, static parameters, what cannot be exported, the sitemap, `robots.txt`, other endpoints as files with `.IncludeInExport()`, and Content-Security-Policy for exported pages.
- [Redirects, rewrites and headers](guides/redirects-rewrites-headers.md): what Next.js configures in `next.config.js`, done in ASP.NET Core.

### Run

- [Security](guides/security.md): the default headers, Content-Security-Policy in production and in Development with the warnings Netjes logs, zod without compiled parsers in the browser, antiforgery and origin checks, body limits, redirects and the other defaults.
- [Testing](guides/testing.md): component and page tests with Vitest and `netjes/testing`, a page's whole document with `renderDocument`, C# tests of loaders and actions, Playwright, waiting for hydration and the checks for CI. It includes failing queries, fake timers and the test project a new app has.
- [Deployment](guides/deployment.md): publishing, Docker, configuration, several instances behind a load balancer, health checks, telemetry, and proxies with streamed responses.
- [Upgrading](guides/upgrading.md): change both packages, keep sign-in and go back.
- [Coding agents](guides/coding-agents.md): `llms.txt`, the `AGENTS.md` and skill that new apps get, and `netjes agents` for existing ones.

## Reference

- [React API](reference/react-api.md): every export of the `netjes` npm package: components, hooks, functions, `netjes/testing`, `netjes/vitals` and `netjes/zod`.
- [C# API](reference/csharp-api.md): every public type and extension method of the `Netjes` and `Netjes.Images.SkiaSharp` packages.
- [Options](reference/options.md): every `NetjesOptions` property and `Netjes:*` configuration key, with its type, default and effect.
- [Error handling](error-handling.md): what answers a missing address, what runs before the `MapNotFoundHandler` handler, how client navigations follow its redirect and when a cache keeps its answer.
- [The netjes command](reference/cli.md): every command, option, exit code and environment variable of the CLI.
- [Vite plugin](reference/vite-plugin.md): the options of `netjes()`, what it adds to the Vite config and the dev server, and how an app's TypeScript checks against the package's declarations.

## How Netjes works

- [Architecture](architecture.md): how a request, a client navigation and a server action flow through .NET, the Node processes and the browser, and where the code lives.
- [Benchmarks](benchmarks.md): how Netjes is benchmarked, and the results.

### Design decisions

Each record states the decision, the alternatives and the consequences. [The decisions index](decisions/README.md) has a line on each.

- [0001 – React renders in a pool of Node sidecars](decisions/0001-react-renders-in-node-sidecars.md)
- [0002 – The server owns routing](decisions/0002-server-owns-routing.md)
- [0003 – React renders the whole document](decisions/0003-react-renders-the-whole-document.md)
- [0004 – Vite for the dev server and builds](decisions/0004-vite-for-dev-server-and-builds.md)
- [0005 – A small default stack](decisions/0005-a-small-default-stack.md)
- [0006 – Types and zod schemas generated from the C# contracts](decisions/0006-types-and-zod-from-csharp-contracts.md)
- [0007 – A Node CLI in the npm package, which asks the app itself](decisions/0007-a-node-cli-that-asks-the-app.md)
- [0008 – Image processing is pluggable, SkiaSharp optional](decisions/0008-pluggable-image-processing.md)
- [0009 – Public configuration is sent at runtime](decisions/0009-public-config-at-runtime.md)
- [0010 – The App Router's conventions, with C# layout loaders instead of server components](decisions/0010-app-router-with-csharp-layout-loaders.md)
- [0011 – Server actions are C# endpoints with typed references](decisions/0011-server-actions-as-csharp-endpoints.md)
- [0012 – Streamed documents, deferred values, and ready boundaries in place](decisions/0012-streamed-documents-and-deferred-values.md)
- [0013 – A client-rendered fallback when no sidecar is ready](decisions/0013-client-rendered-fallback.md)
- [0014 – Signing in or out clears what Back shows](decisions/0014-signing-in-or-out-clears-what-back-shows.md)
- [0015 – Route warnings name what is likely wrong, not everything that could be](decisions/0015-route-warnings-name-what-is-likely-wrong.md)
- [0016 – Page cache rules under any output caching](decisions/0016-page-cache-rules-under-any-output-caching.md)
- [0017 – A form input without any of its fields is empty, not null](decisions/0017-a-form-input-without-fields-is-empty-not-null.md)
- [0018 – A startup failure that says what to do ends the app in one line](decisions/0018-startup-failures-end-in-one-line.md)
- [0019 – A forced no-store removes the headers CDNs read first](decisions/0019-forced-no-store-removes-cdn-cache-headers.md)
- [0020 – Page actions check their inputs like server actions](decisions/0020-page-actions-check-their-inputs-like-server-actions.md)
- [0021 – Signing in or out reaches the app's other tabs](decisions/0021-signing-in-or-out-reaches-the-other-tabs.md)
- [0022 – The client entry hydrates once the shell is parsed](decisions/0022-hydrate-once-the-shell-is-parsed.md)
- [0023 – Pages are not output-cached in Development](decisions/0023-pages-are-not-output-cached-in-development.md)
- [0024 – Link marks the current page by its path and the query parameters it names](decisions/0024-link-marks-the-current-page-by-path-and-query.md)
- [0025 – A mark on `<html>` says the client router runs](decisions/0025-a-mark-on-html-says-the-client-router-runs.md)
- [0026 – Netjes's own `<html>` and `<body>` skip React's attribute check](decisions/0026-netjes-html-and-body-skip-reacts-attribute-check.md)
- [0027 – Testing Library advances Vitest's fake timers through a jest global that exists only while they are on](decisions/0027-testing-library-advances-vitest-fake-timers.md)
- [0028 – The test harness starts from the app's query defaults and keeps its retries, without the waits](decisions/0028-test-harness-starts-from-the-apps-query-defaults.md)
- [0029 – An endpoint that ties with a page is a route warning](decisions/0029-an-endpoint-that-ties-with-a-page-is-a-route-warning.md)
- [0030 – Security headers beyond documents](decisions/0030-security-headers-beyond-documents.md)
- [0031 – A sidecar that stops answering is restarted like one that crashed](decisions/0031-a-sidecar-that-stops-answering-is-restarted.md)
- [0032 – The release links the package READMEs to its tag](decisions/0032-release-links-package-readmes-to-its-tag.md)
- [0033 – Client navigations announce the page and start the focus over](decisions/0033-client-navigations-announce-the-page-and-start-the-focus-over.md)
- [0034 – Navigation promises resolve when React has the page](decisions/0034-navigation-promises-resolve-when-react-has-the-page.md)
- [0035 – Development styles are inlined from the client environment's build](decisions/0035-development-styles-are-inlined-from-the-client-build.md)
- [0036 – zod runs without compiled parsers in the browser](decisions/0036-zod-runs-without-compiled-parsers-in-the-browser.md)
- [0037 – Netjes keeps an app's Content-Security-Policy as written in Development, and warns](decisions/0037-csp-kept-as-written-in-development-with-warnings.md)
- [0038 – `netjes/testing` renders a page's document from its props](decisions/0038-netjes-testing-renders-a-pages-document.md)
- [0039 – A page URL has one spelling](decisions/0039-a-page-url-has-one-spelling.md)
- [0040 – Links from C# are a Href type](decisions/0040-links-from-csharp-are-a-href-type.md)
- [0041 – The export warns about loaders that read the query string](decisions/0041-the-export-warns-about-loaders-that-read-the-query-string.md)
- [0042 – The app's image runs an init as PID 1, so a crash ends the container](decisions/0042-the-apps-image-runs-an-init-as-pid-1.md)
- [0043 – Netjes marks the errors whose message it withheld](decisions/0043-netjes-marks-the-errors-whose-message-it-withheld.md)
- [0044 – `beforeInteractive` scripts run before the page's code](decisions/0044-before-interactive-scripts-run-before-the-pages-code.md)
- [0045 – Typed URLs for the app's endpoints](decisions/0045-typed-urls-for-the-apps-endpoints.md)
- [0046 – The export writes the GET endpoints marked IncludeInExport](decisions/0046-the-export-writes-the-get-endpoints-marked-includeinexport.md)
- [0047 – Cached pages name the query keys they read](decisions/0047-cached-pages-name-the-query-keys-they-read.md)
- [0048 – A new app has a C# test project and a Playwright suite, both outside the app's build](decisions/0048-a-new-app-has-a-csharp-test-project-and-a-playwright-suite.md)
- [0049 – Page packages are mounted into the route table](decisions/0049-page-packages-are-mounted-into-the-route-table.md)
- [0050 – A page package ships sources that the app builds](decisions/0050-a-page-package-ships-sources-that-the-app-builds.md)
- [0051 – A page package has a generated file of its own, and its links carry its mount](decisions/0051-a-page-package-has-a-generated-file-of-its-own.md)
- [0052 – A page package whose versions do not fit stops the app](decisions/0052-a-page-package-whose-versions-do-not-fit-stops-the-app.md)
- [0053 – An unknown URL stays a 404 and runs only the layout loaders the visitor may see](decisions/0053-an-unknown-url-stays-a-404-and-runs-only-the-layout-loaders-the-visitor-may-see.md)
- [0054 – Layout loaders around 404 and error pages are judged as the middleware judges their pages](decisions/0054-layout-loaders-around-404-and-error-pages-are-judged-as-the-middleware-judges-their-pages.md)
- [0055 – A development app lets go of the Vite port as soon as it begins to stop](decisions/0055-a-development-app-lets-go-of-the-vite-port-as-soon-as-it-begins-to-stop.md)
- [0056 – The template's development stack publishes Vite on the same port inside and out](decisions/0056-the-templates-development-stack-publishes-vite-on-the-same-port-inside-and-out.md)
- [0057 – The CLI takes a build configuration, and the test harness covers a package's tests and a page action's failure](decisions/0057-tooling-for-packages-tests-and-ci-commands.md)
- [0058 – A package makes its own mount in its tests, and renders its pages through it](decisions/0058-a-package-tests-its-own-mount-and-renders-its-pages-by-it.md)
- [0059 – A not-found's layout loaders run for the user their policies sign in](decisions/0059-a-not-founds-layout-loaders-run-for-the-user-their-policies-sign-in.md)
- [0060 – The not-found below a mount takes conventions of its own](decisions/0060-the-not-found-below-a-mount-takes-conventions-of-its-own.md)
- [0061 – Typegen names a type by attribute, reads a form as a record and keeps an export in the app's file](decisions/0061-typegen-names-a-type-by-attribute-reads-a-form-as-a-record-and-keeps-an-export-in-the-apps-file.md)
- [0062 – `endpointUrl()` has a key for a POST endpoint that reads a form](decisions/0062-endpointurl-has-a-key-for-a-post-endpoint-that-reads-a-form.md)
- [0063 – A sign-in redirect and a rate limit answer as Netjes's pages do](decisions/0063-a-sign-in-redirect-and-a-rate-limit-answer-as-netjes-pages-do.md)
- [0064 – A title from C# can be absolute](decisions/0064-a-title-from-c-sharp-can-be-absolute.md)
- [0065 – Telemetry names the route template and traces server actions and layout loaders](decisions/0065-telemetry-names-the-route-template-and-traces-server-actions-and-layout-loaders.md)
- [0066 – Cookies the app names change without reloading every tab](decisions/0066-cookies-the-app-names-change-without-reloading-every-tab.md)
- [0067 – A link can compare the whole query to mark the current page](decisions/0067-a-link-can-compare-the-whole-query-to-mark-the-current-page.md)
- [0068 – A loader sets the document's lang](decisions/0068-a-loader-sets-the-documents-lang.md)
- [0069 – A page keeps values with its history entry, and hears when Back shows it from memory](decisions/0069-a-page-keeps-values-with-its-history-entry-and-hears-when-back-shows-it-from-memory.md)
- [0070 – A page can hold a navigation and ask, Back and Forward included](decisions/0070-a-page-can-hold-a-navigation-and-ask-back-and-forward-included.md)
- [0071 – A navigation that fails keeps the page, and a redirect to no page loads a document](decisions/0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md)
- [0072 – Metadata files live at the app root, are served at the site root and are linked by the server](decisions/0072-metadata-files-are-served-and-linked-by-the-server.md)
- [0073 – SiteUrl is the metadata base, and every document has one viewport tag](decisions/0073-siteurl-is-the-metadata-base-and-every-document-has-one-viewport-tag.md)
- [0074 – Paths without a locale redirect to the visitor's locale, and the default locale can go without a prefix](decisions/0074-paths-without-a-locale-redirect-to-the-visitors-locale-and-the-default-locale-can-go-without-a-prefix.md)
- [0075 – Pages opt in to offline storage, and the server marks what may be stored and whose it is](decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md)
- [0076 – Build service workers as a classic script](decisions/0076-build-service-workers-as-a-classic-script.md)
- [0077 – The app supplies Vite and Tailwind](decisions/0077-the-app-supplies-vite-and-tailwind.md)
- [0078 – Netjes new follows the package manager](decisions/0078-netjes-new-follows-the-package-manager.md)
- [0079 – Locale alternates, sitemaps and exports follow the prefix mode](decisions/0079-locale-alternates-sitemaps-and-exports-follow-the-prefix-mode.md)
- [0080 – Streamed responses tell proxies not to buffer them, and an event stream is never output-cached](decisions/0080-streamed-responses-tell-proxies-not-to-buffer-them-and-an-event-stream-is-never-output-cached.md)
- [0081 – Output-cache tags can be added during a render](decisions/0081-output-cache-tags-can-be-added-during-a-render.md)
- [0082 – Not-found handlers run only after routing and page loaders](decisions/0082-not-found-handlers-run-only-after-routing-and-page-loaders.md)
- [0083 – Image sources are public and private endpoints transform their own files](decisions/0083-image-sources-are-public-and-private-endpoints-transform-their-own-files.md)
- [0084 – Social images live on the route](decisions/0084-social-images-live-on-the-route.md)
- [0085 – Social image ownership follows routing](decisions/0085-social-image-ownership-follows-routing.md)
- [0086 – An app from before Netjes is checked from packages outside the solution](decisions/0086-an-app-from-before-netjes-is-checked-from-packages-outside-the-solution.md)
- [0087 – The browser guesses a loading state, the server still owns routing](decisions/0087-the-browser-guesses-a-loading-state.md)
- [0088 – A navigation's answer can come in parts](decisions/0088-a-navigations-answer-can-come-in-parts.md)
- [0089 – A page package can have some of its pages at a second prefix](decisions/0089-a-page-package-can-have-some-of-its-pages-at-a-second-prefix.md)

## The project

- [Roadmap](roadmap.md): what is in progress, what comes next and what is left out by design.
- [Changelog](../CHANGELOG.md): what each release contains.
- [Contributing](../CONTRIBUTING.md): how to propose and make a change.
- [Security policy](../SECURITY.md): how to report a vulnerability, and the security model.

## Examples and packages

- [Blog](../examples/Blog/README.md): a blog with a docs section, a guestbook, a JSON API, streaming, images and a static export.
- [TaskBoard](../examples/TaskBoard/README.md): a multi-tenant project tracker on Postgres, with authentication and a production Docker Compose stack.
- [HelpCenter](../examples/HelpCenter/README.md): a help center built as a page package. The Blog mounts it at `/help`; TaskBoard mounts it in its marketing group and replaces one of its pages.
- [netjes on npm](../packages/netjes/README.md), [Netjes on NuGet](../src/Netjes/README.md) and [Netjes.Images.SkiaSharp](../src/Netjes.Images.SkiaSharp/README.md): what each package holds and how to install it.
