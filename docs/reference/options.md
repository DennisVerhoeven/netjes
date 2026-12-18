# Options

Every setting of the Netjes NuGet packages: `NetjesOptions`, its nested image and security-header options, the options set in code only, `Netjes:PublicConfig`, the environment variables and the MSBuild properties of `build/Netjes.targets`. The guides say when to use each. The Vite plugin's options are in the [Vite plugin reference](vite-plugin.md), the CLI's in the [CLI reference](cli.md).

## Where options come from

`AddNetjes()` binds `NetjesOptions` from the `Netjes` configuration section, so any ASP.NET Core configuration source sets them. Then it runs your delegate, which wins:

```csharp
builder.Services.AddNetjes(options =>
{
    options.SidecarProcesses = 4;
    options.ContentSecurityPolicy = "script-src 'nonce-{nonce}' 'strict-dynamic'; object-src 'none'; base-uri 'self'";
});
```

```json
{
  "Netjes": {
    "SidecarProcesses": 4,
    "RenderTimeout": "00:00:20",
    "Images": { "RemoteHosts": ["images.example.com"] },
    "SecurityHeaders": { "DraftFrameAncestors": ["https://cms.example"] }
  }
}
```

The key of a property is `Netjes:<Name>`. A nested property is `Netjes:Images:<Name>` or `Netjes:SecurityHeaders:<Name>`. In environment variables the separator is a double underscore: `Netjes__SidecarProcesses=4`, `Netjes__Images__RemoteHosts__0=images.example.com`. Durations are written `hh:mm:ss`.

- Configuration adds list items to what a list holds. The delegate replaces the list. Configured `PrivateFormFields` join the default words.
- `Images:Widths` and `Images:Qualities` get their defaults only when nothing set them, so configured values replace those.

## NetjesOptions

### Files and mode

