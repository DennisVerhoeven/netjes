# Error handling

Netjes renders the nearest [error or not-found boundary](guides/routing.md#error-not-found-forbidden-and-unauthorized-pages) for a page. An app that keeps track of moved or retired pages can give a missing address a different answer first with [`MapNotFoundHandler`](guides/routing.md#redirects-for-missing-addresses).

## What counts as a missing address

- When none of the app's endpoints match a `GET` or `HEAD`, a handler can answer before the usual 404. This includes a retired URL ending in a file extension. A file that still exists is served as usual.
- A page loader can return `Page.NotFound()`. The handler then runs before Netjes selects and renders the not-found boundary. A loader that returns props or a redirect does not run the handler.
- An API's 404, a refusal from authorization, a layout loader stopping a page, a form post and an address under `/_netjes` do not run the handler. A [page package's not-found conventions](reference/csharp-api.md#pagepackagebuilder) still apply to its fallback before the handler runs.

If every handler passes, the response is unchanged. For example, a missing page below a page package can still render the package's not-found boundary. A redirect to the same address counts as a pass and does not prevent a later handler from answering.

## Redirect and Gone responses

A document gets the redirect status the handler chose (301, 302 or 308). A client navigation gets a Netjes redirect payload so the router can follow it. A redirect to another origin, or to an address that does not route to a page, hands navigation over to the browser. `NotFoundResponse.Gone()` sends an empty 410, without rendering a boundary.

By default a handler's answer sends `Cache-Control: no-store, private`, even for a permanent redirect. Set `allowCaching: true` only when the answer is the same for every visitor who can receive it. This lets the app's cache rules decide whether to store it. It does not configure caching or override Netjes's page-cache safeguards. The default ASP.NET Core output cache does not store a document redirect or 410. A client redirect payload has status 200 and can be stored when the page is already output-cached.
