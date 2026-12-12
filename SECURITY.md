# Security policy

## Supported versions

Netjes is at 0.0.x. Only the latest 0.0.x release gets security fixes. Upgrade to it before you report something you found in an older one. It covers the `netjes` npm package and the `Netjes` and `Netjes.Images.SkiaSharp` NuGet packages, which share one version.

## Reporting a vulnerability

Do not open a public issue, pull request or discussion for a vulnerability.

1. **Preferred:** use GitHub's private vulnerability reporting: <https://github.com/DennisVerhoeven/netjes/security/advisories/new>.
2. **Fallback:** e-mail dennis.verhoeven@proton.me.

Include:

- the Netjes version (npm and NuGet), the .NET SDK and Node.js versions, and the operating system;
- what you found and what an attacker gains from it;
- the smallest app or request sequence that shows it: a repository, a test, or `curl` commands;
- the configuration it needs, such as output caching, a CSP or a reverse proxy;
- anything you already know about a fix.

## What to expect

- An acknowledgement within a week.
- A first assessment after that, with questions if the report is unclear.
- Coordinated disclosure: we agree on a date with you, fix the issue in a new release and publish a GitHub security advisory. We credit you unless you prefer otherwise.

One person maintains Netjes in spare time. The time to a fix depends on severity and the size of the change. Reports about the defaults and about code that guards a trust boundary come first.

## Security model

These defaults tell a bug from a documented limit. The [security guide](docs/guides/security.md), the [options reference](docs/reference/options.md) and [docs/architecture.md](docs/architecture.md) have the details and the settings.

- **Server actions and page actions** require a valid antiforgery token and a same-origin request (`Origin` or `Sec-Fetch-Site`).
  - `Netjes:AllowedActionOrigins` adds origins.
  - `.DisableAntiforgery()` opts out, for a provider that posts back from its own site. On a page action it turns off both checks. On a server action it turns off the token check only.
  - A failed form never hands back fields that look like secrets (`Netjes:PrivateFormFields`).
- **Server action bodies** are limited to 1 MB by default (`Netjes:ActionBodySizeLimit`). Page actions keep the server's own limit.
- **Layout segment keys** let the client router skip layouts it already has. They are signed with HMAC-SHA256 using `Netjes:SegmentKeySecret`, so a client cannot make up a key for a segment it was not given. The secret is at least 32 bytes, and random per process unless you set one.
- **The Node sidecar** listens on the loopback interface only. Every request to it must carry a random token generated at app start. It does not start without one.
- **The output cache** (`CachePage`, and the same rules under any output-cache policy) keys page entries on the scheme, host, path and query string as sent. It also keys on document versus client payload, the layouts the client holds, and the client build.
  - Each query string as sent is an entry of its own, bounded by the output cache's `SizeLimit`. `.CacheQueryKeys(...)` keeps requests with other query keys, or with empty segments, out of the cache.
  - It does not store responses it cannot safely share: signed-in users, requests with an `Authorization` header, responses that set cookies, non-200 statuses and documents carrying a CSP nonce.
  - A cached page that reads request cookies is still stored and served to everyone. Netjes logs a warning.
  - Cached pages carry no antiforgery token, so forms fetch one first.
- **The image endpoint** accepts:
  - only configured widths and qualities;
  - local images from `public/` only;
  - remote images only from hosts you list: https only, listed ports only, public addresses only, no redirects, with a timeout;
  - SVG only when you turn it on, sandboxed.

  It caps the source size and, with the SkiaSharp processor, the pixel count. It bounds concurrency and queue length.
- **Security headers:**
  - `X-Content-Type-Options: nosniff` on every response through `UseNetjes()`: documents, client payloads, static files, the app's own endpoints and answers from the output cache. A response that middleware registered before `UseNetjes()` writes itself does not get it.
  - `Referrer-Policy: strict-origin-when-cross-origin` and a same-origin framing policy on rendered documents. Netjes skips either header when your app sets it.
  - With `frame-ancestors` in the Content-Security-Policy that goes out, documents carry the `X-Frame-Options` it implies instead: `SAMEORIGIN` when the list holds `'self'`, `*` or a scheme source, `DENY` otherwise.
  - `Cache-Control: no-store, private` on every page response the output cache does not store, for visitors and signed-in users alike, unless the page sets its own. The response that sets the antiforgery cookie carries ASP.NET Core's `no-cache, no-store` instead.
- **Content Security Policy** is opt-in. Set `Netjes:ContentSecurityPolicy` with `{nonce}`, and Netjes sends the header and puts a per-request nonce on the scripts and styles it renders. The policy goes out as written, in Development too. Netjes logs a warning, once per policy, when a document's policy, Netjes's own or the app's, refuses Netjes's bootstrap or module scripts, or in Development the dev server. See [what Netjes checks](docs/guides/security.md#what-netjes-checks).
- **Endpoint routes:** the generated file names each of the app's endpoints with an `endpointUrl` key, one mapped only in Development included. A route reaches the browser once a component calls `endpointUrl`. Authorization stays on the endpoint, so a route in the file is no easier to reach than one outside it. See [errors and configuration](docs/guides/security.md#errors-and-configuration).
- **Redirects and static export:**
  - `Page.Redirect` accepts relative and absolute http(s) URLs and rejects encoded schemes. Use `Page.LocalRedirect` for URLs taken from the request.
  - Static export does not follow redirects. It writes a redirect only when the page itself issued it and its target is site-relative or http(s).
  - Netjes's own 308 answers another spelling of a page's URL, or of `/robots.txt` and `/sitemap.xml`: another letter case (`Netjes:RedirectLiteralCase`, on by default) or a trailing slash (when `Netjes:TrailingSlash` is `Never`).
  - That 308 goes only to a `GET` or `HEAD` request and is built from the URL the client sent. It never sends a location that a browser could read as another site. A request whose location would be one is answered as sent instead.

Out of scope are vulnerabilities in your own loaders and actions, in a reverse proxy or CDN in front of the app, and in a dependency. Report a dependency's vulnerability upstream, and tell us if Netjes should pin it or work around it.
