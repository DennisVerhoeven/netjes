# Security

What Netjes secures by default and what you configure before the app faces real users. To report a vulnerability, follow [SECURITY.md](../../SECURITY.md).

## Defaults at a glance

| What | Default | Change it with |
|---|---|---|
| `X-Content-Type-Options` on every response through `UseNetjes()`; `Referrer-Policy` and framing headers on documents | On | `Netjes:SecurityHeaders` |
| Content-Security-Policy | Off | `NetjesOptions.ContentSecurityPolicy` |
| Antiforgery token and same-origin check on server actions and page actions | On | `.DisableAntiforgery()` on a page action; `AllowedActionOrigins` |
| Server action body limit | 1 MB | `ActionBodySizeLimit`, `[RequestSizeLimit]` |
| Fields a failed form hands back | Only declared ones, never private ones | `PrivateFormFields` |
| `Cache-Control` on pages | `no-store, private` | Your own header; see [caching](caching.md) |
| Error details in error pages | Development only | `IncludeErrorDetails` |
| Remote images | None allowed | `Netjes:Images:RemoteHosts` |
| Layout key secret | Random per process | `SegmentKeySecret` |
| HSTS, HTTPS redirection, `AllowedHosts` | ASP.NET Core's; the template turns on HSTS and HTTPS redirection outside Development | ASP.NET Core |

## Security headers

Netjes adds these headers to every HTML document it renders, unless the app has set that header itself. Documents are pages, not-found pages, error pages and the plain fallback error page.

| Header | Value |
|---|---|
| `X-Content-Type-Options` | `nosniff` |
| `Referrer-Policy` | `strict-origin-when-cross-origin` |
| `X-Frame-Options` | `SAMEORIGIN`, or what the policy's `frame-ancestors` implies (below) |
| `Content-Security-Policy` | `frame-ancestors 'self'` added to `NetjesOptions.ContentSecurityPolicy` when you set one without `frame-ancestors`, unless the app sent `X-Frame-Options` |

Every other response that passes through `UseNetjes()` gets `X-Content-Type-Options: nosniff` too:

- client payloads (JSON)
- static files from `public/` and the client build
- `robots.txt` and `sitemap.xml`
- `/_netjes/antiforgery`
- the app's own endpoints
- answers from the output cache

