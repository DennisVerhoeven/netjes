# Redirects, rewrites and headers

Next.js configures `redirects`, `rewrites`, `headers`, `basePath` and `i18n` in `next.config.js`. In Netjes these are ASP.NET Core features, configured in `Program.cs` or `appsettings.json` next to authentication and the rest of the pipeline.

## Redirects

Next.js's `redirects()` is the URL Rewriting middleware. Place it before `UseNetjes()`:

```csharp
using Microsoft.AspNetCore.Rewrite;

app.UseRewriter(new RewriteOptions()
    .AddRedirect("^old-blog/(.*)", "blog/$1", statusCode: StatusCodes.Status308PermanentRedirect)
    .AddRedirectToHttpsPermanent());
app.UseNetjes();
```

A redirect that depends on data, such as a renamed slug, returns `Page.Redirect(...)` from the page's loader. It works for document requests and client navigations.

- The client router follows the redirect without a full page load.
- A URL that no page answers, such as a file or another endpoint, loads once as a document. See [When the router hands over to the browser](routing.md#when-the-router-hands-over-to-the-browser).
- [Security](security.md#redirects) lists the URLs `Page.Redirect` accepts. Use `Page.LocalRedirect` for URLs that come from the request.

Netjes sends one redirect itself. It corrects another case of a page's literal segments (`/About` to `/about`) and, with `TrailingSlash.Never`, removes a trailing slash, as Next.js's `trailingSlash` setting does. See [One URL per page](routing.md#one-url-per-page).

That redirect runs at the end of `UseNetjes()`, after routing, on the URL the client sent. So it never redirects a request the rewriter changed. Put a canonical rule of your own, such as `www.example.com` to `example.com`, in the rewriter ahead of its rewrites, where it sees the URL as sent.

## Rewrites

An internal rewrite keeps the URL and lets another page answer. Next.js's `rewrites()` is the rewriter too:

```csharp
app.UseRewriter(new RewriteOptions().AddRewrite("^docs/latest/(.*)", "docs/v2/$1", skipRemainingRules: true));
```

The page answers at the URL the client sent. Netjes does not redirect it to its file's spelling. Under `TrailingSlash.Never`, `/docs/latest/intro/` is answered as it is, while `/docs/v2/intro/` goes to `/docs/v2/intro`.

A rewrite to another host (an external `destination` in Next.js) is a reverse proxy, such as [YARP](https://microsoft.github.io/reverse-proxy/) (MIT). Map it next to the pages:

```csharp
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
// ...
app.MapReverseProxy(); // e.g. /api/legacy/{**rest} → https://legacy.example.com
```

## Headers

Every response that passes through `UseNetjes()` gets `X-Content-Type-Options: nosniff`, so no middleware is needed. Every document also gets `Referrer-Policy: strict-origin-when-cross-origin` and `X-Frame-Options: SAMEORIGIN`; see [security headers](security.md#security-headers). Netjes leaves out any of these that the app set itself.

- An app that sends its own `X-Frame-Options`, as in the example below, decides about framing alone. Netjes then adds neither framing header.
- With `frame-ancestors` in the app's policy, documents get the `X-Frame-Options` it implies, `DENY` or `SAMEORIGIN`, instead of the default `SAMEORIGIN`.

Where Next.js has `headers()`, set headers for all pages with a middleware, or for some pages with an endpoint filter:

```csharp
app.Use((http, next) =>
{
    http.Response.Headers["X-Frame-Options"] = "DENY";
    http.Response.Headers["Permissions-Policy"] = "camera=(), microphone=()";
    return next(http);
});

app.MapPages().AddEndpointFilter(async (context, next) =>
{
    context.HttpContext.Response.Headers["X-Robots-Tag"] = "noindex";
    return await next(context);
});
```

For a Content-Security-Policy, set `NetjesOptions.ContentSecurityPolicy`, so the nonce Netjes puts on its scripts matches the header. When you write the policy yourself, call `HttpContext.GetCspNonce()`.

- A policy with `{nonce}` keeps pages out of the output cache.
- A hash-based policy lets pages be cached, but its pages must not stream. Its `script-src` lists `NetjesContentSecurityPolicy.ScriptHashes`, the hashes of Netjes's inline scripts.

[Security](security.md#content-security-policy) explains both. [Static export](static-export.md#deferred-values-and-suspense) covers what a static host's policy does to exported pages. NetEscapades.AspNetCore.SecurityHeaders (MIT) sets the other headers declaratively.

## Base path

Next.js's `basePath` is `UsePathBase` in .NET and the `basePath` option of the Vite plugin. Set both to the same value:

```csharp
app.UsePathBase("/docs"); // before UseNetjes()
```

```ts
netjes({ basePath: '/docs' }) // vite.config.ts: built asset URLs get the prefix
```

Write links, form actions, redirects and `router.push` paths as if the app were at the root. Netjes adds the base, and `usePathname()` leaves it out. For a raw URL such as `<link rel="icon">`, prefix it with `useBasePath()` or build it with `useHref(path)`, as with Next.js. [Base path](routing.md#base-path) in the routing guide has the rules.

## Internationalized routing

Next.js's `i18n` routing is a `[lang]` folder with Netjes's locale routing turned on. See [Locales](routing.md#locales) in the routing guide:

```csharp
builder.Services.AddNetjesLocalization(o => o.SupportedCultures = ["en", "nl"]); // the first is the default
builder.Services.AddLocalization();
// ...
app.UseNetjes();
app.UseNetjesLocalization(); // after UseNetjes: it reads the [lang] route value
app.MapLocaleRedirect();     // "/" → "/nl", "/about" → "/nl/about" for a Dutch browser
```

Loaders run with `CultureInfo.CurrentCulture` set, so formatting and `IStringLocalizer<T>` follow the URL.

- **Only the URL decides.** Pages outside `[lang]` get the default culture, not one from a cookie or `Accept-Language`. Otherwise an output-cached copy would serve the first visitor's language to everyone. To make uncached pages outside `[lang]` follow the browser, add `AcceptLanguageHeaderRequestCultureProvider` to `RequestLocalizationOptions.RequestCultureProviders` and vary any caching by `Accept-Language`.
- **Exact culture match.** Netjes turns off parent-culture fallback, so a name matches only a configured culture exactly. List `nl-BE` as well as `nl` if both should match.
- **The locale redirect.** `MapLocaleRedirect` sends an `nl-BE` browser to `/nl`. It also follows a cookie you name in `LocaleCookie`. `PrefixDefaultLocale = false` puts the default locale at URLs without a prefix. See [The locale redirect](routing.md#the-locale-redirect).
- **Unsupported locale.** The 404 page renders in the default culture. Any other endpoint whose route has the locale parameter, such as a minimal API at `/{lang}/api/...`, answers a bare 404. Give a parameter that is not a locale another name.
- **Other case.** A supported locale in another case (`/EN/about`) reaches loaders and `params.lang` as configured (`en`).
- **Parameter name.** The route parameter is `lang` unless you set `NetjesLocalizationOptions.RouteParameter`.

The document's `<html lang>` follows the locale, and `useLocale()` returns it in React. Send the page's strings through shared props:

```csharp
builder.Services.AddNetjes(options => options.UseSharedProps(http =>
{
    var strings = http.RequestServices.GetRequiredService<IStringLocalizer<SharedResource>>();
    return ValueTask.FromResult(new SiteStrings(strings.GetAllStrings().ToDictionary(s => s.Name, s => s.Value)));
}));

public sealed record SiteStrings(Dictionary<string, string> Messages);
```
