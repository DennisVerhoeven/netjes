# Error handling

Netjes renders the nearest [error or not-found boundary](guides/routing.md#error-not-found-forbidden-and-unauthorized-pages) for a page. To answer a missing address differently (a redirect for a moved page, a 410 for a retired one), register [`MapNotFoundHandler`](guides/routing.md#redirects-for-missing-addresses): it runs before the boundary.

## What counts as a missing address

- A `GET` or `HEAD` that reaches the Netjes fallback endpoint, or falls through the ASP.NET Core pipeline without an endpoint, including a retired URL that ends in a file extension. A file that still exists is served as usual.
- A page loader that returns `Page.NotFound()`. The handler runs when the result is still not-found after endpoint filters, before Netjes chooses a boundary. A filter that returns not-found instead of calling the loader, or in place of its props or redirect, does not run the handler.
- These never run the handler: an API's 404, a refusal from authorization (even one that looks like a 404), a layout loader stopping a page, a form post, an address under `/_netjes`, and status-code, exception or form re-executions. A [page package's not-found conventions](reference/csharp-api.md#pagepackagebuilder) still apply to its fallback before the handler runs.

If every handler passes, the response is unchanged: a missing page below a page package renders the package's not-found boundary.

Before it accepts a redirect, Netjes follows each same-origin hop of its own locale and spelling redirects (default-locale removal included) without running destination endpoints. It tries every supported locale and the default, with no cookie and no language header. A redirect passes if any checked chain leads back to the same path and query or reaches eight hops. A later handler can still answer.

- The check does not run authorization at the destinations, so it refuses a redirect whose only way back is through an endpoint that would deny the request.
- It does not model endpoint matching that depends on a cookie, so a redirect that comes back only when the destination receives a cookie can still lead to the missing address.
- It keeps case and escapes in route values: `/posts/%2541` can redirect to `/posts/A`.

Guard against loops in your own redirect rules.

## Redirect and Gone responses

A document gets the redirect status the handler chose (301, 302 or 308). A client navigation gets a Netjes redirect payload so the router can follow it. A redirect to another origin, or to an address that does not route to a page, hands navigation over to the browser. `NotFoundResponse.Gone()` sends an empty 410 without rendering a boundary or running ASP.NET Core status-code pages.

By default a handler's answer sends `Cache-Control: no-store, private`, even for a permanent redirect. Set `allowCaching: true` only when every visitor who can receive the answer gets the same one, as in `NotFoundResponse.Gone(allowCaching: true)`. The app's cache rules then decide whether to store it; the flag configures no caching and does not override Netjes's page-cache safeguards. The default ASP.NET Core output cache does not store a document redirect or 410. A client redirect payload has status 200 and can be stored when the page is already output-cached.
