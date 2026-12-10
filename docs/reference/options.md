# Options

This page lists every setting of the Netjes NuGet packages: each `NetjesOptions` property with its configuration key, type, default and effect, the nested image and security-header options, the options that are set in code only, the `Netjes:PublicConfig` section, the environment variables Netjes reads, and the MSBuild properties of `build/Netjes.targets`. It is a reference for app developers; the guides explain when to use each. The Vite plugin's options are in the [Vite plugin reference](vite-plugin.md), the CLI's in the [CLI reference](cli.md).

## Where options come from

`AddNetjes()` binds `NetjesOptions` from the `Netjes` configuration section, so every ASP.NET Core configuration source can set them, and then runs the delegate you pass, which wins:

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

The key of a property is `Netjes:<Name>`, and of a nested one `Netjes:Images:<Name>` or `Netjes:SecurityHeaders:<Name>`. In environment variables the separator is a double underscore (`Netjes__SidecarProcesses=4`, `Netjes__Images__RemoteHosts__0=images.example.com`). Durations are written `hh:mm:ss`.

Configuration adds list items to what a list holds already, while the delegate replaces the list. So configured `PrivateFormFields` are added to the default words. `Images:Widths` and `Images:Qualities` get their defaults only when nothing set them, so configured values replace those.

## NetjesOptions

### Files and mode

