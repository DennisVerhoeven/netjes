# Error handling

Netjes renders the nearest [error or not-found boundary](guides/routing.md#error-not-found-forbidden-and-unauthorized-pages) for a page. An app that keeps track of moved or retired pages can give a missing address a different answer first with [`MapNotFoundHandler`](guides/routing.md#redirects-for-missing-addresses).

## What counts as a missing address

- A `GET` or `HEAD` can reach the Netjes fallback endpoint or fall through the ASP.NET Core pipeline without an endpoint. This includes a retired URL ending in a file extension. A file that still exists is served as usual.
- A page loader can return `Page.NotFound()`. The handler then runs if the result is still not-found after endpoint filters, before Netjes chooses a not-found boundary. A filter that returns not-found instead of calling the loader or in place of its props or redirect does not run the handler.
- An API's 404, a refusal from authorization (even when it looks like a 404), a layout loader stopping a page, a form post and an address under `/_netjes` do not run the handler. Neither do status-code, exception or form re-executions. A [page package's not-found conventions](reference/csharp-api.md#pagepackagebuilder) still apply to its fallback before the handler runs.

If every handler passes, the response is unchanged. For example, a missing page below a page package can still render the package's not-found boundary. Netjes checks each same-origin hop of its own locale and spelling redirects, including default-locale removal, without running destination endpoints. The check tries every supported locale and the default without a cookie or language header. A redirect counts as a pass if any checked chain could lead back to the same path and query or reach eight hops. A later handler can still answer. The check errs on the side of refusing: it doesn't run authorization at the destinations, so it can refuse a redirect whose only way back is through an endpoint that would deny the request. It also doesn't model endpoint matching that depends on a cookie, so a redirect that comes back only when the destination receives a cookie can still lead to the missing address. The comparison keeps case and escapes in route values, so `/posts/%2541` can redirect to `/posts/A`. The app still needs to guard against loops in its own redirect rules.

## Redirect and Gone responses

A document gets the redirect status the handler chose (301, 302 or 308). A client navigation gets a Netjes redirect payload so the router can follow it. A redirect to another origin, or to an address that does not route to a page, hands navigation over to the browser. `NotFoundResponse.Gone()` sends an empty 410 without rendering a boundary or running ASP.NET Core status-code pages.

By default a handler's answer sends `Cache-Control: no-store, private`, even for a permanent redirect. Set `allowCaching: true` only when the answer is the same for every visitor who can receive it. This lets the app's cache rules decide whether to store it. It does not configure caching or override Netjes's page-cache safeguards. The default ASP.NET Core output cache does not store a document redirect or 410. A client redirect payload has status 200 and can be stored when the page is already output-cached.
