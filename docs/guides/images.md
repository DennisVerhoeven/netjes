# Images

`<Image>` and the `/_netjes/image` endpoint are the counterparts of `next/image` and `/_next/image`. Resizing goes through an `IImageProcessor`, such as the optional SkiaSharp package. See [ADR 0008](../decisions/0008-pluggable-image-processing.md).

## Showing an image

```tsx
import { Image } from 'netjes';

{/* A fixed size: a 1x and a 2x copy. */}
<Image src="/img/avatar.png" width={64} height={64} alt="Ada Lovelace" />

{/* Responsive: every configured width, and the browser picks by `sizes`. Above the fold, so `priority`. */}
<Image
  src="/hero.png"
  width={1600}
  height={800}
  sizes="(max-width: 64rem) 100vw, 64rem"
  priority
  alt="Gradient in the blog's accent colours"
  className="h-auto w-full"
/>
```

`<Image>` renders an `<img>` with its `width` and `height`, so the page keeps the space while the image loads. It loads lazily and decodes asynchronously, and its `srcset` points at resized copies from the endpoint.

- Without `sizes`, a fixed-size image gets up to two candidates. The smallest configured width that covers `width` is `1x`, and the one that covers twice that is `2x`. Each is capped at the largest configured width and duplicates are removed; with the defaults, a width of 3000 produces only 3840.
- With `sizes`, it gets every configured width as a `w` candidate, and the browser picks one by the layout.
- `priority` loads the image eagerly with high fetch priority and preloads it from the document head. Set it on the image a visitor sees first.
- `quality` (1–100, default 75) is rounded to the nearest quality the server accepts.
- `aspect="16/9"` cuts to that shape. Omit `height` and the component derives it from `width` and `aspect`.
- `unoptimized` serves `src` as it is. SVGs, `data:` URLs and `blob:` URLs are always served as they are.