| Option | Type | Default | What it does |
|---|---|---|---|
| `Root` | `string?` | the content root | The folder that holds `package.json`, `vite.config.ts` and `app/`, relative to the content root. |
| `AppDirectory` | `string` | `app` | The folder of page files, relative to `Root`. Must match the Vite plugin's `appDir`. |
| `DistDirectory` | `string` | `dist` | The build output, relative to `Root`. It holds `client/` (Vite's manifest is in `client/.vite/`) and `server/`. |
| `PublicDirectory` | `string` | `public` | Static files, relative to `Root`. Development serves them as they are. In production Vite has copied them into the client build. |
| `Mode` | `NetjesMode?` | `Development` in the Development environment, else `Production` | `Development` compiles pages on demand with the Vite dev server and reads routes from the files in `app/`. `Production` serves the build in `dist/` and reads routes from its manifest. |
| `TypesFile` | `string?` | `generated/netjes.ts` | The generated TypeScript, relative to `Root`. `netjes generate` writes it. At startup Netjes rewrites it when it changed and `Mode` is `Development`, in any environment, including a test host's `Testing`. `null` (in code) turns generation off, including the page packages' files that mounts write (`WriteTypes`). |

### Routing

| Option | Type | Default | What it does |
|---|---|---|---|
| `RedirectLiteralCase` | `bool` | `true` | Redirects a page's URL in another case to the file's spelling of its literal segments. `false` answers every case, as ASP.NET Core routing does. |
| `TrailingSlash` | `TrailingSlash` | `Ignore` | `Ignore` answers `/about` and `/about/` alike. `Never` answers a `GET` or `HEAD` for `/about/` with a 308 to `/about`. Set it with `Netjes:TrailingSlash=Never`. |

`RedirectLiteralCase`, for `app/about/page.tsx`:

- A `GET` or `HEAD` for `/About` answers 308 with `/about`. A client navigation gets a redirect payload.
- The `/robots.txt` and `/sitemap.xml` that `MapRobotsTxt` and `MapSitemap` serve redirect the same way.
- Route values, the query string and the base path stay as sent. Under `TrailingSlash.Ignore`, so does a trailing slash.
- Only the URL the client sent is redirected. A rewritten or re-executed request is not, and neither is any request on TestServer.

See [One URL per page](../guides/routing.md#one-url-per-page).

`TrailingSlash.Never` redirects the same requests, whether `RedirectLiteralCase` is on or off. A catch-all's value loses its last slash, and `/` stays.

### Rendering and the sidecar

| Option | Type | Default | What it does |
|---|---|---|---|
| `NodeExecutable` | `string` | `node` | The Node.js executable that runs the sidecar processes. When it cannot be started, the app logs one line that names this setting and exits with code 1. |
| `SidecarScript` | `string?` | the `netjes` package's `sidecar/server.mjs` in development (found in `node_modules` here or above), `dist/server/netjes-sidecar.mjs` in production | The sidecar script, relative to `Root`. When it is missing, the app logs one line and exits with code 1. The line says to run `npm install` (development) or `npm run build` (production). |
| `SidecarProcesses` | `int` | `1` | How many Node processes render pages in production. Development always runs one. A value below 1 stops the app at startup. See [rendering](../guides/rendering-and-streaming.md#the-sidecar-pool). |
| `ViteDevPort` | `int` | `5173` | The Vite dev server's port in development. If the port is taken, the dev server waits up to 5 seconds. The app that `dotnet watch` restarted lets go of it as it begins to stop. If it is still taken after that, for example by another app's Vite dev server, the app logs one line naming the port and this setting, and exits with code 1. |
| `StartupTimeout` | `TimeSpan` | 60 s | How long the sidecar processes get to report ready at startup. Past it the app does not start. |
| `RenderTimeout` | `TimeSpan` | 15 s | How long a render may take to produce the shell of a streamed document: everything outside Suspense boundaries that are still waiting. A render also waits this long for a restarting process, but a complete document waits up to `StreamTimeout`. In production a health ping waits this long for an answer, and never under 5 seconds. See [rendering](../guides/rendering-and-streaming.md#restarts). |
| `StreamTimeout` | `TimeSpan` | 60 s | How long a whole document may take, Suspense boundaries and `Page.Defer` values included. A deferred value not there by then fails. Complete documents (crawlers, `StreamDocuments = false`, export) wait up to this long. |
| `InstantLoading` | `bool` | `true` | Shows a matching loading component after 100 ms on client navigations. Disabling it also disables navigation responses in parts. |
| `StreamDocuments` | `bool` | `true` | Streams documents: the shell first, with fallbacks for what is still waiting, then the rest as it is ready. `false` sends every document complete. |
| `CrawlerUserAgents` | `string` | a regular expression matching search engine bots, social previews, validators and Lighthouse | A regular expression matched against the `User-Agent`, ignoring case. Matching requests get complete documents. |
| `ClientRenderFallback` | `bool` | `true` | In production, a document request that finds no sidecar process ready gets a shell that .NET writes, and the browser renders the page. `false` waits for a restart, and shows the error page if none comes in time. See [rendering](../guides/rendering-and-streaming.md#when-no-sidecar-is-ready). |
| `SiteUrl` | `Uri?` | none | The site's public URL, such as `https://blog.example`. Relative metadata URLs resolve against it, under the base path. That covers the canonical and alternate URLs, `og:url`, and the Open Graph and Twitter images. `MapSitemap()` and `MapRobotsTxt()` use it when given no URL. It must be an absolute `http` or `https` URL without a query, a fragment or credentials, or the app stops at startup. Netjes never takes it from the request. See [The metadata base](../guides/metadata.md#the-metadata-base). |
| `Lang` | `string` | `en` | The `lang` attribute of `<html>`. With `AddNetjesLocalization` the request's locale is used instead. A loader's `PageMetadata.Lang` wins over both for its pages ([The `lang` attribute](../guides/metadata.md#the-lang-attribute)). |
| `IncludeErrorDetails` | `bool?` | `true` in the Development environment, else `false` | Shows exception messages and stacks in error pages and in the messages of failed actions and deferred values. Without them the message stays on the server, and the response carries a stand-in with `withheld` true. The stand-in is the status's reason phrase on an error page, `Something went wrong` for a deferred value, and Netjes's own message for a server action call. See [`ErrorPageProps`](react-api.md#errorpageprops). One case differs: a 4xx from a server action call made by the client, such as a `BadHttpRequestException`, always sends its message. |

`SidecarScript`:

- A script of your own must answer `GET /health` with any status, without reading a request body. The default script does.
- In production Netjes sends `GET /health` to a process that has answered no render for 5 seconds. It kills and restarts a process that gives no answer within the `RenderTimeout` wait.
- In development Netjes writes the line `stopping` on the script's stdin when the app begins to stop. The default script takes it as the moment to let go of the Vite dev server's port. A script of your own can leave stdin unread.

### Actions and forms

| Option | Type | Default | What it does |
|---|---|---|---|
| `AllowedActionOrigins` | `IReadOnlyList<string>` | none | Origins besides the request's own host that may call server actions and post to page actions, such as `https://shop.example`. A request the browser marks `Sec-Fetch-Site: cross-site` is refused whatever its origin. Configure forwarded headers so the app sees its public host. |
| `ActionBodySizeLimit` | `long?` | `1048576` (1 MB) | The largest request body a server action (`MapAction`) accepts, in bytes. Larger ones get 413. It lowers the server's own limit and never raises it. `null` (or an empty value in configuration) leaves the server's limit. Page actions keep the server's limit. An action with its own `[RequestSizeLimit]` or `[DisableRequestSizeLimit]` uses that. |
| `PrivateFormFields` | `IReadOnlyList<string>` | `password`, `passwd`, `pwd`, `pass`, `pw`, `passcode`, `passphrase`, `secret`, `token`, `apikey`, `privatekey`, `credential`, `pin`, `otp`, `totp`, `mfa`, `recovery`, `cvc`, `cvv`, `csc`, `cc`, `card`, `iban`, `ssn`, `bsn` | Words that mark a form field as private, so a failed action never hands its value back. Matching ignores case. Words of five letters or more match anywhere in a name. Shorter words match as a word of the name or at a word's start or end. Configuration adds words to this list. The delegate replaces it. See [what a failed post hands back](../guides/actions-and-forms.md#what-a-failed-post-hands-back). |
| `NoReloadCookies` | `IReadOnlyList<string>` | none | Names of cookies an action may set or delete without the client router forgetting its pages. See below. |

`NoReloadCookies`:

- A client call whose response writes only these cookies, or these and the antiforgery cookie, is not marked `X-Netjes-Cookies: changed`. The router keeps its pages, and no tab loads the page again.
- Use it for a cookie that changes nothing another page shows, such as a cart's. Names are compared with their case.
- A name that ends in `*` is a prefix. `.app.cart.*` covers every cookie whose name starts with `.app.cart.`, such as one per store.
- A bare `*`, a prefix with nothing before the `*`, a `*` anywhere but at the end and an empty name stop the app at startup with an `OptionsValidationException`.
- The cookie of every cookie authentication scheme counts as a change whatever the list says, even named or covered by a prefix, in any case. Signing in or out always reloads.

See [cookies that change nothing on screen](../guides/actions-and-forms.md#cookies-that-change-nothing-on-screen).

### Security

| Option | Type | Default | What it does |
|---|---|---|---|
| `ContentSecurityPolicy` | `string?` | `null`: no policy | A Content-Security-Policy for documents. The app's own header wins. See [security](../guides/security.md#content-security-policy) and below. |
| `SecurityHeaders` | `NetjesSecurityHeaderOptions` | below | The headers Netjes adds. See below. |
| `SegmentKeySecret` | `string?` | random per process | The secret that signs layout keys, at least 32 bytes of UTF-8; shorter stops the app at startup. Set the same value on every instance so they accept each other's keys and share cached payloads that reuse layouts. See [deployment](../guides/deployment.md#the-segment-key-secret). |

`ContentSecurityPolicy`:

- With `{nonce}` in the policy, each document gets a nonce in its place and on everything Netjes renders. Such a document is never output-cached.
- Without `{nonce}` (a hash-based policy), no nonce is made and pages can be cached, but they must not stream. The policy's `script-src` must list the hashes of Netjes's inline scripts: `$"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}"`.
- When the policy has no `frame-ancestors`, Netjes adds `frame-ancestors 'self'`, with the `SecurityHeaders.DraftFrameAncestors` sites in draft mode. It does not when the app sent `X-Frame-Options` or `SecurityHeaders.Enabled` is false.
- The policy goes out as written in every environment. In Development it must also allow the Vite dev server's scripts, its socket, the styles inlined there, and the images and fonts it serves ([in development](../guides/security.md#in-development)).
- When a document's policy, this one or the app's own, refuses what the document needs, Netjes logs a warning once per policy ([what Netjes checks](../guides/security.md#what-netjes-checks)).

### Caching, drafts and telemetry

| Option | Type | Default | What it does |
|---|---|---|---|
| `DraftModeDuration` | `TimeSpan` | 1 hour | How long `IDraftMode.Enable()` keeps draft mode on. |
| `CollectWebVitals` | `bool` | `false` | Accept Core Web Vitals from `<WebVitals />` at `/_netjes/vitals` (mapped by `MapPages()`) and record them as `netjes.web_vitals.*` histograms. |

### Images

| Option | Type | Default | What it does |
|---|---|---|---|
| `Images` | `NetjesImageOptions` | below | The `<Image>` endpoint. |

### Shared props (code only)

| Member | Type | What it does |
|---|---|---|
| `UseSharedProps<T>(Func<HttpContext, ValueTask<T>> factory)` | method, returns the options | Props for every page and layout, read with `useSharedProps(sharedProps)`, and typed as `sharedProps` in the generated file. |
| `SharedProps` | `Func<HttpContext, ValueTask<object?>>?` | The same, untyped: the generated file does not know their shape. Setting it clears `SharedPropsType`. |
| `SharedPropsType` | `Type?` (read-only) | The type `UseSharedProps<T>` was called with; `null` when untyped. |

Output-cached pages store shared props with the page, so they must not depend on cookies or other per-visitor state; see [caching](../guides/caching.md#shared-props-and-cookies).

## NetjesImageOptions (`Netjes:Images`)

| Option | Type | Default | What it does |
|---|---|---|---|
| `Widths` | `int[]` | Next.js's device and image sizes: 16, 32, 48, 64, 96, 128, 256, 384, 640, 750, 828, 1080, 1200, 1920, 2048, 3840 | The only widths the endpoint produces. `<Image>` builds its `srcset` from them. Configured widths replace the defaults. |
| `Qualities` | `int[]` | `[75]` | The qualities the endpoint accepts besides `DefaultQuality`. `<Image quality>` rounds to the nearest. Configured ones replace the default. |
| `DefaultQuality` | `int` | `75` | The quality when a request names none. |
| `Aspects` | `string[]` | none | The only aspect cuts the endpoint and transformer accept, such as `16:9`, `4:5` or `1.91:1`. When set, `ar` must match an entry exactly, including on a cache hit. |
| `RemoteHosts` | `string[]` | none | Hosts remote images may come from: `images.example.com`, or `*.example.com` for its subdomains. No other host is fetched. |
| `RemoteRequireHttps` | `bool` | `true` | Fetch remote images over https only. |
| `RemotePorts` | `int[]` | none | Ports remote images may come from besides the scheme's default. |
| `RemoteTimeout` | `TimeSpan` | 10 s | How long fetching a remote image takes at most, headers and body together. Past it the endpoint answers 504. |
| `SourceTimeout` | `TimeSpan` | 10 s | Separate deadlines for registered-source metadata and for stream I/O. Each includes the wait for its slot. Stream I/O includes disposal. A source must honor cancellation. The optimizer answers 504 on timeout. |
| `MaxSourceBytes` | `long` | `20971520` (20 MB) | The largest source image read, including registered public sources and inputs to the transformer. |
| `MaxConcurrency` | `int` | one per CPU | How many images are processed at once. This includes reads for local files. |
| `MaxRemoteFetches` | `int` | `16` | How many remote images are fetched at once, in slots of their own, kept until the image is processed. |
| `MaxSourceFetches` | `int` | `16` | How many registered-source metadata lookups run at once, and separately how many streams. A source holds a slot through cleanup, even after a timeout or disconnect. A stream also holds its slot through processing, which bounds buffered images. |
| `MaxQueue` | `int` | `1000` | How many requests wait for a slot in each pool. Beyond that, the optimizer answers 503 with `Retry-After`. |
| `CacheDuration` | `TimeSpan` | 7 days | How long the output cache keeps an optimized image. Browsers keep local files and remote images for the same time. Copies from registered public sources must revalidate. |
| `AllowSvg` | `bool` | `false` | Let the public optimizer serve SVG files unprocessed and sandboxed. The private transformer always rejects SVG inputs. |
| `Path` | `string` | `/_netjes/image` | The endpoint's path, used with one leading slash and none trailing. Other spellings of it are refused. |

The [images guide](../guides/images.md) explains the limits and their memory cost.

## NetjesSecurityHeaderOptions (`Netjes:SecurityHeaders`)

| Option | Type | Default | What it does |
|---|---|---|---|
| `Enabled` | `bool` | `true` | Adds `X-Content-Type-Options: nosniff` to every response that passes through `UseNetjes()`. Adds `Referrer-Policy: strict-origin-when-cross-origin` and framing headers to documents. Each is skipped when the app set it. `false` adds none. The image endpoint keeps its own `nosniff` and sandboxing policy. |
| `DraftFrameAncestors` | `string[]` | none | Sites that may frame pages in draft mode, such as a CMS's preview. Each is one CSP source, like `https://cms.example` or `https://*.cms.example`. Anything else stops the app at startup. Ignored when the app sends its own `X-Frame-Options` or `Content-Security-Policy`, or has `frame-ancestors` in `ContentSecurityPolicy`. |

Framing is same-origin: `X-Frame-Options: SAMEORIGIN`, and `frame-ancestors 'self'` in Netjes's policy. When a policy that goes out has `frame-ancestors`, documents get the `X-Frame-Options` it implies instead, `DENY` or `SAMEORIGIN`. An app that sends `X-Frame-Options` keeps its own. See [security](../guides/security.md#security-headers).

## Options set in code only

These are not bound from configuration.

### NetjesLocalizationOptions

`services.AddNetjesLocalization(options => ...)`:

| Option | Type | Default | What it does |
|---|---|---|---|
| `SupportedCultures` | `string[]` | `["en"]` | The locales, by culture name. The first is the default. A name matches only that exact culture. |
| `RouteParameter` | `string` | `lang` | The route parameter that holds the locale: `app/[lang]/...`. |
| `PrefixDefaultLocale` | `bool` | `true` | Whether the URL holds the default locale (`/en/about`). `false` puts its pages at `/about`, served through the pages' own loaders, actions and authorization, and redirects `/en/about` to `/about` permanently. A page outside `[lang]` at such a URL stops startup. See [The default locale without a prefix](../guides/routing.md#the-default-locale-without-a-prefix). |
| `Alternates` | `bool` | `true` | Generates locale alternates for localized pages and the sitemap. `false` turns them off. Either way, the sitemap and export include the locale URLs that route to the intended page pattern. See [Alternate locale URLs](../guides/routing.md#alternate-locale-urls). |
| `LocaleCookie` | `string?` | `null` | The cookie that holds the visitor's chosen culture. `MapLocaleRedirect` follows it ahead of `Accept-Language` for a URL without a locale. Netjes reads it and never sets it. `null` reads none ([The locale redirect](../guides/routing.md#the-locale-redirect)). |

### SkiaImageOptions

`services.AddNetjesSkiaImages(options => ...)`, from `Netjes.Images.SkiaSharp`:

| Option | Type | Default | What it does |
|---|---|---|---|
| `MaxPixels` | `long` | `40000000` | Images whose header declares more pixels are refused before decoding. At the default, an image decodes to about 160 MB. |
| `MaxConcurrency` | `int` | one per CPU | How many images are decoded and encoded at once. The rest wait. `Netjes:Images:MaxConcurrency` limits the whole endpoint, reading included. |

## Netjes:PublicConfig

A configuration section sent to the browser with the first document, read with `usePublicConfig(schema)`. It works like Next.js's `NEXT_PUBLIC_` variables, but at runtime, so one build runs in every environment. Everything in it is public.

- Keys follow the app's JSON naming policy (camelCase by default).
- Values are strings, because configuration has no other type. Use coercing schemas.
- Numbered keys become arrays.

See [data loading](../guides/data-loading.md).

```json
{ "Netjes": { "PublicConfig": { "ApiBase": "https://api.example.com", "Features": { "Search": "true" } } } }
```

## Environment variables

| Variable | Read by | What it does |
|---|---|---|
| `NETJES_COMMAND`, `NETJES_OUTPUT`, `NETJES_CHECK` | the app | The `netjes` CLI sets them to run the app once for `generate`, `routes` or `export`. Read only from the process environment, never from other configuration. |
| `NETJES_VITE_HOST` | the sidecar, in development | The Vite dev server's host. Unset, it listens on `localhost`. `0.0.0.0` exposes it to the network (see [security](../guides/security.md#the-development-server)). |
| `NETJES_VITE_ORIGIN` | the sidecar, in development | The origin browsers load modules from, when it is not `http://localhost:<ViteDevPort>`: in a container or on a remote machine, for example. |
| `NETJES_TOKEN` | the sidecar | The token every request to it must carry. Netjes sets it. Set it yourself only to run `sidecar/server.mjs` by hand. |
| `DOTNET_USE_POLLING_FILE_WATCHER` | ASP.NET Core | In development, polls `app/` every four seconds instead of using file system events. The template's development image sets it. |

Netjes passes the sidecar the rest: mode, root, ports and timeouts.

## MSBuild properties

Set these in the app's project file. The Netjes package imports `build/Netjes.targets` into the project, and it reads them.

| Property | Default | What it does |
|---|---|---|
| `NetjesRoot` | the project's folder | Where `package.json` and `dist/` are. |
| `NetjesBuildCommand` | `npm run build` | The client build that `dotnet publish` runs. |
| `NetjesSkipClientBuild` | unset | `true` publishes the `dist/` that is already there instead of building it. |

The targets also:

- Keep `node_modules/`, `dist/`, `test-results/` and `playwright-report/` out of the project's items.
- Keep `publish/` out of its content. C# in it still compiles.
- Keep `package.json`, `package-lock.json`, `tsconfig.json` and `tsconfig.*.json` next to the project file out of the output.
- Add `using Netjes;` when implicit usings are on.

To copy one of those files anyway, set `CopyToOutputDirectory` and `CopyToPublishDirectory` with a `<Content Update="..." />` in a `Directory.Build.targets` next to the project file. The same item in the project file has no effect: MSBuild imports the package's targets after the project file's body. See [deployment](../guides/deployment.md#build-and-publish).