| Option | Type | Default | What it does |
|---|---|---|---|
| `Root` | `string?` | the content root | The folder that holds `package.json`, `vite.config.ts` and `app/`. Relative to the content root. |
| `AppDirectory` | `string` | `app` | The folder of page files, relative to `Root`. Must match the Vite plugin's `appDir`. |
| `DistDirectory` | `string` | `dist` | Where the build is, relative to `Root`: `client/` (with Vite's manifest in `client/.vite/`) and `server/`. |
| `PublicDirectory` | `string` | `public` | Static files served as they are in development, relative to `Root`. In production Vite has copied them into the client build. |
| `Mode` | `NetjesMode?` | `Development` in the Development environment, else `Production` | `Development` compiles pages on demand with the Vite dev server and reads the routes from the files in `app/`; `Production` serves the build in `dist/` and reads the routes from its manifest. |
| `TypesFile` | `string?` | `generated/netjes.ts` | The generated TypeScript, relative to `Root`. Written at startup when it changed and `Mode` is `Development`, in any environment, a test host's `Testing` included, and by `netjes generate`. `null` (in code) turns generation off, for the page packages' files that mounts write (`WriteTypes`) too. |

### Routing

| Option | Type | Default | What it does |
|---|---|---|---|
| `RedirectLiteralCase` | `bool` | `true` | A `GET` or `HEAD` for a page in another case of the literal segments its file names (`/About` for `app/about/page.tsx`) answers 308 with the file's spelling (`/about`); a client navigation gets a redirect payload. So do the `/robots.txt` and `/sitemap.xml` that `MapRobotsTxt` and `MapSitemap` serve, in another case of their literal segments. Route values, the query string, the base path and, under `TrailingSlash.Ignore`, a trailing slash stay as they were sent. Only the URL the client sent is redirected: not a rewritten or re-executed request, nor any on TestServer. `false` answers every case, as ASP.NET Core routing does. See [One URL per page](../guides/routing.md#one-url-per-page). |
| `TrailingSlash` | `TrailingSlash` | `Ignore` | `Ignore` answers `/about` and `/about/` alike. `Never` answers a `GET` or `HEAD` for `/about/` with a 308 to `/about`, for the same kinds of requests as `RedirectLiteralCase` (the URL the client sent, for a page or for the `/robots.txt` and `/sitemap.xml` that `MapRobotsTxt` and `MapSitemap` serve), whether `RedirectLiteralCase` is on or off; a catch-all's value loses its last slash, and `/` stays. Set it in configuration as `Netjes:TrailingSlash=Never`. |

### Rendering and the sidecar

| Option | Type | Default | What it does |
|---|---|---|---|
| `NodeExecutable` | `string` | `node` | The Node.js executable that runs the sidecar processes. When it cannot be started, the app logs that in one line, naming this setting, and stops with exit code 1. |
| `SidecarScript` | `string?` | the `netjes` package's `sidecar/server.mjs` in development (found in `node_modules` here or above), `dist/server/netjes-sidecar.mjs` in production | The sidecar script. Relative to `Root`. When it is not there, the app says to run `npm install` (development) or `npm run build` (production), in one line, and stops with exit code 1. A script of your own must answer `GET /health`, with any status and without reading a request body: in production Netjes sends it to a process that has answered no render for 5 seconds, and restarts one that gives no answer (see `RenderTimeout`). The default script answers it. In development Netjes also writes the line `stopping` on the script's stdin when the app begins to stop, which the default script takes as the moment to let go of the Vite dev server's port; a script of your own can leave it unread. |
| `SidecarProcesses` | `int` | `1` | How many Node processes render pages in production. Development always runs one. Less than 1 stops the app at startup. See [rendering](../guides/rendering-and-streaming.md#the-sidecar-pool). |
| `ViteDevPort` | `int` | `5173` | The Vite dev server's port in development. When something else has it, the dev server waits up to 5 seconds for it, for the app before it that `dotnet watch` restarted, which lets go of it as it begins to stop. When something still has it then, such as another app's Vite dev server, the app logs that in one line, naming the port and this setting, and stops with exit code 1. |
| `StartupTimeout` | `TimeSpan` | 60 s | How long the sidecar processes may take to report ready at startup; past it the app does not start. |
| `RenderTimeout` | `TimeSpan` | 15 s | How long a render may take to produce the shell of a streamed document (everything outside Suspense boundaries that are still waiting). Also how long a render waits for a restarting process; a complete document waits up to `StreamTimeout`. In production also how long a health ping waits for an answer, and never less than 5 seconds: a process that answers nothing in that time is killed and restarted. See [rendering](../guides/rendering-and-streaming.md#restarts). |
| `StreamTimeout` | `TimeSpan` | 60 s | How long a whole document may take, Suspense boundaries and `Page.Defer` values included; a deferred value not there by then fails. Complete documents (crawlers, `StreamDocuments = false`, export) wait up to this long. |
| `StreamDocuments` | `bool` | `true` | Stream documents: the shell first, with fallbacks for what is still waiting, the rest as it is ready. `false` sends every document complete. |
| `CrawlerUserAgents` | `string` | a regular expression matching search engine bots, social previews, validators and Lighthouse | A regular expression, matched without regard to case against the `User-Agent`; matching requests get complete documents. |
| `ClientRenderFallback` | `bool` | `true` | In production, a document request that finds no sidecar process ready is answered with a shell .NET writes, and the browser renders the page. `false` waits for a restart and shows the error page if none comes in time. See [rendering](../guides/rendering-and-streaming.md#when-no-sidecar-is-ready). |
| `SiteUrl` | `Uri?` | none | The site's public URL, such as `https://blog.example`: the metadata base that relative metadata URLs (the canonical and alternate URLs, `og:url`, the Open Graph and Twitter images) resolve against, under the base path, and the URL of `MapSitemap()` and `MapRobotsTxt()` without one. An absolute `http` or `https` URL without a query, a fragment or credentials; another value stops the app at startup. Never taken from the request ([The metadata base](../guides/metadata.md#the-metadata-base)). |
| `Lang` | `string` | `en` | The `lang` attribute of `<html>`. With `AddNetjesLocalization` the request's locale is used instead, and a loader's `PageMetadata.Lang` wins over both for its pages ([The `lang` attribute](../guides/metadata.md#the-lang-attribute)). |
| `IncludeErrorDetails` | `bool?` | `true` in the Development environment, else `false` | Show exception messages and stacks in error pages and in failed actions' and deferred values' messages. Without them, an exception's message stays on the server: an error page gets the status's reason phrase, a failed deferred value `Something went wrong` and a server action call Netjes's own message, each with `withheld` true ([`ErrorPageProps`](react-api.md#errorpageprops)). The one case that differs is a 4xx from a server action call made by the client, such as a `BadHttpRequestException`, whose message is always sent. |

### Actions and forms

| Option | Type | Default | What it does |
|---|---|---|---|
| `AllowedActionOrigins` | `IReadOnlyList<string>` | none | Origins besides the request's own host that may call server actions and post to page actions, such as `https://shop.example`. A request the browser marks `Sec-Fetch-Site: cross-site` is refused whatever its origin. Prefer forwarded headers, so the app sees its public host. |
| `ActionBodySizeLimit` | `long?` | `1048576` (1 MB) | The largest request body a server action (`MapAction`) accepts, in bytes; larger ones get 413. It only lowers the server's own limit, never raises it. `null` (or an empty value in configuration) leaves the server's limit. Page actions keep the server's limit. An action with its own `[RequestSizeLimit]` or `[DisableRequestSizeLimit]` uses that. |
| `PrivateFormFields` | `IReadOnlyList<string>` | `password`, `passwd`, `pwd`, `pass`, `pw`, `passcode`, `passphrase`, `secret`, `token`, `apikey`, `privatekey`, `credential`, `pin`, `otp`, `totp`, `mfa`, `recovery`, `cvc`, `cvv`, `csc`, `cc`, `card`, `iban`, `ssn`, `bsn` | Words that mark a form field as private: a failed action never hands its value back. Compared without regard to case; words of five letters or more match anywhere in a name, shorter ones as a word of it or at a word's start or end. Configuration adds words to this list; the delegate replaces it. See [what a failed post hands back](../guides/actions-and-forms.md#what-a-failed-post-hands-back). |
| `NoReloadCookies` | `IReadOnlyList<string>` | none | Names of cookies an action may set or delete without making the client router forget its pages and load the page again in every tab: a client call whose response writes only these, or these and the antiforgery cookie, is not marked `X-Netjes-Cookies: changed`. For a cookie that changes nothing another page shows, such as a cart's. Compared with their case. A name that ends in `*` is a prefix: `.app.cart.*` covers every cookie whose name starts with `.app.cart.`, such as one per store. A bare `*`, a prefix with nothing before the `*`, a `*` anywhere but at the end and an empty name stop the app at startup with an `OptionsValidationException`. The cookie of every cookie authentication scheme counts whatever the list says, named or covered by a prefix, compared in any case, so signing in or out always reloads. See [cookies that change nothing on screen](../guides/actions-and-forms.md#cookies-that-change-nothing-on-screen). |

### Security

| Option | Type | Default | What it does |
|---|---|---|---|
| `ContentSecurityPolicy` | `string?` | `null`: no policy | A Content-Security-Policy for documents. With `{nonce}`, each document gets a nonce in its place and on everything Netjes renders, and is never output-cached. Without it (hash-based), no nonce is made and pages can be cached, but must not stream, and the policy's `script-src` must list the hashes of Netjes's inline scripts: `$"script-src 'self' {NetjesContentSecurityPolicy.ScriptHashes}"`. When the policy has no `frame-ancestors`, Netjes adds `frame-ancestors 'self'`, with the `SecurityHeaders.DraftFrameAncestors` sites in draft mode, unless the app sent `X-Frame-Options` or `SecurityHeaders.Enabled` is false. Not sent when the app set the header itself. It goes out as written in every environment, so in Development it also has to allow the Vite dev server's scripts, its socket, the styles inlined there, and the images and fonts it serves ([in development](../guides/security.md#in-development)). When the policy on a document, this one or the app's own, refuses what the document needs, Netjes logs a warning once per policy ([what Netjes checks](../guides/security.md#what-netjes-checks)). See [security](../guides/security.md#content-security-policy). |
| `SecurityHeaders` | `NetjesSecurityHeaderOptions` | below | The headers Netjes adds: `nosniff` to every response through `UseNetjes()`, the rest to documents. |
| `SegmentKeySecret` | `string?` | random per process | The secret that signs layout keys, at least 32 bytes of UTF-8 (shorter stops the app at startup). Set the same value on every instance so they accept each other's keys and share cached payloads that reuse layouts. See [deployment](../guides/deployment.md#the-segment-key-secret). |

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

Output-cached pages store the shared props with the page, so they must not depend on cookies or other per-visitor state; see [caching](../guides/caching.md#shared-props-and-cookies).

## NetjesImageOptions (`Netjes:Images`)

| Option | Type | Default | What it does |
|---|---|---|---|
| `Widths` | `int[]` | Next.js's device and image sizes: 16, 32, 48, 64, 96, 128, 256, 384, 640, 750, 828, 1080, 1200, 1920, 2048, 3840 | The only widths the endpoint produces; `<Image>` builds its `srcset` from them. Configured widths replace the defaults. |
| `Qualities` | `int[]` | `[75]` | The qualities the endpoint accepts besides `DefaultQuality`; `<Image quality>` rounds to the nearest. Configured ones replace the default. |
| `DefaultQuality` | `int` | `75` | The quality when a request names none. |
| `Aspects` | `string[]` | none | The only aspect cuts the endpoint and transformer accept, such as `16:9`, `4:5` or `1.91:1`. If present, `ar` must match an entry exactly, including on a cache hit. |
| `RemoteHosts` | `string[]` | none | Hosts remote images may come from: `images.example.com`, or `*.example.com` for its subdomains. Nothing else is fetched. |
| `RemoteRequireHttps` | `bool` | `true` | Fetch remote images over https only. |
| `RemotePorts` | `int[]` | none | Ports remote images may come from besides the scheme's default. |
| `RemoteTimeout` | `TimeSpan` | 10 s | How long fetching a remote image may take, headers and body together; past it, 504. |
| `SourceTimeout` | `TimeSpan` | 10 s | Separate deadlines for registered-source metadata and stream I/O, each including the wait for its slot. Stream I/O includes disposal. A source must honor cancellation. The optimizer answers 504 on timeout. |
| `MaxSourceBytes` | `long` | `20971520` (20 MB) | The largest source image read, including registered public sources and inputs to the transformer. |
| `MaxConcurrency` | `int` | one per CPU | How many images are processed at once. This includes reads for local files. |
| `MaxRemoteFetches` | `int` | `16` | How many remote images are fetched at once, in slots of their own, kept until the image is processed. |
| `MaxSourceFetches` | `int` | `16` | How many registered-source metadata lookups and, separately, how many streams may run at once. A source holds a slot through cleanup, including after a timeout or disconnect. A stream also holds its slot through processing to bound buffered images. |
| `MaxQueue` | `int` | `1000` | How many requests may wait for a slot in each pool. Beyond that limit, the optimizer answers 503 with `Retry-After`. |
| `CacheDuration` | `TimeSpan` | 7 days | How long the output cache keeps an optimized image. Browsers may keep local files and remote images for the same time. Copies from registered public sources must revalidate. |
| `AllowSvg` | `bool` | `false` | Let the public optimizer serve SVG files unprocessed and sandboxed. The private transformer always rejects SVG inputs. |
| `Path` | `string` | `/_netjes/image` | The endpoint's path, used with one leading slash and none trailing. Other spellings of it are refused. |

The [images guide](../guides/images.md) explains the limits and what they cost in memory.

## NetjesSecurityHeaderOptions (`Netjes:SecurityHeaders`)

| Option | Type | Default | What it does |
|---|---|---|---|
| `Enabled` | `bool` | `true` | Add `X-Content-Type-Options: nosniff` to every response that passes through `UseNetjes()`, and `Referrer-Policy: strict-origin-when-cross-origin` and framing headers to documents, each unless the app set it. Framing is same-origin (`X-Frame-Options: SAMEORIGIN`, `frame-ancestors 'self'` in Netjes's policy); with `frame-ancestors` in a policy that goes out, documents get the `X-Frame-Options` it implies instead, `DENY` or `SAMEORIGIN`, and an app that sends `X-Frame-Options` keeps its own ([security](../guides/security.md#security-headers)). `false` adds none; the image endpoint keeps its own `nosniff` and sandboxing policy. |
| `DraftFrameAncestors` | `string[]` | none | Sites that may frame pages in draft mode, such as a CMS's preview: each one CSP source (`https://cms.example`, `https://*.cms.example`); anything else stops the app at startup. Ignored when the app sends its own `X-Frame-Options` or `Content-Security-Policy`, or has `frame-ancestors` in `ContentSecurityPolicy`. |

See [security](../guides/security.md#security-headers).

## Options set in code only

These are not bound from configuration.

### NetjesLocalizationOptions

`services.AddNetjesLocalization(options => ...)`:

| Option | Type | Default | What it does |
|---|---|---|---|
| `SupportedCultures` | `string[]` | `["en"]` | The locales, by culture name. The first is the default. A name matches only that culture exactly. |
| `RouteParameter` | `string` | `lang` | The route parameter that holds the locale: `app/[lang]/...`. |
| `PrefixDefaultLocale` | `bool` | `true` | Whether the default locale is in the URL (`/en/about`). False puts its pages at the URL without it (`/about`), through the pages' own loaders, actions and authorization, and answers `/en/about` with a permanent redirect to `/about`. A page outside `[lang]` at such a URL stops startup ([The default locale without a prefix](../guides/routing.md#the-default-locale-without-a-prefix)). |
| `Alternates` | `bool` | `true` | Generates locale alternates for localized pages and the sitemap. False turns off the links. The sitemap and export include locale URLs that route to the intended page pattern in either setting. See [Alternate locale URLs](../guides/routing.md#alternate-locale-urls). |
| `LocaleCookie` | `string?` | `null` | The cookie that holds the visitor's chosen culture, which `MapLocaleRedirect` follows ahead of `Accept-Language` for a URL without a locale. Netjes reads it and never sets it. Null reads none ([The locale redirect](../guides/routing.md#the-locale-redirect)). |

### SkiaImageOptions

`services.AddNetjesSkiaImages(options => ...)`, from `Netjes.Images.SkiaSharp`:

| Option | Type | Default | What it does |
|---|---|---|---|
| `MaxPixels` | `long` | `40000000` | Images whose header declares more pixels are refused before decoding (about 160 MB decoded at the default). |
| `MaxConcurrency` | `int` | one per CPU | How many images are decoded and encoded at once; the rest wait. `Netjes:Images:MaxConcurrency` limits the whole endpoint, reading included. |

## Netjes:PublicConfig

A configuration section sent to the browser with the first document and read with `usePublicConfig(schema)`, like Next.js's `NEXT_PUBLIC_` variables but at runtime, so one build runs in every environment. Keys follow the app's JSON naming policy (camelCase by default), values are strings (configuration has no other type; use coercing schemas), and numbered keys become arrays. Everything in it is public. See [data loading](../guides/data-loading.md).

```json
{ "Netjes": { "PublicConfig": { "ApiBase": "https://api.example.com", "Features": { "Search": "true" } } } }
```

## Environment variables

| Variable | Read by | What it does |
|---|---|---|
| `NETJES_COMMAND`, `NETJES_OUTPUT`, `NETJES_CHECK` | the app | Set by the `netjes` CLI to run the app once for `generate`, `routes` or `export`. Read only from the process environment, never from other configuration. |
| `NETJES_VITE_HOST` | the sidecar, in development | The Vite dev server's host. Unset, it listens on `localhost`; `0.0.0.0` exposes it to the network (see [security](../guides/security.md#the-development-server)). |
| `NETJES_VITE_ORIGIN` | the sidecar, in development | The origin browsers load modules from, when it is not `http://localhost:<ViteDevPort>` (a container, a remote machine). |
| `NETJES_TOKEN` | the sidecar | The token every request to it must carry. Netjes sets it; set it yourself only to run `sidecar/server.mjs` by hand. |
| `DOTNET_USE_POLLING_FILE_WATCHER` | ASP.NET Core | In development, polls `app/` for changes (every four seconds) instead of using file system events; the template's development image sets it. |

Netjes passes the sidecar its other settings (mode, root, ports, timeouts) itself.

## MSBuild properties

Set in the app's project file, read by `build/Netjes.targets`, which the Netjes package imports into the project:

| Property | Default | What it does |
|---|---|---|
| `NetjesRoot` | the project's folder | Where `package.json` and `dist/` are. |
| `NetjesBuildCommand` | `npm run build` | The client build that `dotnet publish` runs. |
| `NetjesSkipClientBuild` | unset | `true` publishes the `dist/` that is already there instead of building it. |

The targets also keep `node_modules/`, `dist/`, `test-results/` and `playwright-report/` out of the project's items and `publish/` out of its content (C# in it still compiles), keep `package.json`, `package-lock.json`, `tsconfig.json` and any `tsconfig.*.json` next to the project file out of the output, and add `using Netjes;` when implicit usings are on. To copy one of those files anyway, set `CopyToOutputDirectory` and `CopyToPublishDirectory` with a `<Content Update="..." />` in a `Directory.Build.targets` next to the project file: MSBuild imports the package's targets after the project file's body, so the same item in the project file has no effect. See [deployment](../guides/deployment.md#build-and-publish).