These responses get none of the other headers in the table. The image endpoint sends `nosniff` and its own sandboxing Content-Security-Policy, whatever `Enabled` says. See [the image endpoint](images.md#the-image-endpoint).

`nosniff` changes what the browser accepts:

- It refuses a script whose `Content-Type` is missing or not a JavaScript type, and a stylesheet whose `Content-Type` is missing or not `text/css`.
- It does not take a response with no `Content-Type` for HTML. A page that an endpoint writes with `Response.WriteAsync` shows as plain text, and none of its scripts run. Set `Response.ContentType = "text/html; charset=utf-8"` first.

Netjes adds the header as the response starts, only when the response has none. A value the app sets is kept, and an answer from the output cache carries it once.

Middleware registered before `UseNetjes()` that writes a response without passing the request on does not get the header.

An app that sends `X-Frame-Options` itself decides about framing alone. Netjes adds neither framing header, so nothing contradicts it.

When a Content-Security-Policy that goes out has `frame-ancestors` (the app's own header, else `NetjesOptions.ContentSecurityPolicy`), Netjes adds no `frame-ancestors`. It sets the `X-Frame-Options` the directive implies, for browsers that know only that header:

| `frame-ancestors` | `X-Frame-Options` |
|---|---|
| `'none'`, an empty list, or other sites only, such as `https://partner.example`, or scheme sources no page of the app has, such as `data:` or `blob:` | `DENY` |
| `'self'`, `*`, `http:` or `https:`, with or without other sites | `SAMEORIGIN` |

Every policy counts, whether it comes in its own header or joined to others by commas. The strictest decides: when one policy implies `DENY`, the document gets `DENY`. A `Content-Security-Policy-Report-Only` header does not count. Directive names and keywords such as `'self'` are compared ignoring case.

Browsers obey `frame-ancestors` over `X-Frame-Options`, which cannot name another site. To let a partner frame your pages, send `frame-ancestors 'self' https://partner.example`. Browsers that support `frame-ancestors` let the partner frame them. A browser that knows only `X-Frame-Options` keeps them to your own site.

Netjes sets `X-Frame-Options` on a document before the visitor's antiforgery cookie is stored. ASP.NET Core antiforgery adds `X-Frame-Options: SAMEORIGIN` with each new token cookie, but only when the response has none yet. So on documents it adds none. A visitor's first page, a returning visitor's and a page from the output cache all get the same header. Four limits remain:

- A host source that names your own site counts as another site. `frame-ancestors https://www.example.com` on `https://www.example.com` gets `DENY`, because Netjes does not compare sources with the request's host, which behind a proxy is not always the one the browser sees. Write `'self'` for your own site.
- Code that stores antiforgery tokens before the page renders, such as a loader or a middleware that calls `IAntiforgery.GetAndStoreTokens`, makes antiforgery add its `SAMEORIGIN` to a visitor's first page before Netjes decides. Netjes keeps it as the app's own. Set `AntiforgeryOptions.SuppressXFrameOptionsHeader = true` to have Netjes follow the policy there too.
- Netjes decides when the page renders, so it does not see a policy that a middleware writes later, in a `Response.OnStarting` callback. Set such a policy before the page renders, or send `X-Frame-Options` yourself.
- A page whose loader or render throws is answered with its error page on a cleared response. The headers set before the exception are gone, your own `Content-Security-Policy` and `X-Frame-Options` included. The error page gets `SAMEORIGIN`, or the `X-Frame-Options` that the `frame-ancestors` of `NetjesOptions.ContentSecurityPolicy` implies, together with that policy. To have your policy on error pages too, set it in `NetjesOptions.ContentSecurityPolicy`.

On responses that are not documents, and on every response with `Enabled = false`, antiforgery still adds its `X-Frame-Options: SAMEORIGIN` with each new token cookie. `AntiforgeryOptions.SuppressXFrameOptionsHeader` turns it off.

`NetjesOptions.SecurityHeaders` (`Netjes:SecurityHeaders`) has two settings.

`Enabled = false` turns all the headers off, `nosniff` on the other responses included. The image endpoint keeps its own. To preview the app in an editor's frame, such as VS Code's Simple Browser, set it in `appsettings.Development.json`. ASP.NET Core does not bind `AntiforgeryOptions` from configuration, so turn off antiforgery's header in code:

```json
{ "Netjes": { "SecurityHeaders": { "Enabled": false } } }
```

```csharp
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddAntiforgery(o => o.SuppressXFrameOptionsHeader = true);
}
```

`DraftFrameAncestors = ["https://cms.example"]` lets those sites frame pages in [draft mode](caching.md#draft-mode), for a CMS that shows the preview in a frame.

- Draft documents get `frame-ancestors 'self' https://cms.example`, in Netjes's own policy or in a header that holds only that directive.
- They keep `X-Frame-Options: SAMEORIGIN`, which still holds if a middleware rewrites the policy without `frame-ancestors`.
- A browser without `frame-ancestors` support cannot show the preview. Published pages stay same-origin.
- The setting is ignored when the app sets its own `X-Frame-Options` or `Content-Security-Policy`, or has `frame-ancestors` in `ContentSecurityPolicy`. Put the sites there instead.
- Each entry must be one CSP source, such as `https://cms.example` or `https://*.cms.example`. Anything else stops the app at startup.

To send other headers, or other values on some pages, see [redirects, rewrites and headers](redirects-rewrites-headers.md#headers).

## Content-Security-Policy

Netjes sends no Content-Security-Policy until you set `NetjesOptions.ContentSecurityPolicy`. It then sets the header on every document, unless the app sent one itself, and adds `frame-ancestors 'self'` when the policy has no `frame-ancestors`. Use a nonce-based policy for pages that are not output-cached and a hash-based policy for pages that are.

### Nonce-based

Put `{nonce}` where the per-request nonce goes:

```csharp
builder.Services.AddNetjes(options =>
    options.ContentSecurityPolicy = "script-src 'nonce-{nonce}' 'strict-dynamic'; object-src 'none'; base-uri 'self'");
```

Netjes makes a nonce for each document and puts it on everything it renders:

- the module scripts and preloads
- the stylesheets
- the payload
- the scripts that stream deferred values and reveal Suspense boundaries
- Vite's `csp-nonce` meta, for the styles Vite injects in development

`useNonce()` returns the nonce for inline scripts or styles of your own, and `<Script>` uses it.

A `beforeInteractive` `<Script>` with a `src` is written into the document as an entry. The client entry turns it into a script, with the nonce, before the page hydrates; see [code that runs before the first paint](metadata.md#code-that-runs-before-the-first-paint). The client entry takes only entries that carry the document's nonce. Markup that reaches the page another way, such as user HTML that a sanitizer let through, cannot make it run a script.

A document with a nonce is never stored in the output cache, because a stored copy would give every visitor the same, readable nonce. Netjes renders such a page each time and logs a warning once per output-cached page. For cached pages, use a hash-based policy.

To write the policy yourself, for example with a headers library, call `HttpContext.GetCspNonce()` before the page renders. Netjes puts that same nonce on what it renders. A nonce the library makes itself is on none of it, so browsers refuse what the rest of the policy does not allow, and Netjes warns; see [what Netjes checks](#what-netjes-checks). The output cache rule applies to that nonce too.

### Hash-based

A policy without `{nonce}` makes no nonce, so pages under it can be output-cached. It must allow, by hash, the inline scripts that Netjes writes with the same text into every document. `NetjesContentSecurityPolicy.ScriptHashes` lists those hashes:

```csharp
options.ContentSecurityPolicy =
    $"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}; object-src 'none'; base-uri 'self'";
```

`ScriptHashes` holds one `'sha256-…'` source per script, in its quotes and separated by spaces. There is one script today, the bootstrap in the head that collects streamed values, so the value is `'sha256-FSjVV+FzmXP8KKrLKLdvst/5N/bEWSkde01XzpGKRgs='`. A Netjes version that changes the bootstrap, or adds a script like it, changes the value. Build the policy from `ScriptHashes`, because a pasted hash blocks the script after such an upgrade.

A policy written in JavaScript, such as a static host's headers for [exported pages](static-export.md), gets the same value from the npm package: `import { CSP_SCRIPT_HASHES } from 'netjes'`.

Rules for a policy without a nonce:

- Keep `'self'`. A hash allows only the inline script it was computed from, and the built app's module scripts are files the app serves, which `'self'` allows.
- Leave out `'strict-dynamic'`, which needs a nonce here. Next to it, browsers ignore `'self'`. The module scripts carry no nonce under this policy and no `integrity` attribute for a hash to match, so browsers refuse them and the page does not hydrate.
- List the hash of every inline `<Script>` of your own. For `afterInteractive` and `lazyOnload`, hash the code as you passed it. For `beforeInteractive`, hash the code as the document carries it, which differs where the code holds `<script` or `</script`. See [code that runs before the first paint](metadata.md#code-that-runs-before-the-first-paint).
- Add the origin of an external `<Script>` from another origin to `script-src`, as for any other script from there.
- List only the hosts the app needs, and let no `<script>` element through a sanitizer. Without a nonce, the client entry turns every entry of an external `beforeInteractive` script in the document into a script, user HTML that a sanitizer let through included. The hosts the policy allows bound what such markup can load.

In the Development environment the module scripts come from the Vite dev server, on another origin, so a policy without a nonce lists that origin too. [In development](#in-development) shows how.

A form action that is a function makes React add an inline script of its own, which replays a submission made before the page hydrates.

- A server action from `useAction` in `<Form action>` adds none, since Netjes renders that form with the action's URL.
- Any other function adds it: in `<Form action>`, in `<SubmitButton formAction>` (server actions included), or on a plain `<form>` or `<button>`.

The script's text follows the React version, so `ScriptHashes` leaves it out. List its hash for the React version you run (Chromium names the hash in the console when it blocks the script), or keep such actions off pages under the policy. While the script is blocked, a submission made before the page hydrates is lost. After hydration, React runs the action without it.

No hash covers what streams after the shell. Each script that delivers a `Page.Defer` value carries that value, and React's scripts that reveal Suspense boundaries name the boundaries of that render. A hash-based policy blocks both. A page served under one must not stream: no `Page.Defer`, and no Suspense boundary still waiting when the shell goes out (lazy code under `loading.tsx` included). Pages from `netjes export` are the exception, since their scripts are fixed text; see [static export](static-export.md#deferred-values-and-suspense).

The pages of a mounted [page package](page-packages.md) render under the app's policy and add no inline script of their own. A package whose pages stream says so with `PagePackage.RequiresNonce`. When such a package is mounted under a `NetjesOptions.ContentSecurityPolicy` that refuses inline scripts and has no `{nonce}`, Netjes logs the route warning `package-nonce`. See [Route warnings](routing.md#a-page-package-whose-pages-stream-under-a-policy-without-a-nonce).

### zod in the browser

Neither kind of policy needs `'unsafe-eval'` for zod. In the browser, the client entry turns zod's compiled parsers off (zod's `jitless` setting) before any of the app's modules run. This holds in development, in production and in exported pages. See [ADR 0036](../decisions/0036-zod-runs-without-compiled-parsers-in-the-browser.md).

Without that, zod would test once whether it may compile each object schema's parser into a function made from a string. A policy refuses the test when its `script-src` leaves out `'unsafe-eval'`, as both policies above do. It also refuses it when the policy has no `script-src` and its `default-src` leaves out `'unsafe-eval'`. A policy with neither directive lets zod compile.

zod catches the refusal and the page works, but the browser reports a violation of `script-src` (blocked URI `eval`) on every document:

- It fires a `securitypolicyviolation` event.
- It sends a report to the policy's `report-uri` or `report-to` endpoint when it has one.
- Chromium logs nothing to the console when the policy has a `script-src`. When the policy leaves scripts to `default-src`, Chromium logs one error, which reads in full "Note that 'script-src' was not explicitly set, so 'default-src' is used as a fallback."

The setting applies in every browser, with or without a policy, to every zod object schema made in the page:

- the generated props schemas that `definePage` and `defineLayout` parse with
- `api[...].response.parse(...)`
- the app's own search-param and form schemas

A Web Worker has a global object of its own, which the setting does not reach. A worker of your own that parses with zod calls `z.config({ jitless: true })` before it makes a schema. Netjes has no setting to keep the compiled parsers. Your own call of `z.compile(schema)` is left alone. It makes a function from a string whatever the setting says, so a policy that refuses zod's test reports it.

The cost shows where one schema parses many objects: a list of 1,000 small objects takes about 0.5 ms to parse, against about 0.09 ms with compiled parsers. A new schema's first parse of one object, such as a page's props, is faster, since nothing is compiled.

The setting needs zod 4.4.0 or newer, which reads it however many copies of zod the page loads. zod 4.0 to 4.3 do not read it and still test once per document, so upgrade to 4.4.0 or newer (an app made with `netjes new` asks for `^4.6.7`). Server rendering in the Node sidecar and the app's Vitest tests do not run the client entry, so they keep the compiled parsers.

### What Netjes checks

Netjes sends the policy as written, in every environment, and compares it with what each document needs. When the policy refuses something, `Netjes.Rendering.PageRenderer` logs a warning that names the directive and what to change. It warns once per policy. A nonce that changes from document to document does not make a new policy.

Every policy in the `Content-Security-Policy` header that goes out counts, your own or `NetjesOptions.ContentSecurityPolicy`, several joined by commas included. A report-only policy does not count. Nor does a policy that a middleware writes in a `Response.OnStarting` callback, after the page renders. The warnings cover four things.

**Scripts.** Netjes checks the list that script elements follow: `script-src-elem`, else `script-src`, else `default-src`. A list that holds the document's nonce allows every script, since Netjes puts that nonce on every script it writes. Netjes warns when any other list:

- refuses the bootstrap: it holds neither every hash in `ScriptHashes` nor `'unsafe-inline'` without a hash, a nonce or `'strict-dynamic'` beside it
- has `'strict-dynamic'`, which leaves the module scripts nothing to be allowed by
- refuses the module scripts: it holds none of `'self'`, `*`, `http:`, `https:` or a host source

Netjes does not judge which host a host source names, because behind a proxy the request's host is not always the one the browser sees. A list of other hosts only gets no warning. Nor does `self` without its quotes, which browsers read as a host named `self`. When the list is `default-src`, the warning says to add the missing source there. A `script-src` added instead takes the place of `default-src` for every script, so it needs `'self'` as well.

**A nonce that is not the document's**, such as one your own code makes without `GetCspNonce()`. It is on none of what Netjes renders, and next to it `'unsafe-inline'` does not count. When the rest of its list refuses one of the scripts, or in Development the inlined styles, Netjes warns once, about the nonce.

**The service worker**, while any page is [`AvailableOffline()`](../reference/csharp-api.md#availableoffline). Netjes checks the list that workers follow: `worker-src`, else `child-src`, else `script-src`, else `default-src`. The worker is a script the app serves, registered without a nonce or a hash. Netjes warns, and says to add `worker-src 'self'`, in two cases:

- The list allows neither `'self'` nor a source that may name the app's own origin (a host source, `*`, `http:` or `https:`). Here `self` without its quotes counts as a mistake, because it names a host called `self`, never the app.
- The list is the list of scripts and holds `'strict-dynamic'`. Next to it, browsers ignore `'self'` and host sources.

A policy written for nonces and `'strict-dynamic'` therefore adds `worker-src 'self'`, which lets the app register its own worker without opening `script-src`.

**Development.** The Vite dev server's scripts, its socket and the inlined styles. See [in development](#in-development).

A policy that allows all of it but blocks something else, such as a script that streams a deferred value, gets no warning. Netjes checks at most 100 different policies. An app that writes another policy for each request does not make it keep them all. The static export (`netjes export`) is not checked, because its files go out under the static host's policy.

### In development

In the Development environment the browser loads the page's module scripts from the Vite dev server, on another origin than the app's. Vite's client in the page opens a WebSocket to it, which brings your edits to the page (hot module replacement). Netjes keeps the policy as written there too, so a policy also has to allow these:

- **The dev server's scripts.** The document's nonce in `script-src` covers them, from `{nonce}` or `GetCspNonce()`. Netjes puts it on `@vite/client` and on the client entry, and the modules they load inherit it. A list without the nonce lists the dev server's origin, or browsers refuse the scripts and the page does not hydrate. The origin is `http://localhost:5173`, on another port when `ViteDevPort` (`Netjes:ViteDevPort`) moves it, or the one in `NETJES_VITE_ORIGIN` when browsers reach the dev server at another address.
- **The socket.** A policy with `connect-src`, or with `default-src` and no `connect-src`, lists the socket's address in it. That is `ws://` and the dev server's host and port, such as `ws://localhost:5173` (`wss://` for an `https` origin), or `ws:`. A nonce does not cover connections, `'self'` stands for the app's own origin, whose port is another, and an `http://` source never matches a `ws://` address. Without the address, browsers refuse the socket, and an edit shows only once you reload the page. When `server.hmr` in the Vite config moves the socket (its `host`, `port`, `clientPort` or `protocol`), list the address it gives instead.
- **The styles.** In Development the document carries the app's CSS inline, in `<style>` elements, and Vite's client adds more of them as modules load and change. Both carry the nonce when the document has one (Vite reads it from the `csp-nonce` meta). The list that style elements follow, `style-src-elem`, else `style-src`, else `default-src`, needs that nonce or `'unsafe-inline'`. `'unsafe-inline'` counts only with no hash or nonce beside it. Without one of them, pages show without their styles. A client build links its CSS as files instead.
- **Images and fonts.** Vite serves the files the app imports, such as the URL that `import logo from './logo.png'` gives, and the files its CSS names with `url()`, from the dev server's origin too. A policy with `img-src` or `font-src`, or with `default-src` and not them, lists that origin there, or those files do not load. `media-src` does the same for imported audio and video.

Netjes warns about the first three once per policy. It cannot see which images or fonts a page uses, so it does not check those.

Under a policy without `'unsafe-eval'`, the browser can also report a violation of `script-src` with the blocked URI `eval` in Development. It comes from the development code of React or Vite, not from zod. The page still hydrates, the built app does not report it, and Netjes does not check for `'unsafe-eval'`.

The simplest policy for Development is none. Set the policy outside Development only:

```csharp
builder.Services.AddNetjes(options =>
{
    if (!builder.Environment.IsDevelopment())
    {
        options.ContentSecurityPolicy =
            $"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}; connect-src 'self'; object-src 'none'; base-uri 'self'";
    }
});
```

To try the policy in Development as well, widen it there with the dev server's origin and its socket:

```csharp
builder.Services.AddNetjes(options =>
{
    var scripts = $"'self' {NetjesContentSecurityPolicy.ScriptHashes}";
    var connections = "'self'";
    if (builder.Environment.IsDevelopment())
    {
        // The Vite dev server, which serves the scripts there, and its socket, on the same host and port unless
        // server.hmr in the Vite config moves it.
        var devServer = new Uri(builder.Configuration["NETJES_VITE_ORIGIN"] ?? $"http://localhost:{options.ViteDevPort}");
        scripts += $" {devServer.GetLeftPart(UriPartial.Authority)}";
        connections += $" {(devServer.Scheme == "https" ? "wss" : "ws")}://{devServer.Authority}";
    }

    options.ContentSecurityPolicy = $"script-src {scripts}; connect-src {connections}; object-src 'none'; base-uri 'self'";
});
```

A policy with `style-src` gets `'unsafe-inline'` added to it in Development in the same way. A policy with `img-src`, `font-src` or `default-src` gets the dev server's origin.

## Server actions and page actions

Every server action (`MapAction`) and page action (`MapPageAction`) needs a valid ASP.NET Core antiforgery token and a same-origin request. Add `app.UseAntiforgery()` after authentication.

`<Form>`, `useAction` and `serverAction()` send the token. Output-cached pages carry none, so they fetch it from `/_netjes/antiforgery` first.

The server refuses a bad token and a wrong origin:

- **Bad token.** A client call gets 400 with `X-Netjes-Antiforgery: invalid`, and no other response carries that header. The action did not run, so the client sends the call once more with a fresh token. No other 400 proves that. A post without JavaScript gets the 400 error page.
- **Wrong origin.** As in Next.js, the server compares the request's `Origin` with its `Host` and answers 403 on a mismatch. It also answers 403 to any request the browser marks `Sec-Fetch-Site: cross-site`, whatever its origin, even one that `AllowedActionOrigins` lists. `Origin: null` passes only when the browser also sends `Sec-Fetch-Site: same-origin`.
- **A trusted origin.** `NetjesOptions.AllowedActionOrigins` lists more origins, for a same-site origin such as a sibling subdomain.
- **A proxy that rewrites `Host`.** Every action fails the origin check until the app sees its public host. Call `UseForwardedHeaders`, or list the public origin in `AllowedActionOrigins`.

A page action that another site posts a form back to, such as a payment or identity provider, turns both checks off with `.DisableAntiforgery()`:

```csharp
app.MapPageAction("/payment/return", ([FromForm] PaymentReturn form, ...) => ...).DisableAntiforgery();
```

Check such a post another way, such as the provider's signature. On a server action, `.DisableAntiforgery()` turns off the token check only. The origin check stays.

The antiforgery cookie keeps ASP.NET Core's defaults (`SameSite=Strict`, `HttpOnly`), so the same app works over plain HTTP in development. An app served only over HTTPS should make it a `__Host-` cookie, which a sibling subdomain or a plain-HTTP response cannot set or replace:

```csharp
builder.Services.AddAntiforgery(o =>
{
    o.Cookie.Name = "__Host-Antiforgery";
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.Path = "/"; // __Host- cookies need it, also under UsePathBase
});
```

With `SecurePolicy.Always`, ASP.NET Core refuses every antiforgery operation on a request that is not HTTPS (a 500). Behind a TLS-terminating proxy, call `UseForwardedHeaders` first. Keep the default in development.

### Body limits

`NetjesOptions.ActionBodySizeLimit` caps a server action's request body at 1 MB, like Next.js's `serverActions.bodySizeLimit`. A larger body gets 413. The option only lowers the server's own limit (Kestrel's is 30 MB). Page actions keep the server's limit. An action that takes uploads sets its own with `[RequestSizeLimit(bytes)]`. [Body limits](actions-and-forms.md#body-limits) has the details.

### What a failed post hands back

A form whose action fails validation comes back with what the user typed, so they do not type it again.

- Only the fields the action declares come back, never files.
- A field whose name contains one of the words in `NetjesOptions.PrivateFormFields` never comes back (`password`, `token`, `card`, `pin`, `iban` and more).
- What comes back goes out `Cache-Control: no-store`. That covers the page rendered again, and a server action's answer to a call from the client.

[What a failed post hands back](actions-and-forms.md#what-a-failed-post-hands-back) has the default words, how they match and the size limits.

A post the rate limiter refused, with `Page.TooManyRequests` as its `OnRejected`, comes back the same way, with status 429. The limiter runs before the action's own checks, so `Page.TooManyRequests` runs the origin and token checks first. A post from another site, or with a missing or wrong token, gets an empty 429, and nothing it posted is written into a page. See [Rate limits](actions-and-forms.md#rate-limits).

The return page of a post without JavaScript is always a page of the app. A return URL that routes anywhere else renders the home page, or the error page with 422 where `/` is no page either. Middleware registered before `UseNetjes()` does not run again for that render. Protect pages with endpoint authorization, not with middleware ahead of `UseNetjes()`. See [Forms without JavaScript](actions-and-forms.md#forms-without-javascript).

## Redirects

`Page.Redirect(url)` and `ServerAction.Redirect(url)` accept relative URLs and absolute `http` and `https` URLs. They throw for anything else, including a `%` before the first `:` or `/`, which could hide an encoded scheme (`javascript%3A`). Start a relative URL with `/` or `./`.

For a URL that comes from the request, such as a `returnUrl` query value, use `Page.LocalRedirect(url)`. It throws unless the URL is a path on this site (`/path`, not `//host` or `/\host`). `Page.IsLocalUrl(url)` checks first, so you can fall back:

```csharp
return Page.IsLocalUrl(returnUrl) ? Page.LocalRedirect(returnUrl) : Page.Redirect("/");
```

The client router never loads a page from another origin. A redirect or link to another site is a full page load.

Netjes's own redirect of another spelling of a page's URL never sends a location that could lead off the site. It answers the URL as sent, without a redirect, when the location would be one of these:

- A location that starts with `//` or `/\`. Under a root catch-all with `TrailingSlash.Never`, `//other.example/` would go to `//other.example` and `/\other.example/` to `/\other.example`.
- A location that a client which decodes it reads as `/\other.example`, such as the one for `/%5Cother.example/`.
- A location with a backslash (browsers read it as a slash) or a `#` (it ends the path).
- A location with a control character such as a tab (browsers drop it), or a character beyond ASCII.

See [One URL per page](routing.md#one-url-per-page).
- A location whose base path comes from a header, such as an `X-Forwarded-Prefix` taken from anyone, and that would start with `//` or `/\`.

### Sending a visitor to sign in

See [Existing apps](existing-apps.md#one-cookie-scheme) for a login page shared with an API.

Cookie authentication answers a challenged visitor with a redirect to its `LoginPath`. The client router follows that redirect only with a full page load, and a server action's call gets the sign-in page's HTML instead of a failure. `Page.RedirectToSignIn(context, path)` in `OnRedirectToLogin` answers as Netjes's own redirect does:

```csharp
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
{
    cookie.Events.OnRedirectToLogin = context => Page.RedirectToSignIn(context.HttpContext, "/sign-in");
});
```

- A document gets a 307 to `/sign-in?returnUrl=...`, or a 303 after a form post. A client navigation, or a page action's post from the client router, gets a redirect payload that the router follows without a full page load.
- A call to a server action, and any other request below `/_netjes`, has no page to come back to. It gets an empty 401. The client sees that as a `ServerActionError` (status 401), and a form posted without JavaScript gets the 401 page.
- The URL to come back to is the request's path and query, encoded as the browser sent it, without the base path, which `Page.LocalRedirect` puts back. A path that is no local URL, such as a request target that starts with `//`, gets none.
- The sign-in page reads that URL as a `returnUrl` query value. It checks it with `Page.IsLocalUrl` before it redirects, as above, because anyone can write a link to the sign-in page with a `returnUrl` of their own.
- `path` must be a local URL and may have a query (`/sign-in?as=staff`). The third parameter names the query value (`returnUrl` by default).
- The answer goes out `Cache-Control: no-store, private`, and the output cache never stores it, also on a cached page.
- Every other request, an app's own endpoint included, is redirected as a document. For an endpoint that scripts call, such as a JSON API, give it a policy whose scheme answers 401.

The answer of `OnRedirectToAccessDenied` stays the app's. Answer 403 there, so that `forbidden.tsx` renders. See [Routing](routing.md#error-not-found-forbidden-and-unauthorized-pages).

## The image endpoint

`/_netjes/image` serves only what you configure:

- Widths, qualities and aspects: those you list.
- Local files: only from `public/` (the client build in production), and only as they are spelled.
- Remote images: only from the hosts in `Netjes:Images:RemoteHosts`. https on the default port, public addresses only, no redirects, no proxy, a size cap and a timeout.
- Formats: only PNG, JPEG, GIF, WebP and AVIF bytes. SVG needs `AllowSvg`, and is sandboxed.
- Load: it bounds the images it reads, fetches and processes at once.

The [images guide](images.md) has every limit and setting.

A registered [image source](images.md#public-images-from-an-apps-file-store) is a public address space, not an authenticated request handler. The optimizer's shared cache does not vary by credentials or draft mode. For a source:

- Check on every resolution that the record is still public. Then open that exact revision with an immutable key or a conditional read. Never reopen the latest version of a mutable key.
- Use distinct cache namespaces for separate registrations that share an output cache. Use distinct `Found.CachePartition` values for stores selected by one registration, and select the partition from trusted store configuration, never directly from a request header.
- Do not accept signed URLs, and do not use the request path as a file system path.
- When an image is withdrawn, return not found and evict its tags on commit. This cannot recall copies already downloaded.

Source I/O has dedicated slots and deadlines, including metadata checked on cache hits and disposal after reads. Background cleanup retains the source scope and its slot even if the request times out or the client disconnects.

For a private raster file, use [the transformer in your own endpoint](images.md#private-images) after authorizing access to the file. Keep that route out of output caching, and set `Cache-Control: private, no-store`. The transformer does not set response headers and does not inherit the public SVG opt-in. If the app serves private SVGs itself, the response must explicitly sandbox them.

With `Netjes.Images.SkiaSharp`, native codecs parse whatever a file in `public/`, a registered source or an allow-listed host holds, even limited to PNG, JPEG and WebP. Keep SkiaSharp current. When a fix ships before `Netjes.Images.SkiaSharp` moves to it, reference the newer `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` packages from your project.

[Generated social images](metadata.md#generated-social-images) use their own C# loader and the Node sidecar. Each image is its own endpoint under the page's path.

- Netjes checks that the concrete page URL resolves to the owning endpoint before the image loader or output cache can run.
- The image inherits the page's endpoint authorization metadata, including `[Authorize]`, policies and `AllowAnonymous`. The app's authentication and authorization middleware apply to the real image request, including the fallback policy. Middleware that guards pages by exact path must guard the image paths too.
- Page and layout loaders do not run for the image. If an image is unavailable for particular route values, return `Page.NotFound()` from its image loader. That result takes precedence over any cached bytes.
- Only keys in the built module map reach a generator in Node. The renderer does not fetch pictures or fonts, including pictures referenced from a stylesheet. Pass trusted font bytes and inline raster data. Never fetch a visitor's URL from a generator.
- Keep cacheable image loader services and their results independent of the visitor. Images subject to authorization, and requests with a `Cookie` or `Authorization` header, never use the shared cache.

## The Node sidecar

The Node processes that render pages listen on `127.0.0.1` only, on a random port. .NET gives each process a random token at start. The process refuses every request without it (403) and does not start without a token. It removes the token from its environment before any page code runs. If you start `sidecar/server.mjs` yourself, set `NETJES_TOKEN` to a non-empty value and send it as the `X-Netjes-Token` header.

Page code that runs on the server runs in those processes, not in .NET. It sees the app's environment, except the token.

## Layout loaders around 404 and error pages

`RequireAuthorization()` on a layout loader protects every page below its layout. Each page's endpoint carries it, and the authorization middleware checks it first. See [Layout loaders](data-loading.md#layout-loaders). Some pages render inside the layouts without the middleware having let their visitor in:

- The 404 for an unknown URL, which the fallback that `MapPages()` adds answers. This covers a document, a client navigation, a `HEAD` and `netjes export`'s `404.html`.
- Pages of other endpoints that serve no page:
  - the page for an empty 401, 403 or other error status on the fallback or on a server action;
  - the not-found and forbidden pages a minimal API asks for with `Page.NotFound()` or `Page.Forbidden()`;
  - the error page for an exception on one of those, or for a 404 that failed to render.
- A page's own `unauthorized.tsx` or `forbidden.tsx`, for the visitor its authorization refused.
- A page's status and error pages from before the authorization middleware ran, or in place of its answer:
  - an empty 429 or other status from a middleware ahead of `UseAuthorization()`, such as a rate limiter;
  - an exception there, such as an authentication handler that cannot reach its identity provider;
  - the 413 Netjes answers for a body over the size limit before the rest of the pipeline runs;
  - the 404 that `UseNetjesLocalization` answers for an unsupported locale;
  - a refusal the app answers with an empty 404 to hide the page.

On these pages, before any layout loader on the way runs, Netjes judges each page as the authorization middleware would judge the pages in its folder. The visitor has to pass both kinds of page:

- Each page there carries the conventions of the layout loaders above it. It also carries those of the page package's mount where the folder holds the package's files. These conventions must let the visitor in, unless they ask for no authorization. This holds for a page with a loader (`MapPageLoader`) too, which gets none of `MapPages()`'s conventions.
- A file page also carries `MapPages()`'s conventions and is judged on all of them at once. An `.AllowAnonymous()` on any of them lets every visitor in, as on that page. When none of them asks for authorization, the fallback policy applies.

So `MapPages().AllowAnonymous()` opens no layout loader whose `RequireAuthorization()` the pages with a loader keep.

Authorization counts in every form the middleware enforces: `RequireAuthorization(...)`, an `[Authorize]` attribute, a policy, and requirements an endpoint's metadata states (`IAuthorizationRequirementData`), joined into one policy as there. The policy goes through the app's policy evaluator (`IPolicyEvaluator`), as in the middleware:

- A policy that names authentication schemes is checked against the user those schemes authenticate. The request carries that user while the handlers run.
- A policy that names none is checked against the request's user.
- On a page from before `UseAuthentication()` ran, the request's user is the one the default authenticate scheme signs in, or nobody if the scheme throws. Examples are the 413, an unsupported locale's 404 and a rate limiter's 429, with `UseNetjes()` first as these guides show.

Once judged, the layout loaders on the chain of an endpoint that serves no page run for the user a page there would have. These are the not-found of an unknown URL (at the root or below a mount) and the status and error pages of a server action or minimal API.

- The policies of what the visitor passed authenticate the schemes they name, and that user stays on the request, as the middleware leaves it for a page. The segment keys and the antiforgery token are built for it too.
- Where those policies name no scheme, it is the request's own user.
- A page's own 401 or 403 page and its pages from before authorization ran keep the request's user. See [ADR 0059](../decisions/0059-a-not-founds-layout-loaders-run-for-the-user-their-policies-sign-in.md).

A page whose own endpoint lets the visitor in, judged the same way, renders on its own chain as before.

The page stops above the first layout loader that refuses the visitor. It renders inside the layouts above that loader, with the status it had. See [ADR 0053](../decisions/0053-an-unknown-url-stays-a-404-and-runs-only-the-layout-loaders-the-visitor-may-see.md) and [ADR 0054](../decisions/0054-layout-loaders-around-404-and-error-pages-are-judged-as-the-middleware-judges-their-pages.md).

`MapPages()`'s conventions never challenge an unknown URL. It stays a 404 with no login redirect, so its answer tells a visitor nothing about what the pages protect. A fallback policy does challenge it. The not-found fallback carries no authorization metadata, so the fallback policy covers it. A visitor the policy refuses gets a 401, or a login redirect with cookie authentication, for any unknown URL.

Below a page package's mount, `ConfigureNotFound` gives the unknown URLs an endpoint of their own that the fallback policy does not cover, so they get the package's 404:

```csharp
app.MapHelpCenter("/help")
    .ConfigureNotFound(notFound => notFound.AllowAnonymous());
```

See [Page packages](page-packages.md#404-and-error-pages-under-a-mount).

Folders without a layout loader still render, unless a page package's mount refuses the visitor there. A client navigation that claims to hold a refused layout's key gets no more than a document does.

Judging an unknown URL's chain authenticates the schemes its policies name, as a page there would. A sliding cookie of such a scheme can therefore be renewed on the 404, which then carries its `Set-Cookie`. The default scheme's cookie can be renewed on a page from before `UseAuthentication()` ran.

Under `MapPages().RequireAuthorization()` or a fallback policy, a visitor the pages refuse runs no layout loader, the root layout's included.

- Their 401 page renders without the layouts that have a loader, so the root `unauthorized.tsx` has to stand on its own.
- Their 404 under `MapPages().RequireAuthorization()` renders without those layouts too. A fallback policy answers their unknown URL with its challenge.
- `.AllowAnonymous()` on the root layout's loader does not keep the layout there. It reaches every page below the layout and opens them all.
- A layout loader below the root with `RequireAuthorization()` of its own protects its section and leaves the layouts above it to every visitor.

`Page.Render(pattern)` renders a page from another endpoint, such as a minimal API. It runs that page's layout loaders under the authorization of the endpoint that calls it, not the page's. Give that endpoint the authorization the page has.

The fallback carries none of `MapPages()`'s conventions itself, so its others, such as `RequireRateLimiting(...)`, `RequireCors(...)` or `CacheOutput(...)`, do not apply to unknown URLs. Put a limit that must cover every URL in middleware, or in a policy that applies to every endpoint (a global rate limiter, a CORS default policy).

## The layout key secret

On client navigations the router sends keys for the layouts it already shows, and the server skips the loaders of those layouts while the keys still match. A key is an HMAC of the layout's folder, the build, the user (authentication type, name, identifier and roles) and the layout's own route values. It is signed with `NetjesOptions.SegmentKeySecret`, so a client cannot make up a key for a layout it was not given, or reuse one across users.

- By default the secret is random per process. When [several instances](deployment.md#several-instances) accept each other's keys, set it to at least 32 bytes. A shorter secret stops the app at startup. Generate one with `openssl rand -base64 32` and keep it out of source control:

  ```csharp
  builder.Services.AddNetjes(options =>
      options.SegmentKeySecret = builder.Configuration["Netjes:SegmentKeySecret"]);
  ```
- A layout loader binds only the route values of its own URL, and is skipped while they and the user stay the same. An access check on a route value deeper than the layout's URL therefore belongs in the page's loader, where it applies to requests for that page. Back and Forward can show a remembered page without a request or a new access check. [Data loading](data-loading.md) explains this.

## Page packages

A [page package's](page-packages.md) page actions and server actions get the same checks as the app's. Its server actions share one namespace with the app's, compared ignoring case. An app cannot map a second action under a package's name, or the other way round. The second one stops the app at startup, naming both.

Conventions on a package's mount, such as `RequireAuthorization()`, protect the package's own pages, loaders, actions and endpoints. They do not protect the app's pages under the prefix. The app protects those as before: with their loaders' conventions, `MapPages()`'s, or a layout loader above them.

- A layout loader above the mount protects the package's pages too.
- A package's layout loader with `RequireAuthorization()` protects the app's pages in its folder.
- The mount's conventions do not reach the package's layout loaders, which keep their own. An app page in a package's folder renders the package's layouts, and runs their loaders, for every visitor it lets in. A package therefore puts `RequireAuthorization()` on each layout loader whose props not every visitor may see.
- An unknown URL below the mount authorizes the layout loaders and the package's folders on the way before anything loads, under `MapPages()`'s authorization too. A visitor they refuse gets a 404 from the nearest not-found above, without the package's layouts. See [Protecting a mounted package](page-packages.md#protecting-a-mounted-package).

Every page payload names each mounted package and its URL for the request in `mounts`, public pages and 404s included. The client bundle's page module map holds the file ids of each package in `netjes({ packages })`, as it holds the app's. So `RequireAuthorization()` on a mount keeps the package's pages and their data from a visitor it refuses. It does not hide that the package is there or where: anyone can read its npm name and its prefix (`/back-office`). Keep a secret out of a prefix, as out of any URL.

## Hosts and HTTPS

- `AllowedHosts`: the template's `appsettings.json` allows any host (`*`). Its `appsettings.Development.json` allows only `localhost;127.0.0.1;[::1]`, so a page that rebinds its DNS name to your machine cannot reach the dev app. Pin `AllowedHosts` to your host names in production, because the output cache keys entries on the host and every made-up host would otherwise get entries of its own. Made-up query strings make entries too: name the query keys each cached page reads with `.CacheQueryKeys(...)`. See [caching](caching.md#query-strings-a-page-does-not-read).
- HSTS and HTTPS redirection are ASP.NET Core's. The template calls `UseHsts()` and `UseHttpsRedirection()` outside Development.
- Behind a proxy that terminates TLS, call `UseForwardedHeaders()` first, trusting only that proxy's network, so the app sees the original scheme, host and client address. [Deployment](deployment.md#proxies-and-base-paths) has an example.

## Errors and configuration

- Error pages show exception messages and stacks only in Development (`IncludeErrorDetails`). In production an `error.tsx` gets the status's reason phrase as `error.message`, marked with `error.withheld`, and no stack. A failed `Page.Defer` value goes to the browser with an empty message, and so does a server action's 5xx. The browser marks both as withheld.
- Everything in `Netjes:PublicConfig` is sent to the browser as it is. Never put a secret there.
- The generated file names the app's endpoints. `api` holds its JSON endpoints. `endpointUrl()` holds the method and route of each endpoint that has a key, including an endpoint the app maps only in Development, since the file is generated in Development.
  - The routes are one map in that file. Once any component calls `endpointUrl`, all of them reach the browser in the chunk that holds the file. Pages share that chunk, for example through the root layout, so every page loads it, including one that never calls `endpointUrl`.
  - While nothing calls `endpointUrl`, the build leaves the map out. `api` ships its keys the same way.
  - A route in the file is no easier to reach than one outside it. Authorization stays on the endpoint with `RequireAuthorization()`. See [Endpoint URLs](data-loading.md#endpoint-urls).
- Output-cached pages are served to every visitor. Keep per-visitor data out. See [caching](caching.md#shared-props-and-cookies).

## The development server

The Vite dev server binds to `localhost`. `NETJES_VITE_HOST=0.0.0.0` (in the environment of `npm run dev`) exposes it to the network, and with it the workspace. Expose it only on a network you trust. The template's development Compose file binds its ports to `127.0.0.1`.

The Vite plugin denies the backend's files to the dev server, on top of Vite's list (`.env` files, certificates, `.git`):

- Settings files, C# sources and build output, dev certificates and keys, SQLite databases and Compose files, all listed in the [Vite plugin reference](../reference/vite-plugin.md#the-dev-server).
- With page packages listed in `netjes({ packages })`, the dev server also reads each package's folder by its real path, wherever a workspace or `npm link` puts it. It denies the package's `bin/`, `obj/` and `dist/server/` folders, where a package linked from outside the workspace keeps its C# half's build output.

Anyone who can reach the port can read everything else under the workspace root (or your own `server.fs.allow`).
