# Metadata

This guide covers what goes in a page's `<head>`:

- titles, descriptions, Open Graph and Twitter tags, and canonical and alternate links, set from page and layout files or from a C# loader;
- icons and the web app manifest, as files;
- the viewport and the metadata base, which makes URLs absolute;
- `sitemap.xml`, `robots.txt` and third-party scripts with `<Script>`.

The API follows the Next.js Metadata API.

## Titles and tags from page files

A page or a layout exports `metadata`:

```tsx
// app/layout.tsx
import type { Metadata } from 'netjes';

export const metadata: Metadata = {
  title: { default: 'Netjes Blog', template: '%s · Netjes Blog' },
  openGraph: { siteName: 'Netjes Blog', type: 'website' },
};
```

```tsx
// app/guestbook/page.tsx
export const metadata: Metadata = { title: 'Guestbook' }; // <title>Guestbook · Netjes Blog</title>
```

Netjes merges three sources, in this order: the layouts above the page (outermost first), the page, and the metadata the page's C# loader sent. A later source replaces an earlier one, field by field. `openGraph`, `twitter`, `alternates`, `icons`, `appleWebApp` and `other` merge key by key. Every other field is replaced. React puts the resulting tags in the head, and they change with the page on a client navigation.

### Titles

`title` is a string or an object:

| Title | Effect |
|---|---|
| `'Guestbook'` | Goes through the nearest `template` from a layout above. |
| `{ template: '%s · Docs' }` | In a layout: the first `%s` is replaced by the title of each page below it. |
| `{ default: 'Netjes Blog' }` | In a layout: the title of the pages below it that set none. In a layout or a page, it goes through the nearest `template` from a layout above, like a string title. It never goes through a `template` in the same object. |
| `{ absolute: 'Home' }` | Used as it is. Skips every template. |

A layout below the root can nest its own template inside the root one, and can set a `default` as well. The Blog's docs layout sets only a template. This one sets both:

```tsx
// app/docs/layout.tsx
export const metadata: Metadata = { title: { default: 'Docs', template: '%s · Docs · Netjes Blog' } };
```

Under the root template `%s · Netjes Blog`, a docs page gets these titles:

| The page sets | Title |
|---|---|
| nothing | `Docs · Netjes Blog` |
| `title: 'Routing'` | `Routing · Docs · Netjes Blog` |
| `title: { default: 'Routing' }` | `Routing · Docs · Netjes Blog` |
| `title: { absolute: 'Docs' }` | `Docs` |

A page without a title takes the layout's default. That default goes through the root template, not through the template beside it. To keep a title bare, set `absolute` instead of `default`.

### Fields