`src` is a path in `public/` (`/img/hero.png`), a registered public image path, or a URL on an allowed remote host. `alt` is required; use `alt=""` for a decorative image. Every other `<img>` attribute, such as `className` or `style`, passes through, and a `ref` gets the `<img>` element. Under a [base path](routing.md#base-path), write `src` as if the app were at the root.

The server holds the only configuration. The configured widths, qualities, aspects, processor capability and endpoint path reach the component with the first document. A static host has no image endpoint, so pages from `netjes export` need `unoptimized` on their images. See [Static export](static-export.md#what-cannot-be-exported).

## The image endpoint

`app.MapPages()` maps `/_netjes/image?url=…&w=…&q=…&ar=…` for `GET` and `HEAD`. It reads the source and hands it to the registered `IImageProcessor` with the width, quality, optional aspect and an output format the browser accepts. The answer carries these headers:

- `ETag`. A matching `If-None-Match` gets 304.
- `Vary: Accept`.
- `Cache-Control: public`. Files in `public/` and remote images have a max age of `CacheDuration` (7 days). Copies from registered sources must revalidate with the app before reuse.
- `X-Content-Type-Options: nosniff` and `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; sandbox;`. An image opened on its own, an SVG above all, runs no script.

A `HEAD` gets the same status and headers as a `GET`, without the body. The endpoint still reads and processes the image. See [HEAD requests](routing.md#head-requests).

When the app calls `AddOutputCache()` and `UseOutputCache()`, the endpoint caches answers by source URL, width, quality, aspect and negotiated format.

- Local and remote image entries ignore the `Host` header. Registered sources [add more keys](#public-images-from-an-apps-file-store).
- The endpoint validates the transform on a cache hit too, so an empty `ar` is a 400, not the same as omitting it.
- Credentials and draft mode do not change the cache key. Serve private images from [an endpoint of your own](#private-images).
- `GET` and `HEAD` have separate entries.

Without an image processor the endpoint serves the original bytes, cached as above. `Netjes:Images:Path` moves it. Write it with one leading slash and none trailing; other spellings of the endpoint's path get 400.

## Where images come from

**Local images** come from `public/` in development and from the client build in production, where Vite has copied `public/`. A local `url` must be a plain path:

- No query, no fragment, no `.`, `..` or empty segments, and no backslash.
- Spelled as its file is stored, case included. On Windows and macOS, `/img/HERO.png` for `hero.png` gets 400. So do an 8.3 short name, a segment with a trailing dot or space, and an accented name in another Unicode form.

One cache entry per image and size follows. The endpoint lists a path's directories the first time the path is requested and remembers the result, for up to 4096 paths, then it starts over. A file renamed while the app runs is still served under its old spelling, where the file system still opens it that way, until the path's entry is dropped or the app restarts.

**Remote images** come only from the hosts in `Netjes:Images:RemoteHosts`:

```json
{
  "Netjes": {
    "Images": {
      "RemoteHosts": ["images.example.com", "*.cdn.example.com"]
    }
  }
}
```

- `images.example.com` allows that host. `*.example.com` allows its subdomains, not `example.com` itself.
- Only https, unless `RemoteRequireHttps` is `false`. Only the scheme's default port, unless `RemotePorts` lists another.
- Redirects are never followed. A remote host that redirects gets 502.
- The host's address must be public. After DNS resolution, loopback, private, link-local, shared and unique-local addresses are refused. Link-local includes `169.254.169.254`, where cloud metadata services live. So an allowed name pointed at an internal service is never reached.
- An IPv6 address that carries an IPv4 one is judged by the IPv4 address inside. This covers IPv4-mapped, IPv4-compatible, NAT64 on `64:ff9b::/96` or a `/96` inside `64:ff9b:1::/48`, and 6to4 on `2002::/16`. Teredo is refused.
- A NAT64 prefix of your own network, or another RFC 6052 layout, cannot be recognised from the address. Where DNS64 makes those, restrict the app's egress at the network as well.
- Fetches never use a proxy. `HTTP_PROXY` and `HTTPS_PROXY` are ignored, because through a proxy the address check would see the proxy.
- Where all egress must go through a proxy, remote images fail with 502 or 504. Allow the app direct egress to its `RemoteHosts`, or serve those images from `public/`.
- The fetch has `RemoteTimeout` (10 seconds) for its headers and body together.

A remote URL is cached as it is fetched: host lower-cased, default port, dot segments and fragment dropped. Its path and query string are sent upstream as written. So `//a.png`, `/A.png` and a trailing `?` can be one image to the host and three entries here. Allow only hosts you trust.

## Public images from an app's file store

Register an `IImageSource` for the URL prefix of a public collection:

```csharp
builder.Services.AddScoped<LibraryImageSource>();
builder.Services.AddNetjesImageSource("/photos", "public-photo-library", services => services.GetRequiredService<LibraryImageSource>());
```

`<Image src="/photos/lake/3" … />` now uses the optimizer. The prefix is case-sensitive and matches on a segment boundary. The longest matching prefix wins, so `/photos/featured` can have a source of its own. A path outside the registered prefixes still looks in `public/`. A path under a prefix stays with that source, even when the source answers not found.

`OpenAsync` receives the decoded path after the prefix (here `/lake/3`), the source's service scope and a cancellation token.

- The factory and the stream opener use services from that same scope. Never capture the HTTP context or its request-scoped services in the opener or the stream.
- The path has no query, fragment, backslash, remaining percent escapes, control characters, empty segments or dot segments. The full path is at most 2048 characters.
- Look up a record by the path. Never join it to a directory or fetch it as a URL.

The source answers in one of three ways:

- `Found(length, openReadAsync, version, cut, cacheTags)` supplies the exact byte length and a callback that receives the resolved version and a cancellation token.
  - Open the exact public revision from the lookup, through an immutable object key or an atomic conditional read. Never reopen the current value of a mutable key, even when its length has not changed.
  - Return `null` when that revision can no longer be opened. The optimizer answers 404, also on a conditional cache miss, instead of serving a replacement.
  - Change `version` whenever the bytes, crop or focus change.
- `NotFound()` is a 404, for an absent image or anything that is not public.
- `Moved("/photos/lake/4")` is a 308 with a one-minute cache lifetime. The destination must be a different canonical path handled by the same registration. It cannot redirect into a nested registration. The redirect points to the optimizer at the new URL and keeps the width, quality and aspect.

Netjes resolves metadata on every request, including a server cache hit, to check that the image is still public. On a miss it checks the declared length before opening the stream, then verifies the actual length and format before serving.

- The metadata callback, the stream opener and stream reads must honor their cancellation tokens. The stream deadline includes disposing the stream.
- When either deadline expires, the optimizer answers 504 unless the client already disconnected.
- Source cleanup is handed off before the optimizer writes a fresh image or error, and as a cached response starts. A slow reader does not keep a slot busy.
- Remaining source work and scope disposal finish in the background, without holding the request or the output-cache lock. They keep the source slot and cancellation token until disposal finishes.
- If a client disconnects during image preparation, another request waiting for the same image gets its own turn. If all source slots and queue places are still taken, the optimizer answers 503 with `Retry-After`.
- Slow storage never takes a processing slot.

The server cache key and ETag include the source namespace, store partition, path, revision, transform and processing policy. Host aliases and ports do not make new variants.

- Use the same namespace on replicas of the same store, and different namespaces for distinct registrations sharing an output cache.
- If a single registration can select different stores, set `Found.CachePartition` to the stable ID of the resolved store. Use the same ID for its aliases and replicas. Do not copy the host header into this property.
- Keep host-scoped stores public within their host, and configure allowed hosts when routing by host.
- Disabling SVG or changing SkiaSharp's pixel cap invalidates earlier variants. A custom processor versions changes to its processing or acceptance rules through `IImageProcessor.CacheVersion`.

`CacheTags` on `Found` use the [same limits and eviction API as pages](caching.md#tags-from-loaders). Pass a stable tag such as `photo:lake`. After a change commits, call `IPageCache.RevalidateTagAsync("photo:lake")` to remove the tagged widths, formats and cuts from the server cache.

A source is **public by contract**. Never select its files by user, tenant credentials, cookie, draft mode or a signed download URL. Check that the record is public before returning it, also for an older revision. A not-found or redirect answer never lets a cached 200 serve that request.

## Cutting to an aspect

`Netjes:Images:Aspects` lists the ratios the optimizer serves, each side a positive number (`16:9`, `1.91:1`). The list is empty by default. An explicit `ar` outside the list gets 400.

```json
{
  "Netjes": {
    "Images": {
      "Aspects": ["16:9", "4:3", "1:1", "4:5", "1.91:1"]
    }
  }
}
```

```tsx
<Image src="/photos/lake/3" alt="Mist over the lake" width={640} aspect="16/9" />
```

With a processor that cuts, `<Image>` sends the configured aspect as `ar=16:9`. A public source can supply the framing as a `Found.Cut`:

```csharp
new ImageCut(new ImageCrop(x, y, width, height), new ImageFocus(x, y))
```

- The coordinates are fractions of the upright image, with `(0, 0)` at the upper left.
- Right and bottom edges up to `0.000001` beyond the image are clamped to its bounds, to allow for rounding. Any other invalid part of the crop, such as a non-positive size or a larger overshoot, makes the whole image available. The focal point still applies.
- Without a focal point the crop's center is used.
- SkiaSharp takes the largest rectangle of the requested shape within the crop. It keeps the focal point as close to its center as possible, then resizes without upscaling.
- A cut is applied only when a request names an aspect. Crop and focus never come from the public query.

When the processor cannot cut, the aspect is not configured, or the image is unoptimized, `<Image>` requests no server cut and uses CSS `object-fit: cover` instead. Set `focus={{ x: 0.75, y: 0.25 }}` to position that CSS cut. The fallback does not read the source's crop rectangle. The CSS frame also covers GIFs and AVIFs, which SkiaSharp passes through unchanged. They still load through the optimizer URL.

## Private images

Keep permission checks in the app's endpoint. After it admits the visitor and looks up the file, an injected `IImageTransformer` applies the image limits and the processor. No private URL or bytes pass through `/_netjes/image`.

```csharp
// Inside the app's endpoint, after authorizing and reading the file within the size cap:
http.Response.Headers.CacheControl = "private, no-store";
var result = await transformer.TransformAsync(
    new ImageSource(bytes, recordedMediaType), new ImageRequest(128), http, http.RequestAborted);
return result switch
{
    ImageTransformResult.Success(var image) => Results.Bytes(image.Content.ToArray(), image.ContentType),
    ImageTransformResult.Rejected(var reason) => Results.BadRequest(reason),
    _ => Busy(http),
};

static IResult Busy(HttpContext http)
{
    http.Response.Headers.RetryAfter = "1";
    return Results.StatusCode(503);
}
```

The transformer checks the width, quality and optional aspect against the same settings. It reads the source format from the bytes and chooses an output format from `Accept`. It shares the optimizer's processing slots but uses neither its cache nor its HTTP headers.

- It accepts raster inputs only, even when the public optimizer allows SVG. For private SVGs, use a separate permission-checked response that sets a restrictive, sandboxing CSP and `X-Content-Type-Options: nosniff`.
- Configure no output caching for the private route, and let it inherit no blanket cache policy.
- Render the route as a plain `<img>` or as `<Image unoptimized>`.

## Widths, qualities and formats

The endpoint serves only the widths in `Netjes:Images:Widths`. The default is Next.js's device and image sizes: 16, 32, 48, 64, 96, 128, 256, 384, 640, 750, 828, 1080, 1200, 1920, 2048 and 3840. It accepts `DefaultQuality` (75) and the qualities in `Qualities` (by default only 75). A width or quality it does not serve gets 400, and so does one written with leading zeros (`w=0640`). A configured list replaces the default:

```json
{
  "Netjes": {
    "Images": {
      "Widths": [320, 640, 1280, 1920],
      "Qualities": [50, 75, 90]
    }
  }
}
```

The endpoint detects PNG, JPEG, GIF, WebP and AVIF from their bytes. The output format is the first of the processor's formats that the request's `Accept` header names, or the source's own format.

`AllowSvg` is off by default because SVG can carry script. When it is on, the endpoint also serves local `.svg` files, remote responses labeled `image/svg+xml`, and SVG documents detected by parsing registered-source bytes. It serves SVGs unprocessed and sandboxed. A refused image is a 400 for a local file or registered source and a 502 for a remote file.

## Limits

| Option | Default | What it limits |
|---|---|---|
| `MaxSourceBytes` | 20 MB | The largest source read, local or registered (400) or remote (502). |
| `MaxConcurrency` | one per CPU | Images processed at once. Local files are also read in these slots. |
| `MaxRemoteFetches` | 16 | Remote images fetched at once, in slots of their own, so a slow host cannot hold up local images. A fetch keeps its slot until its image is processed. |
| `MaxSourceFetches` | 16 | Separate limits for registered-source metadata and streams. The metadata slot is held until the stream takes over or the source scope closes. The stream slot is held through processing and cleanup. |
| `SourceTimeout` | 10 s | A deadline for metadata slot wait and lookup, and a separate deadline for stream slot wait, open, read and disposal, including the end-of-stream check. |
| `MaxQueue` | 1000 | Requests that may wait in each slot pool. More get 503 with `Retry-After`. |
| `RemoteTimeout` | 10 s | A remote fetch, headers and body together (then 504). |

Peak image memory is about `MaxConcurrency` × (2 × `MaxSourceBytes` + 4 bytes × the processor's `MaxPixels`) + (`MaxRemoteFetches` + `MaxSourceFetches`) × `MaxSourceBytes`. Lower these in a small container. Fetch slots wait on storage or the network. A processing slot takes a CPU and the memory of a decoded image.

| Status | When |
|---|---|
| 308 | A registered public source moved the image to a new address. |
| 400 | A bad or non-canonical query. A width, quality or aspect not served. A host or port not allowed. A local file that is not a served image, is spelled otherwise than stored or is too large. A local or registered image the processor refuses. The body says which. |
| 404 | No such local or public source image, or the resolved source revision is gone. |
| 502 | A remote image that is refused: a redirect, an error status, a non-public address, not an allowed image, too large, or refused by the processor. |
| 503 | The queue is full. `Retry-After` says when to try again. |
| 504 | A remote fetch exceeded `RemoteTimeout`, or registered-source metadata or stream I/O exceeded `SourceTimeout`. |

A `HEAD` takes its slots as a `GET` does, within the same limits. Each image can have a cache entry for `GET` and one for `HEAD`. Under `UsePathBase` the endpoint answers with and without the base path, so each has two. Size the output cache (`SizeLimit`) for the images it holds as well as the pages. See [Caching](caching.md).

## Resizing with SkiaSharp

Without a processor, images are served as they are. The `Netjes.Images.SkiaSharp` package resizes them and encodes WebP:

```bash
dotnet add package Netjes.Images.SkiaSharp
```

```csharp
builder.Services.AddNetjes();
builder.Services.AddNetjesSkiaImages(o => o.MaxPixels = 25_000_000);
```

`AddNetjesSkiaImages` registers `SkiaImageProcessor`, before or after `AddNetjes()`. The processor:

- Resizes to the requested width, never larger than the source, and applies the EXIF orientation.
- Encodes WebP when the browser accepts it, and the source's own format otherwise.
- Cuts PNG, JPEG and WebP to the requested aspect after applying EXIF orientation. It decodes large JPEGs at a reduced size when there is no crop.
- Refuses an image whose header declares more than `MaxPixels` pixels before decoding it. The default is 40 million, about 160 MB decoded. A file of a few kilobytes can claim 40000×40000.
- Decodes at most `Netjes:Images:MaxConcurrency` images at once through the endpoint, and at most `SkiaImageOptions.MaxConcurrency` in the processor. Both default to one per CPU.

It decodes PNG, JPEG and WebP only, and only bytes that start with the declared format's signature. No other codec SkiaSharp bundles (BMP, ICO and the rest) parses them, even when your own code calls the processor. GIFs (possibly animated) and AVIFs pass through unchanged. An image it cannot decode is refused, not passed through.

SkiaSharp's native codecs parse whatever a file in `public/`, a registered source or an allowed host holds, so keep SkiaSharp current. When SkiaSharp ships a security update before `Netjes.Images.SkiaSharp` moves to it, add package references to the newer `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` yourself.

## Writing an image processor

Register your own `IImageProcessor` to resize with another library:

```csharp
public sealed class MyImageProcessor : IImageProcessor
{
    public IReadOnlyList<string> OutputFormats => ["image/webp", "image/jpeg"];

    public ValueTask<ProcessedImage> ProcessAsync(ImageSource source, ImageTransform transform, CancellationToken cancellationToken)
    {
        // source.Content: the bytes; source.ContentType: what they are (image/png, image/jpeg, image/gif, image/webp, image/avif).
        // transform.Width: a configured width; transform.Quality: 1-100; transform.Format: one of OutputFormats, or null for the source's.
        if (TooLarge(source))
        {
            throw new ImageRejectedException("The image has too many pixels.");
        }

        return ValueTask.FromResult(new ProcessedImage(Resize(source, transform), transform.Format ?? source.ContentType));
    }
}

builder.Services.AddSingleton<IImageProcessor, MyImageProcessor>();
```

- `OutputFormats` lists the formats it can encode, preferred first. The endpoint passes one the browser names in `Accept`, or `null` to keep the source's.
- `source.ContentType` is the format the bytes are, whatever the file's extension or the remote `Content-Type` said.
- Set `Cuts => true` only when the processor supports `ImageTransform.Aspect` and `ImageTransform.Cut`.
- Change `CacheVersion` when settings or behavior that affect registered-source variants or acceptance change without a new assembly version.
- Do not upscale past the source.
- Throwing `ImageRejectedException` answers with its message: 400 for a local or registered image, 502 for a remote one.

Every option of the endpoint is in [Options](../reference/options.md).
