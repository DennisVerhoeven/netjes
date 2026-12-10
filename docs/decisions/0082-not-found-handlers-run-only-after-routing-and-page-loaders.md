# 0082 – Not-found handlers run only after routing and page loaders

Status: accepted

## Context

When a page moves, an app wants to redirect its old URL only if nothing serves it now. Middleware ahead of routing can redirect a working page or file. A lookup inside each loader avoids that problem, but misses addresses for which routing found no page.

## Decision

- Register `MapNotFoundHandler` on the same builder as `UseNetjes`. It composes across app features without requiring a single options callback. Handlers receive the current `HttpContext`, including the requested path and query, and return a `NotFoundResponse` or `null`. The first valid answer wins.
- Run handlers for a `GET` or `HEAD` in the fallback endpoint after its conventions allow the request through. If no endpoint matched, require ASP.NET Core's terminal fallthrough signal before considering its empty 404. A matched page qualifies only if the loader itself returned `Page.NotFound()` and the result is still not-found after endpoint filters. The hook does not reinterpret authorization denials, an app endpoint's 404 or a layout loader's refusal. Static files, `/_netjes` and pipeline re-executions bypass it.
- Return 301, 302 or 308 to a document and the existing redirect payload to a client navigation, or return an empty 410 that status-code pages do not rewrite. Root-relative paths use an escaped base path and are not prefixed twice. An absolute HTTP(S) destination must be explicitly supplied by the app. A redirect back to the same address is refused and the next handler may answer. Check the redirect that removes the default locale and follow successive spelling redirects using the route of the page that returned not-found. Compare against the original escaped request target when available, and apply spelling rules only to literals and the trailing slash. A different case or escape in a route value can still name a different page.
- A hook answer is not stored unless the handler permits caching and the app's cache policy stores it. The default `no-store, private` covers browser and proxy caches as well as preventing ASP.NET Core output storage.
- If a handler stops on `RequestAborted`, end that request without storing its response or failing other requests waiting on the same cache key.

## Alternatives considered

- **A redirect middleware ahead of routing.** It cannot tell that a page or file now serves the old address.
- **A loader helper.** Every loader has to opt in and an unmatched address never reaches one.
- **Rewriting any 404 after rendering.** The boundary may have sent a body already. A 404 from an API or a refusal from authorization is not an invitation to redirect.

## Consequences

Apps can add old-address handling without changing page loaders or page packages. Apps without a handler keep the existing response. Passing preserves the usual not-found rendering and its authorization. Applications that manage redirect rules still decide which destinations to trust and how to detect cycles spanning multiple addresses.