| Field | Written as |
|---|---|
| `title` | `<title>` |
| `description` | `<meta name="description">` |
| `keywords` | `<meta name="keywords">`, joined with `, ` |
| `authors: [{ name, url? }]` | `<meta name="author">` per author, with the name |
| `robots` | `<meta name="robots">`: a string as it is, or `{ index, follow }` as `index, follow`, `noindex, nofollow` and so on |
| `alternates.canonical` | `<link rel="canonical">` |
| `alternates.languages: { 'nl': '/nl' }` | `<link rel="alternate" hreflang>` per language |
| `openGraph` | `og:title`, `og:description`, `og:url`, `og:site_name`, `og:type`, `og:locale`, and `og:image` per image. Each image is followed by its `og:image:type`, `og:image:width`, `og:image:height` and `og:image:alt` when set. |
| `twitter` | `twitter:card`, `twitter:site`, `twitter:creator`, `twitter:title`, `twitter:description`, and `twitter:image` per image. Each image is followed by its `twitter:image:alt` when set. |
| `icons: { icon, apple }` | `<link rel="icon">`, `<link rel="apple-touch-icon">`. Prefer [icon files](#icons-and-the-manifest). |
| `themeColor` | `<meta name="theme-color">`, unless `viewport.themeColor` is set ([the viewport](#the-viewport)) |
| `manifest` | `<link rel="manifest">`, unless the app has a [manifest file](#icons-and-the-manifest) |
| `appleWebApp: { capable, title, statusBarStyle, startupImage }` | `<meta name="mobile-web-app-capable" content="yes">` when `capable`, `apple-mobile-web-app-title`, `apple-mobile-web-app-status-bar-style`, and `<link rel="apple-touch-startup-image">` per startup image (a URL or `{ url, media }`) |
| `metadataBase` | No tag. The base that relative URLs resolve against ([the metadata base](#the-metadata-base)). |
| `other: { name: content }` | `<meta name content>` per entry |

An image's `alt` is written only when it is not empty. Its `width` and `height` are written only when they are above zero. The canonical and alternate URLs, `og:url` and the Open Graph and Twitter images are made absolute against the [metadata base](#the-metadata-base). Every other URL is written as given.

A page's literal segments in another case redirect to the file's spelling, and so does a trailing slash under `TrailingSlash.Never`. A crawler therefore indexes the page once; see [One URL per page](routing.md#one-url-per-page). Each query string is still a URL of its own. When `?utm_source=newsletter` or a sort order shows the same content, name the URL to index with `alternates.canonical`:

```tsx
export const metadata: Metadata = { alternates: { canonical: '/blog' } };
```

When the URL has route values, set `Alternates` in the loader's `PageMetadata` instead.

### Open Graph and Twitter

`openGraph.images` and `twitter.images` take one image or an array, as in Next.js. Each image is a URL (a string or a `URL`) or `{ url, width, height, alt }`, with the details optional. An empty entry, or an image with an empty URL, is left out.

After the layouts', the page's and the C# metadata merge, link preview tags that are not set fill in as they do in Next.js:

- With `openGraph` metadata, `og:title` and `og:description` take the page's title and description where `openGraph` sets none.
- With `openGraph` or `twitter` metadata, `twitter:title`, `twitter:description` and the `twitter:image` tags take the Open Graph title, description and images that `twitter` does not set. Where Open Graph sets none either, they take the page's title and description. An Open Graph title is used as set. The page's title is used as its layouts' templates made it. Neither goes through a template again.
- Where `twitter` sets no `card`, `twitter:card` is `summary_large_image` when `twitter.images` has an image and `summary` when it has none. With no `twitter` metadata at all, the Open Graph images decide.

So `twitter: { site: '@acme' }` next to Open Graph images writes a `summary` card with those images. Set `card: 'summary_large_image'` for the large one.

An empty title or description counts as not set and takes the fallback. No `og:` or `twitter:` title or description tag is written empty. An empty `twitter.images` list counts as set. It keeps the Open Graph images out of the Twitter tags, and the card is `summary` unless `twitter` sets one.

### Social image files

Put `opengraph-image.png` or `twitter-image.png` in an app route folder to set a share image for that folder and its descendants.

- Names are lower-case, with the extension `.png`, `.jpg`, `.jpeg` or `.gif`. A folder holds one file per kind.
- A UTF-8 `opengraph-image.alt.txt` or `twitter-image.alt.txt` in the same folder gives the image's alt text, trimmed of surrounding whitespace. Blank alt text and alt files over 64 KiB are ignored.
- Open Graph images are limited to 8 MiB and Twitter images to 5 MiB.

For example:

- `app/opengraph-image.png` sets the site's default.
- `app/blog/opengraph-image.jpg` replaces it for the blog, even if `app/blog/` has no layout.
- `app/blog/[slug]/twitter-image.png` sets a Twitter image for each post, using the same file.

Each kind merges independently. Netjes applies a folder's file after that folder's layout metadata, then continues with deeper folders. The page's `export const metadata` and the C# loader's `.WithMetadata(...)` still win for any image list they set, including an empty list.

Netjes reads the image type and dimensions from the file header. The tags appear on the server-rendered page and update after a client navigation. Set [`Netjes:SiteUrl`](#the-metadata-base) so crawlers get absolute URLs.

Images are served next to their route, under the app's base path, such as `/blog/opengraph-image.jpg?…`.

- A group adds no URL segment.
- Grouped and dynamic folders add a short folder hash to the filename.
- Dynamic segments use the actual route values.
- An image in a locale folder keeps its locale segment, even if that locale's pages omit the prefix. A generated image does too.

These are public static files, even when the page requires sign-in. A folder contributes images only when it holds a page or is an ancestor of one. Private folders and parallel route slots supply none. A mounted page inherits images from the app's route folders, not from inside the page package. When each route value needs a different picture, use a generator or set an explicit image URL.

A file in `public/`, including one under a linked directory, must not use a social image's build path or public URL. The client build checks app page folders and their ancestors. For folders that might contribute only to mounted pages, the build records:

- folders it cannot list;
- image candidates it cannot resolve or read, including broken or looping links;
- oversized images.

It does not copy failed candidates. These failures stop production startup only if the mount uses the folder. The server also checks those folders for conflicts with the public files once the mount paths are known. [Static export](static-export.md#social-image-files) writes the files at their concrete image URLs.

### Generated social images

To draw a different card for each post, put `opengraph-image.tsx` next to the page. `twitter-image.tsx` draws a Twitter-only card. Without it, Twitter falls back to the Open Graph image. Both also accept `.jsx`. Install the optional peers in the app that builds the image:

```bash
npm install satori @resvg/resvg-wasm
```

```tsx
// app/blog/[slug]/opengraph-image.tsx
import type { MetadataImageProps } from 'netjes';
import { ImageResponse } from 'netjes/og';

export const alt = 'Blog post preview';
export const size = { width: 1200, height: 630 };
export const contentType = 'image/png';

export default function SocialCard({ props }: MetadataImageProps<{ title: string }>) {
  return new ImageResponse(
    <div style={{ display: 'flex', alignItems: 'center', width: '100%', height: '100%',
      backgroundColor: '#182419', color: '#ffffff', padding: 64, fontSize: 64 }}>
      {props.title}
    </div>,
    size,
  );
}
```

When the card needs data, give it its own C# loader before `app.MapPages()`. The route pattern is the app folder plus the filename without its extension. The image loader does not run when someone requests the page alone.

```csharp
app.MapMetadataImageLoader("/blog/[slug]/opengraph-image",
    async (string slug, PostStore posts) =>
        await posts.FindPublicAsync(slug) is { } post
            ? Page.Props(new { post.Title }).WithCacheTags($"post:{slug}")
            : Page.NotFound())
    .CachePage(TimeSpan.FromMinutes(10));
```

The generator receives `{ params, props }`. `params` holds the generator folder's route values. `props` is the C# image result serialized with the app's JSON settings, and is empty without an image loader. Image loaders bind route values and services, not query strings, headers, the HTTP request or custom `BindAsync` parameters. `Page.NotFound()` returns a plain 404.

The image merges into metadata like a static file, and explicit page metadata still wins. Export `alt` for a short label. Export `size` to change the default 1200 × 630. The PNG that `ImageResponse` produces must match it. The limits are 4096 pixels per side, 4,194,304 pixels in total, and 8 MiB for Open Graph or 5 MiB for Twitter.

Generators:

- The URL is under the concrete page's path, even when the generator is inherited. An image in a grouped or dynamic folder, or inherited from an ancestor, has a short hash of the generator folder in its filename. Read the URL from the metadata. Never build it yourself.
- Put generators in app page folders or their ancestors. Generators inside page packages, private folders, parallel slots and catch-all folders are not supported.
- An ancestor outside a catch-all can still supply an image for a concrete address that the catch-all page answers. If the app maps an exact endpoint at that PNG URL, the app's endpoint takes precedence over the inherited catch-all image.
- Keep one static image or one generator of each kind per folder. Restart development after adding or removing a generator.

`ImageResponse` draws JSX through Satori's CSS subset, ships with Geist Regular and supports plain function components, not React providers or hooks. To use your own font, import a TTF or OTF with Vite's `?inline` suffix and pass the decoded bytes. The font becomes part of the server build and has no URL.

```tsx
import brandFont from './Brand-Regular.ttf?inline';

// In the generator, alongside width and height:
const bytes = Uint8Array.from(atob(brandFont.slice(brandFont.indexOf(',') + 1)), char => char.charCodeAt(0));
const fonts = [{ name: 'Brand', data: bytes.buffer }];
```

Pass `fonts` to `new ImageResponse(card, { ...size, fonts })` and set `fontFamily: 'Brand'` on the card. Pictures must be inline raster data URLs: read the picture from a trusted source in C# and pass its bytes as a data URL. `loadAdditionalAsset` provides embedded emoji and fallback fonts. There is no emoji CDN option.

The image is its own endpoint. Before authorization, the cache lookup or the image loader, Netjes checks the concrete page URL with live routing, including the default-locale rewrite. If a more specific page owns that URL, the dynamic page's image returns 404.

When several generated images match a PNG URL, the concrete page owner supplies the image if it has a matching generator. A generated endpoint that wins the PNG URL while its page does not own the page URL returns 404.

- The image inherits its owning page's authorization metadata, including `[Authorize]`, named policies and `AllowAnonymous`.
- The app's authentication and authorization middleware evaluate the real image request, and the fallback policy applies as it does to the page.
- Other middleware sees the image's own path. If your middleware guards a page by exact path, have it guard that page's image paths too. Put those guards before `UseOutputCache()` so they also run on cache hits.
- Page and layout loaders do not run for an image. When a dynamic resource can be missing, check for it in the image loader: its `Page.NotFound()` gives a plain 404, even when a cached image exists. Without a mapped loader, nothing checks that the resource exists.

Caching:

- Never mark an image endpoint `.ShortCircuit()`.
- Use `CachePage` only for cards whose data is public and independent of the visitor. An image inherits its page endpoint's cache conventions unless you configure the image loader separately.
- The image uses the shared output cache. It can send `Cache-Control: public` only if no authorization policy applies and the request has no `Cookie` or `Authorization` header or authenticated user.
- The image loader runs before every server cache lookup. The generator does not run on a hit.
- A browser, CDN or crawler with a cached copy can reuse it without running the app's checks. [Tag eviction](caching.md#tags-from-loaders) clears the server cache, not those external copies.

See [deployment and sizing](deployment.md#generated-social-images).

### Special pages

`not-found.tsx`, `error.tsx`, `forbidden.tsx` and `unauthorized.tsx` export `metadata` too, and the layouts' title templates apply to them. An `error.tsx`'s metadata applies when the server renders it. An error caught in the browser keeps the page's title.

### `<title>` and `<meta>` elements

React 19 hoists `<title>`, `<meta>` and `<link>` elements rendered anywhere into the head, so a component can render them itself. Below a layout that sets a title, use `metadata` instead. The layout's title is still written, so a `<title>` element adds a second one.

## Icons and the manifest

Icon and manifest files at the root of `app/` are served at the site root and linked from every page, as in Next.js. Write no `<link>` tags and no `metadata.icons`:

| File | Served at | Linked as |
|---|---|---|
| `favicon.ico` | `/favicon.ico` | `<link rel="icon" href="/favicon.ico" sizes="any">` |
| `icon.ico`, `icon.png`, `icon.svg`, `icon.jpg`, `icon.jpeg`, and `icon1.png`, `icon2.png` and on | the same name | `<link rel="icon" href="/icon.png?…" type="image/png" sizes="32x32">`. An SVG gets `sizes="any"`. |
| `apple-icon.png`, `apple-icon.jpg`, `apple-icon.jpeg`, and `apple-icon1.png` and on | the same name | `<link rel="apple-touch-icon" href="/apple-icon.png?…" type="image/png" sizes="180x180">` |
| `manifest.webmanifest` or `manifest.json` | the same name | `<link rel="manifest" href="/manifest.webmanifest">`. When both files exist, the `.webmanifest` one is linked. |

- An icon's link carries a hash of its content (`?` and 16 hex digits), so a browser fetches a changed icon at once. `favicon.ico` and the manifest keep their plain URLs.
- `sizes` is read from the file: a PNG's header, each size in an ICO, a JPEG's frame. A file it cannot read gets no `sizes`.
- Under a [base path](routing.md#base-path) the links carry it, and the files are served there.
- Only these names, in lower case, at the root of `app/` count. A file of such a name in a folder below it, or in a [page package](page-packages.md), is neither served nor linked, and the app logs a route warning naming it.
- No other file from `app/` is served: not a page, not a stylesheet, not another spelling of these names. [Social image files](#social-image-files) are a separate, route-level convention.
- In development Netjes serves the files from `app/`. `npm run build` copies them into `dist/client` with a list of them, and production links exactly that list. It never links a file that only `public/` has.
- A file of the same name in `public/` would be served in its place. In development the app stops at startup, and the build fails, naming both.
- The document .NET writes when no sidecar is ready links the files too.
- A layout's `metadata.icons` writes its own links next to the files'. Use one or the other. In development the browser console warns when a page has both.

Inside `manifest.webmanifest`, write URLs relative to it (`"start_url": "."`, `"src": "icon.svg"`) so they hold under a base path too.

Why the server serves and links these files: [ADR 0072](../decisions/0072-metadata-files-are-served-and-linked-by-the-server.md). For an app people add to their home screen, see [An installable app](#an-installable-app).

## The viewport

Every document has exactly one `<meta name="viewport">`. It is `width=device-width, initial-scale=1` unless a layout or a page sets another with `export const viewport`, the counterpart of Next.js's:

```tsx
// app/layout.tsx
import type { Viewport } from 'netjes';

export const viewport: Viewport = {
  initialScale: 1,
  viewportFit: 'cover',
  themeColor: [
    { color: '#faf8f3', media: '(prefers-color-scheme: light)' },
    { color: '#1c1917', media: '(prefers-color-scheme: dark)' },
  ],
  colorScheme: 'light dark',
};
```

- The layouts' viewports and the page's merge as metadata does, outermost first, field by field. A page's `maximumScale` replaces the layout's and keeps the rest.
- `width`, `height`, `initialScale`, `minimumScale`, `maximumScale`, `userScalable` (`user-scalable=yes` or `no`), `viewportFit` and `interactiveWidget` go into the viewport tag.
- `themeColor` is one color, or one per `media` query. It writes one `theme-color` tag per color and wins over `metadata.themeColor`.
- `colorScheme` writes `<meta name="color-scheme">`.
- A route that exports no `metadata` gets the viewport too. So does every not-found, error and global-error page, the document of a client render, and `renderDocument` in tests.
- Render no `<meta name="viewport">` yourself, because the document would have two. Use `export const viewport` instead. A `viewport` in `metadata.other`, or in `PageMetadata.Other` from C#, is left out, with a warning in development.

Why every document has one viewport tag: [ADR 0073](../decisions/0073-siteurl-is-the-metadata-base-and-every-document-has-one-viewport-tag.md).

## An installable app

An app that people add to their home screen and that opens without a network combines this guide's files and settings with a worker from the [offline guide](offline.md). It needs five parts:

- **The manifest and the icons**, as files at the root of `app/`, described in [Icons and the manifest](#icons-and-the-manifest): `manifest.webmanifest`, an `icon.svg` or PNG icons, and an `apple-icon.png`, which iOS uses for the home screen. Netjes links all of them from every page. Write the manifest's URLs relative to it, so they hold under a base path too:

  ```json
  {
    "name": "Field notes",
    "short_name": "Notes",
    "start_url": ".",
    "display": "standalone",
    "background_color": "#faf8f3",
    "theme_color": "#b4441f",
    "icons": [
      { "src": "icon.svg", "type": "image/svg+xml", "sizes": "any" },
      { "src": "apple-icon.png", "type": "image/png", "sizes": "180x180" }
    ]
  }
  ```

- **`viewport`** in the root layout: `themeColor` for the browser's toolbar and, to draw under a notch, `viewportFit: 'cover'`. With `cover`, pad the page with `env(safe-area-inset-*)`.
- **`metadata.appleWebApp`**, for iOS: `capable`, a `title` for the icon, the `statusBarStyle` and `startupImage`s. See [fields](#fields).

  ```tsx
  // app/layout.tsx
  export const metadata: Metadata = {
    title: { default: 'Field notes', template: '%s · Field notes' },
    appleWebApp: { capable: true, title: 'Field notes', statusBarStyle: 'black-translucent' },
  };
  export const viewport: Viewport = { themeColor: '#b4441f', viewportFit: 'cover' };
  ```

- **The start page, opted in to offline.** The manifest's `start_url` is the page the installed app opens, and `"."` is the base path's root. Mark that page `.AvailableOffline()`. Then, online with the worker in control, do one of these:
  - Load the page as a document: a full page load or a reload of the `start_url`. The load that registers the worker is not stored. The next one is.
  - Call `await keepOffline('/')`, with the path of the `start_url`.

  Following a Netjes `<Link>` to the page stores only its payload, so an offline launch could still show the fallback page. Point `start_url` at the page itself. The worker stores no redirect, so a `start_url` that redirects is not stored, such as a path without a locale under `MapLocaleRedirect`. A page is stored under its URL with the query string, so a `start_url` with one is a page of its own.
- **The worker.** `netjes({ serviceWorker: 'sw.ts' })` builds it to `/sw.js`, and `registerServiceWorker()` installs it; see [putting it in an app](offline.md#putting-it-in-an-app). Give it a `fallback` page for the pages it has no copy of; see [the fallback page](offline.md#the-fallback-page). Netjes writes no worker and marks no page for you. Without them, an installed app needs the network, like a bookmark.

The [Blog example](../../examples/Blog/README.md) shows the manifest, the icons, an opted-in start page and the worker. Its layout sets no `viewport` or `metadata.appleWebApp`. Add them as above.

## The metadata base

Link previews and search engines need absolute URLs. Set the site's public URL once:

```json
{ "Netjes": { "SiteUrl": "https://blog.example" } }
```

Relative URLs in a page's metadata resolve against it, whether they come from page files or from C#. This covers `alternates.canonical`, each of `alternates.languages`, `openGraph.url`, and the Open Graph and Twitter images. A path that starts with `/` goes under the app's base path, unless it already starts with it, as `<Link>` does. With the base path `/docs`, `{ alternates: { canonical: '/intro' } }` becomes `https://blog.example/docs/intro`. Absolute URLs stay as they are.

- `metadata.metadataBase`, a string or a `URL`, set in a layout or a page, replaces `SiteUrl` for the pages below it. `metadataBase: null` turns resolution off.
- Without either, URLs stay as given. In development the browser console warns once about a relative `og:image` or `twitter:image`, which no link preview can load.
- `SiteUrl` must be an absolute `http` or `https` URL without a query or fragment. Any other value stops the app at startup. Netjes never takes it from the request's `Host`, which a client chooses.
- `MapSitemap()` and `MapRobotsTxt()` without a URL use it too. See [sitemap and robots](#sitemap-and-robots).

## Metadata from C#

For a title or description that depends on data, return it from the loader with `.WithMetadata(...)`, the counterpart of Next.js's `generateMetadata`:

```csharp
app.MapPageLoader("/blog", (string? tag, PostStore store) =>
    Page.Props(new BlogIndexProps(tag, store.Tags(), store.Posts(tag)))
        .WithMetadata(new PageMetadata { Title = tag is null ? "Blog" : $"Posts tagged {tag}" }));
```

It merges over the files' metadata, so the layouts' title templates still apply: `Posts tagged dotnet · Netjes Blog`.

`AbsoluteTitle`, the counterpart of `title: { absolute }`, is a whole document title that templates do not wrap. Under a root layout with the template `%s · Netjes Blog`, `new PageMetadata { AbsoluteTitle = "Users · Back office" }` gives `Users · Back office`. A page package or a loader that composes the whole title uses it. When both `Title` and `AbsoluteTitle` are set, `AbsoluteTitle` wins.

`PageMetadata` has these properties:

- `Title`, `AbsoluteTitle`, `Description`, `Keywords`, `ThemeColor` and `Other`.
- `Robots`, for example `new PageMetadataRobots(Index: false)`.
- `Alternates`, with `Canonical` and `Languages`.
- `OpenGraph`, with `Title`, `Description`, `Url`, `SiteName`, `Type`, `Locale` and `Images`.
- `Twitter`, with `Card`, `Site`, `Creator` and `Images`. Each image is a `PageMetadataImage`, and a plain URL string converts to one.
- `Lang`, the document's language, described [below](#the-lang-attribute).

Icons and authors are set in the files only.

```csharp
.WithMetadata(new PageMetadata
{
    Title = post.Title,
    Description = post.Summary,
    Alternates = new PageMetadataAlternates(Canonical: $"https://blog.example/blog/{post.Slug}"),
    OpenGraph = new PageMetadataOpenGraph { Type = "article", Images = [new PageMetadataImage($"https://blog.example/img/{post.Slug}.png", 1200, 630, post.Title)] },
})
```

A layout loader's result can carry metadata too, but only the page loader's reaches the head. The exception is [`Lang`](#the-lang-attribute): a layout loader's sets the language of the pages below the layout.

When no Node sidecar is ready, the browser renders the page itself. The document Netjes writes then has:

- the title (`AbsoluteTitle` first, else `Title`), the description and the robots tag, from C# only;
- the links to the [icon and manifest files](#icons-and-the-manifest);
- the default viewport;
- the `lang` of `<html>`, as a server render writes it.

The layouts' templates and the files' metadata apply once the page has rendered, as [Rendering and streaming](rendering-and-streaming.md) describes.

## The `lang` attribute

`<html lang>` tells a screen reader which language to read the page in. It also tells the browser which dictionary, hyphenation and translation offer to use. Its value is `NetjesOptions.Lang` (`en` by default), or with [locale routing](routing.md#locales) the request's locale. A loader that knows the language of its pages, from their content or from the signed-in user, sets it with `PageMetadata.Lang`:

```csharp
// A back office in the language each user chose: its layout loader sets it for every page below it.
app.MapLayoutLoader("/back-office", (ClaimsPrincipal user, AccountStore accounts) =>
    Page.Props(new BackOfficeProps(user.Identity?.Name))
        .WithMetadata(new PageMetadata { Lang = accounts.LanguageOf(user) }));

// One post in Dutch on an English blog: the page loader's lang wins over its layouts'.
app.MapPageLoader("/blog/[slug]", (string slug, PostStore store) =>
    store.Find(slug) is { } post
        ? Page.Props(new PostProps(post)).WithMetadata(new PageMetadata { Title = post.Title, Lang = post.Language })
        : Page.NotFound());
```

- **Precedence.** The page loader's `Lang` wins, then the innermost layout loader's, then the request's locale, then `NetjesOptions.Lang`. `null` leaves the choice to the next one. A layout loader's `Lang` also holds for the not-found, error, forbidden and unauthorized pages rendered inside its layout.
- **First response.** The server writes it on `<html>`, in the document the sidecar renders (streamed or not) and in the one .NET writes when no sidecar is ready. See [When no sidecar is ready](rendering-and-streaming.md#when-no-sidecar-is-ready).
- **Client navigation.** A navigation sets the attribute for the page it shows, Back and Forward included, in the commit that shows the page, before the browser paints it. A page whose loaders give no lang returns to the root's value: its own locale, or `NetjesOptions.Lang`, the value a full load of its URL would have. After a Dutch post, the English blog index is `en` again. While a layout stays on screen and the router reuses its props, it keeps the lang its loader gave.
- **Your own changes.** The router changes the attribute only when the value changes from one page to the next. If your app sets `document.documentElement.lang` itself, in a script or an effect, that value holds only until Netjes's value changes. A page whose loader gives a lang, or a page in another locale, replaces it. The next page without one has the root's value, not yours.
- **Validation.** The value must have the shape of a BCP 47 language tag, such as `nl`, `en-GB` or `zh-Hant-TW`. Any other `Lang` throws `ArgumentException`, so a value from a user or a database cannot put anything else on `<html>`. Netjes checks the shape only: check a value from outside against your supported languages before you set it.
- **Page files.** A page file's `export const metadata` has no `lang`. The language comes from a loader, so it is also in the document .NET writes when the browser renders the page.

A part of a page in another language, such as a quote, says so in its own markup: `<blockquote lang="fr">`.

## Sitemap and robots

```csharp
var siteUrl = new Uri(app.Configuration["SiteUrl"] ?? "http://localhost:5080");
app.MapSitemap(siteUrl);
app.MapRobotsTxt(siteUrl);
app.MapPages();
```

`app.MapSitemap()` and `app.MapRobotsTxt()` take their URL from `Netjes:SiteUrl`, set as in [the metadata base](#the-metadata-base). Without it, they stop the app at startup with a message that says to set it.

`MapSitemap(siteUrl, cacheFor)` serves `/sitemap.xml`, the counterpart of `app/sitemap.ts`, from the route table. It lists:

- every page without parameters, with locale values from the supported cultures and other route values from `.StaticParams(...)`. See [Static export](static-export.md).

It leaves out:

- pages that require authorization, their own or through a fallback policy, unless they are `.AllowAnonymous()`;
- pages marked `.ExcludeFromSitemap()`. On a [page package's](page-packages.md) mount, it leaves out the package's pages, not the app's own pages under the prefix. A mount's `RequireAuthorization()` also keeps the package's pages out.

For a localized page, the sitemap lists the supported locale URLs that route to that page pattern on a `GET` with `Accept: text/html`:

- Each entry has an XHTML `link` with `rel="alternate"`, `hreflang` and `href` for each listed locale.
- A `StaticParams` row with an explicit locale lists that locale alone.
- The links use the [locale prefix mode](routing.md#alternate-locale-urls) and the same `x-default` rule as the page head.
- `NetjesLocalizationOptions.Alternates = false` omits the links and keeps the locale URLs.
- Each listed locale has its own `<url>` and counts toward the 50,000-URL limit. A page listed for three cultures counts as three URLs.

URLs are absolute, under `siteUrl` and the app's base path, with the base path percent-encoded as a URL path. Caching works like this:

- The list of pages is built at most once per `cacheFor` (an hour by default), so `StaticParams` does not run on every request.
- The XML is kept for the first eight base paths requested in each `cacheFor`. A normal app has one base path.
- When a client can choose the base path (an `X-Forwarded-Prefix` the app accepts from untrusted addresses), each further base path is built from the kept list on every request.
- A base path longer than 256 characters as the XML writes it (percent-encoded, with each `&` as `&amp;`) gets a 404 from `/sitemap.xml`, with `Cache-Control: no-store`, logged at debug level. Nothing is built, because every URL would repeat the base path and one small request could ask for a large answer.
- The sitemap is sent with `Cache-Control: public, max-age` set to `cacheFor`.

`MapRobotsTxt(siteUrl, disallow)` serves `/robots.txt`:

- one `Disallow` line for each path given, or `Allow: /` when none is given;
- a `Sitemap:` line with the URL `MapSitemap` is served at, which is `/sitemap.xml` under `siteUrl` and the app's base path.

Both endpoints allow anonymous requests. Both answer `HEAD` as well as `GET`, because crawlers and link checkers send `HEAD` too. A `HEAD` gets the status and headers of a `GET`, without the body, as [HEAD requests](routing.md#head-requests) describes. Each answers one spelling, as a page does. `/ROBOTS.TXT` and `/Sitemap.xml` get a 308 to `/robots.txt` and `/sitemap.xml`, and so do `/robots.txt/` and `/sitemap.xml/` under `TrailingSlash.Never`. See [One URL per page](routing.md#one-url-per-page).

`netjes export` writes both, as `sitemap.xml` and `robots.txt`: see [static export](static-export.md#sitemap-and-robotstxt).

- The exported sitemap lists only pages the export writes. It omits pages marked `.ExcludeFromExport()`, which the sitemap the app serves still lists.
- Both files take their URLs from the `siteUrl` of the environment the export runs in. That is Production unless `ASPNETCORE_ENVIRONMENT` says otherwise, as the [environment variables](../reference/cli.md#environment-variables) list. The example's `http://localhost:5080` fallback would publish links to localhost.
- The export warns about a loopback `siteUrl`. `SiteUrl=https://www.example.com npx netjes export` sets the right one.
- `.ExcludeFromExport()` on either call leaves its file out of the export.
- Leave out `MapRobotsTxt` when you leave out the sitemap, because `robots.txt` always names it.

Crawlers read `robots.txt` only at the host's root. Under a base path, serve the root file from whatever answers the root, with the `Sitemap:` line from the app's `robots.txt`. The `disallow` paths are written as given, so include the base path in them.

Keep `/_netjes/` out of `disallow`. `<Image>` serves every image through `/_netjes/image`, so a crawler that may not fetch it cannot index your images. The other endpoints there take posts (server actions and web vitals) or hand out an antiforgery token. A crawler needs neither.

## Third-party scripts: `<Script>`

`<Script>` loads a third-party script, like `next/script`. `afterInteractive` and `lazyOnload` scripts do not block the page, and `beforeInteractive` scripts run before the page's code.

- A script is added to the document once, by its `id` or `src`, however many components render it. Inline `beforeInteractive` code is the exception: the server writes it wherever a component renders it.
- An `afterInteractive` or `lazyOnload` script renders nothing where it stands. A `beforeInteractive` one is written into the [server-rendered document](#code-that-runs-before-the-first-paint).

```tsx
import { Script } from 'netjes';

<Script src="https://analytics.example/script.js" strategy="lazyOnload" onLoad={() => console.log('loaded')} />

<Script id="consent-defaults">{`window.dataLayer = window.dataLayer || [];`}</Script>
```

| `strategy` | When the script runs |
|---|---|
| `afterInteractive` (default) | Added once the page has hydrated. |
| `lazyOnload` | Added after the page's `load` event, when the browser is idle. |
| `beforeInteractive` | In a server-rendered document: inline code runs where it stands, as the parser reaches it, before what follows it is painted. An external script runs once the shell is parsed, in order with the others, before the page's own code and hydration. A component that mounts in the browser adds it as `afterInteractive` does. |

- Inline code goes in as the children, with an `id`, which a script without `src` needs.
- `onLoad` and `onError` are called once the script has loaded or failed, also for a component that renders a script another one added before it.
- Other attributes, such as `integrity`, `crossOrigin` or `data-*`, are set on the element.
- Under a [Content-Security-Policy](security.md) with a nonce, `<Script>` puts the page's nonce on the script. For an inline script of your own, read it with `useNonce()`.

### Code that runs before the first paint

A `beforeInteractive` script with inline code is written into the server's HTML where the component stands. The browser runs it as its parser reaches it, before it parses or paints anything below. Use it for code the first paint depends on, such as a theme read from storage and set on `<html>`:

```tsx
// app/layout.tsx
import { type LayoutProps, Script } from 'netjes';

const theme = `
  let theme = 'light';
  try { theme = localStorage.getItem('theme') ?? (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'); } catch {}
  document.documentElement.dataset.theme = theme;
`;

export default function RootLayout({ children }: LayoutProps) {
  return (
    <>
      <Script id="theme" strategy="beforeInteractive">{theme}</Script>
      {children}
    </>
  );
}
```

React leaves an attribute that such a script sets on `<html>` or `<body>` as it is when it hydrates the page, as [Layouts](routing.md#layouts) explains. After a hydration error, React renders the page in the browser instead and replaces the attributes of both elements with its own. The script does not run again.

- **Inline code runs early.** A browser runs inline code only once the stylesheets before it in the document have loaded. So it runs after the head's stylesheets and before the page's own code. Put it first in the root layout, as above. A script takes no focus, so a skip link after it is still the first element Tab reaches.
- **External scripts.** An external script (`src`) is preloaded from the head, so the browser fetches it while it parses the document. Once the shell is parsed, Netjes runs the external `beforeInteractive` scripts one after the other, in document order, with the page's nonce. They do not hold up the parser or the page's rendering: the page shows while they load.
- **Hydration waits for them.** The page's own modules run, and the page responds to clicks, once each external script has loaded or failed. A host that is slow to answer delays the page's interactivity.
- **Scripts the browser does not run.** A script with `noModule`, or with a `type` that is neither JavaScript nor `module`, is not preloaded and not waited for. An example is the `text/plain` a consent manager looks for. Netjes still adds it to the head with its `id` and attributes, where the consent manager finds it.
- **Order.** All inline code in the shell runs before any external script, so inline code cannot use what an external `beforeInteractive` script defines.
- **The page's modules.** A page with a `beforeInteractive` script runs its modules once the shell is parsed, not while the rest of the shell arrives. See [ADR 0044](../decisions/0044-before-interactive-scripts-run-before-the-pages-code.md).
- **Suspense.** Keep these scripts in the shell, outside any Suspense boundary that still waits when the shell goes out, a `loading.tsx` included. Inside such a boundary, inline code runs when the boundary's content arrives. An external script runs when that part of the page hydrates, after the page's code.
- **One place.** Render each script in one place, such as the root layout. A server-rendered document carries the inline code of every `beforeInteractive` script a component renders, so the same code rendered by two components runs twice. An external script runs once per `id`, or per `src` when it has no `id`, as with the other strategies.
- **Pages the browser renders itself.** This covers a page after a client navigation, a page rendered when no sidecar was ready, and a `createTestApp()` test. A component that mounts adds the script after it mounts, as `afterInteractive` does. A script the server's document already ran is not added again.
- **Callbacks.** `onLoad` and `onError` are called once an external script has loaded or failed. For inline code, `onLoad` is called after the component mounts.
- **Unsupported attributes.** `async`, `defer` and `type="module"` do not apply, and development warns about them. An external script runs in order whatever `async` and `defer` say. Inline code with `type="module"` would wait until the whole document is parsed.
- **Nonce-based policy.** The script carries the page's nonce.
- **Hash-based policy.** List the hash of the inline code as the document carries it. Netjes writes the `s` of `<script` and `</script` (in any case) as `\u0073` (`\u0053` for `S`), as React does in its own scripts, so the code cannot end its element. JavaScript reads that as the same letter in strings, template literals, regular expressions and names. The hash is of the text with the escape in it. Code without `<script` or `</script` is written as it is. A component that adds the code in the browser writes the same text, so one hash allows both paths.

`inlineScriptHashes` from `netjes/testing` lists the hash of each such script on a page, as [the document](testing.md#the-document) shows:

```ts
await inlineScriptHashes(await renderDocument(...));
```

An external script's host goes in `script-src`, as [security](security.md#hash-based) explains.
