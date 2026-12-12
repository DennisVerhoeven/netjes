# Error handling

Netjes renders the nearest [error or not-found boundary](guides/routing.md#error-not-found-forbidden-and-unauthorized-pages) for a page. To redirect a moved page or answer 410 for a retired one, register [`MapNotFoundHandler`](guides/routing.md#redirects-for-missing-addresses). It runs before the boundary.

## What counts as a missing address

The handler runs for two kinds of request:

- A `GET` or `HEAD` that reaches the Netjes fallback endpoint, or falls through the ASP.NET Core pipeline without an endpoint. This includes a retired URL that ends in a file extension. A file that still exists is served as usual.
- A page loader that returns `Page.NotFound()`, when the result is still not-found after endpoint filters. The handler runs before Netjes chooses a boundary. A filter that returns not-found instead of calling the loader, or in place of its props or redirect, does not run the handler.

The handler never runs for:

- An API's 404.
- A refusal from authorization, even one that looks like a 404.
- A layout loader stopping a page.
- A form post.
- An address under `/_netjes`.
- A status-code, exception or form re-execution.

A [page package's not-found conventions](reference/csharp-api.md#pagepackagebuilder) still apply to its fallback before the handler runs. If every handler passes, the response is unchanged. A missing page below a page package renders the package's not-found boundary.

## Redirect checks

Before it accepts a redirect, Netjes follows each same-origin hop of its own locale and spelling redirects, default-locale removal included, without running the destination endpoints. It tries every supported locale and the default, with no cookie and no language header.

Netjes refuses a redirect when any checked chain leads back to the same path and query, or reaches eight hops. A later handler can still answer. The check has three limits:

- It does not run authorization at the destinations. It refuses a redirect whose only way back is through an endpoint that would deny the request.
- It does not model endpoint matching that depends on a cookie. A redirect that comes back only when the destination receives a cookie can still lead to the missing address.
- It keeps case and escapes in route values. `/posts/%2541` can redirect to `/posts/A`.

Guard against loops in your own redirect rules.

## Redirect and Gone responses

A document gets the status the handler chose: 301, 302 or 308. A client navigation gets a Netjes redirect payload. A redirect to another origin, or to an address that does not route to a page, hands navigation to the browser.

`NotFoundResponse.Gone()` sends an empty 410. It renders no boundary and runs no ASP.NET Core status-code pages.

A handler's answer sends `Cache-Control: no-store, private` by default, even for a permanent redirect. Set `allowCaching: true` only when every visitor who can receive the answer gets the same one:

```csharp
NotFoundResponse.Gone(allowCaching: true)
```

The app's cache rules then decide whether to store the answer. The flag sets up no caching and does not override Netjes's page-cache safeguards. The default ASP.NET Core output cache does not store a document redirect or a 410. A client redirect payload has status 200. It can be stored when the page is already output-cached.
