# Metadata

This guide is for app developers. It covers what goes in a page's `<head>`: titles, descriptions, Open Graph and Twitter tags, canonical and alternate links, from page and layout files or from a C# loader; icons and the web app manifest as files; the viewport; and the metadata base that makes URLs absolute. It also covers `sitemap.xml` and `robots.txt`, and loading third-party scripts with `<Script>`. The API follows the Next.js Metadata API.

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

Netjes merges the metadata of the layouts above a page (outermost first), then the page's own, then what the page's C# loader sent, and writes the result as tags that React puts in the head. Each later one replaces what the earlier ones set, field by field: `openGraph`, `twitter`, `alternates`, `icons`, `appleWebApp` and `other` are merged key by key, everything else is replaced. On a client navigation the tags change with the page.

### Titles

`title` is a string, or an object:

| Title | Effect |
|---|---|
| `'Guestbook'` | Goes through the nearest `template` from a layout above. |
| `{ template: '%s · Docs' }` | In a layout: the first `%s` is replaced by the title of each page below it. |
| `{ default: 'Netjes Blog' }` | In a layout: the title of the pages below it that set none. In a layout or a page it goes through the nearest `template` from a layout above, like a string title, and never through a `template` in the same object. |
| `{ absolute: 'Home' }` | Used as it is, skipping every template. |

The Blog's docs layout nests a template inside the root one: `export const metadata: Metadata = { title: { template: '%s · Docs · Netjes Blog' } };` makes a docs page's title `Routing · Docs · Netjes Blog`.

A layout below the root can set a `default` as well. Say the Blog's docs layout set both a default and a template:

```tsx
// app/docs/layout.tsx
export const metadata: Metadata = { title: { default: 'Docs', template: '%s · Docs · Netjes Blog' } };
```

A docs page that sets no title is then `Docs · Netjes Blog`: the default goes through the root layout's template, `%s · Netjes Blog`, and not through the template beside it. A page's `title: 'Routing'` is still `Routing · Docs · Netjes Blog`, and so is `title: { default: 'Routing' }`, since a page's default goes through the nearest template above it like a string. To keep a title bare, set `absolute` instead of `default`: `{ absolute: 'Docs' }` is `Docs`, whatever templates are above it.

### Fields

| Field | Written as |
|---|---|
| `title` | `<title>` |
| `description` | `<meta name="description">` |
| `keywords` | `<meta name="keywords">`, joined with commas |
| `authors: [{ name, url? }]` | `<meta name="author">` per author (the name) |
| `robots` | `<meta name="robots">`: a string as it is, or `{ index, follow }` as `index, follow`, `noindex, nofollow` and so on |
| `alternates.canonical` | `<link rel="canonical">` |
| `alternates.languages: { 'nl': '/nl' }` | `<link rel="alternate" hreflang>` per language |
| `openGraph` | `og:title`, `og:description`, `og:url`, `og:site_name`, `og:type`, `og:locale`, and `og:image` per image, each followed by its `og:image:width`, `og:image:height` and `og:image:alt` when set |
| `twitter` | `twitter:card`, `twitter:site`, `twitter:creator`, `twitter:title`, `twitter:description`, and `twitter:image` per image, each followed by its `twitter:image:alt` when set |
| `icons: { icon, apple }` | `<link rel="icon">`, `<link rel="apple-touch-icon">`. Prefer [icon files](#icons-and-the-manifest) |
| `themeColor` | `<meta name="theme-color">`, unless `viewport.themeColor` is set ([the viewport](#the-viewport)) |
| `manifest` | `<link rel="manifest">`, unless the app has a [manifest file](#icons-and-the-manifest) |
| `appleWebApp: { capable, title, statusBarStyle, startupImage }` | `<meta name="mobile-web-app-capable" content="yes">` when `capable`, `apple-mobile-web-app-title`, `apple-mobile-web-app-status-bar-style`, and `<link rel="apple-touch-startup-image">` per startup image (a URL or `{ url, media }`) |
| `metadataBase` | No tag: the base relative URLs resolve against ([the metadata base](#the-metadata-base)) |
| `other: { name: content }` | `<meta name content>` per entry |

An image's `alt` is written only when it is not empty, and its `width` and `height` only when they are above zero. The canonical and alternate URLs, `og:url` and the Open Graph and Twitter images are made absolute against the [metadata base](#the-metadata-base); every other URL is written as given.

Another case of a page's literal segments, and with `TrailingSlash.Never` a trailing slash, is redirected to the file's spelling, so a crawler that follows such a link indexes the page once ([One URL per page](routing.md#one-url-per-page)). Each query string is still a URL of its own, though, so a page reached with query strings that show the same content, such as `?utm_source=newsletter` or a sort order, names the URL to index with `alternates.canonical`: `export const metadata: Metadata = { alternates: { canonical: '/blog' } }`, or `Alternates` in a loader's `PageMetadata` when the URL has route values.

### Open Graph and Twitter

`openGraph.images` and `twitter.images` take one image or an array of them, as in Next.js: each is a URL, as a string or a `URL`, or `{ url, width, height, alt }` with the details optional. An empty entry, or an image with an empty URL, is left out.

Once the layouts', the page's and the C# metadata are merged, the link preview tags that are not set fill in as they do in Next.js:

- With `openGraph` metadata, `og:title` and `og:description` take the page's title and description where `openGraph` sets none.
- With `openGraph` or `twitter` metadata, `twitter:title`, `twitter:description` and the `twitter:image` tags take the Open Graph title, description and images that `twitter` does not set, and the page's title and description where there is no Open Graph one either. A title taken this way does not go through a template again: an Open Graph title is used as set, the page's title as its layouts' templates made it.
- Where `twitter` sets no `card`, `twitter:card` is `summary_large_image` when `twitter.images` has an image and `summary` when it has none; with no `twitter` metadata at all, the Open Graph images decide. So `twitter: { site: '@acme' }` next to Open Graph images writes a `summary` card with those images: set `card: 'summary_large_image'` for the large one.

An empty title or description counts as not set, so it takes the fallback, and no `og:` or `twitter:` title or description tag is written empty. An empty `twitter.images` list does count as set: it keeps the Open Graph images out of the Twitter tags, and the card is `summary` unless `twitter` sets one.

### Social image files

Put `opengraph-image.png` or `twitter-image.png` in an app route folder to set a share image for that folder and its descendants. Use lower-case names with `.png`, `.jpg`, `.jpeg` or `.gif`. Use one file per kind in a folder. An optional UTF-8 `opengraph-image.alt.txt` or `twitter-image.alt.txt` in the same folder gives the image's alt text. Surrounding whitespace is trimmed. Blank alt text and alt text files over 64 KiB are ignored.

For example, `app/opengraph-image.png` sets the site's default. `app/blog/opengraph-image.jpg` replaces it for the blog, even if `app/blog/` has no layout. `app/blog/[slug]/twitter-image.png` sets a Twitter image for each post using the same file. Each kind merges independently. Netjes applies a folder's file after that folder's layout metadata, then continues with deeper folders. The page's `export const metadata` and the C# loader's `.WithMetadata(...)` still win for any image list they set, including an empty list.

Netjes supplies the Open Graph image type and the dimensions it can read from the header. The tags appear on the server-rendered page and update after client navigation. Set [`Netjes:SiteUrl`](#the-metadata-base) so crawlers get absolute URLs. Images are served next to their route, such as `/blog/opengraph-image.jpg?…`, under the app's base path. A group does not add a URL segment. Grouped and dynamic folders add a short folder hash to the filename to distinguish their images. Dynamic segments use actual route values. An image in a locale folder keeps its locale segment even if that locale's pages omit the prefix.

These are public static files, even when the page requires sign-in. A folder contributes images only if it holds a page or is an ancestor of one. Private folders and parallel route slots do not supply social image files. A mounted page inherits them from the app's route folders, not from inside the page package. Use a generator or set an explicit image URL when each route value needs a different picture.

Open Graph images are limited to 8 MiB and Twitter images to 5 MiB. A file in `public/`, including one under a linked directory, must not use a social image's build path or public URL. The client build checks app page folders and their ancestors. For folders that might only contribute to mounted pages, the build records folders it cannot list and image candidates it cannot resolve or read, including broken or looping links. It also records oversized images. It does not copy failed candidates. These failures stop production startup only if the mount uses the folder. The server also checks those folders for conflicts with the public files once the mount paths are known. [Static export](static-export.md#social-image-files) writes files at their concrete image URLs.

### Generated social images

To draw a different card for each post, put `opengraph-image.tsx` next to the page. Use `twitter-image.tsx` for a Twitter-only card, or let Twitter fall back to Open Graph. Both also accept `.jsx`. Install the optional peers in the app that builds the image.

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

If the card needs data, give it its own C# loader before `app.MapPages()`. The route pattern names the app folder and the filename without its extension. The image loader never runs when someone requests just the page.

```csharp
app.MapMetadataImageLoader("/blog/[slug]/opengraph-image",
    async (string slug, PostStore posts) =>
        await posts.FindPublicAsync(slug) is { } post
            ? Page.Props(new { post.Title }).WithCacheTags($"post:{slug}")
            : Page.NotFound())
    .CachePage(TimeSpan.FromMinutes(10));
```

The generator receives `{ params, props }`, where `params` holds the generator folder's route values and `props` is the C# image result serialized with the app's JSON settings. Without an image loader, `props` is empty. Image loaders bind route values and services, not query strings, headers, the HTTP request or custom `BindAsync` parameters. `Page.NotFound()` returns a plain 404.

The URL is under the concrete page's path, even when the generator is inherited. An image in a grouped or dynamic folder, or inherited from an ancestor, has a short hash of the generator folder in its filename. Follow the URL from the metadata instead of constructing it. Use app page folders or their ancestors. Generators inside page packages, private folders, parallel slots and catch-all folders are not supported. An ancestor outside a catch-all can still supply an image for a concrete address that the catch-all page answers. If the app maps an exact endpoint at that PNG URL, the app's endpoint takes precedence over the inherited catch-all image. Keep either a static image or a generator of each kind per folder. Restart development after adding or removing a generator.

The image merges into metadata just like a static file. Explicit page metadata still wins. Export `alt` for a short label and `size` to change the default 1200 × 630 dimensions. The PNG produced by `ImageResponse` must match that size. The limits are 4096 pixels per side, 4,194,304 pixels total, and 8 MiB for Open Graph or 5 MiB for Twitter.

`ImageResponse` draws JSX through Satori's CSS subset and ships with Geist Regular. It supports plain function components, not React providers or hooks. To use a font from your app, import a TTF or OTF with Vite's `?inline` suffix and pass the decoded bytes. This keeps the font available in the server build without exposing a URL for it.

```tsx
import brandFont from './Brand-Regular.ttf?inline';

// In the generator, alongside width and height:
const bytes = Uint8Array.from(atob(brandFont.slice(brandFont.indexOf(',') + 1)), char => char.charCodeAt(0));
const fonts = [{ name: 'Brand', data: bytes.buffer }];
```

Pass `fonts` to `new ImageResponse(card, { ...size, fonts })` and set `fontFamily: 'Brand'` on the card. Pictures must be inline raster data URLs. If a card needs a picture, read it from a trusted source in C# and pass its bytes as a data URL. `loadAdditionalAsset` lets an app provide embedded emoji and fallback fonts. There is no emoji CDN option.

The image is its own endpoint. Netjes checks the concrete page URL with live routing, including the default-locale rewrite, before authorization, cache lookup or the image loader. When several generated images match a PNG URL, the concrete page owner supplies the image if it has a matching generator. If a generated endpoint wins the PNG URL and its page does not own the concrete page URL, it returns 404. The image inherits its owning page's authorization metadata, including `[Authorize]`, named policies and `AllowAnonymous`. The app's authentication and authorization middleware evaluate the real image request, and the fallback policy applies as it does to the page. Other middleware sees the image's own path. If your middleware guards a page by exact path, have it guard that page's image paths too. Put those guards before `UseOutputCache()` so they also run on cache hits. An image keeps its locale segment even when the default-locale page is unprefixed.

Page and layout loaders do not run for an image. If a dynamic resource may not exist, check for it in the image loader. A `Page.NotFound()` from that loader gives a plain 404, even if a cached image exists. Without a mapped loader, there is no per-resource existence check.

Do not mark an image endpoint `.ShortCircuit()`. Use `CachePage` only for cards whose data is public and independent of the visitor. An image inherits its page endpoint's cache conventions unless configured separately on the image loader. The image uses the shared output cache and can send `Cache-Control: public` only if no authorization policy applies and the request has no `Cookie` or `Authorization` header or authenticated user. The image loader runs before every server cache lookup, but the generator does not run on a hit. A browser, CDN or crawler with a cached copy can reuse it without running the app's checks. [Tag eviction](caching.md#tags-from-loaders) clears the server cache, not those external copies. See [deployment and sizing](deployment.md#generated-social-images).

### Special pages

`not-found.tsx`, `error.tsx`, `forbidden.tsx` and `unauthorized.tsx` export `metadata` too, and the layouts' title templates apply to them. An `error.tsx`'s metadata applies when the server renders it; an error caught in the browser keeps the page's title.

### `<title>` and `<meta>` elements

React 19 hoists `<title>`, `<meta>` and `<link>` elements rendered anywhere into the head, so a component can render them itself. Below a layout that sets a title, use `metadata` instead: the layout's title is still written, so a `<title>` element makes a second one.

## Icons and the manifest

Icon and manifest files at the root of `app/` are served at the site root and linked from every page, as in Next.js. No `<link>` tags and no `metadata.icons` are needed:

| File | Served at | Linked as |
|---|---|---|
| `favicon.ico` | `/favicon.ico` | `<link rel="icon" href="/favicon.ico" sizes="any">` |
| `icon.ico`, `icon.png`, `icon.svg`, `icon.jpg`, `icon.jpeg`, and `icon1.png`, `icon2.png` and on | the same name | `<link rel="icon" href="/icon.png?…" type="image/png" sizes="32x32">`; an SVG is `sizes="any"` |
| `apple-icon.png`, `apple-icon.jpg`, `apple-icon.jpeg`, and `apple-icon1.png` and on | the same name | `<link rel="apple-touch-icon" href="/apple-icon.png?…" type="image/png" sizes="180x180">` |
| `manifest.webmanifest` or `manifest.json` | the same name | `<link rel="manifest" href="/manifest.webmanifest">` (the `.webmanifest` one when both are there) |

- An icon's link carries a hash of its content (`?` and 16 hex digits), so a browser fetches a changed icon at once; `favicon.ico` and the manifest keep their plain URLs. `sizes` is read from the file: a PNG's header, each size in an ICO, a JPEG's frame. A file it cannot read gets no `sizes`.
- Under a [base path](routing.md#base-path) the links carry it, and the files are served there.
- Only these names, in lower case, at the root of `app/` count. A file of such a name in a folder below it, or in a [page package](page-packages.md), is neither served nor linked, and the app logs a route warning naming it. This convention serves no other file from `app/`: not a page, not a stylesheet, not another spelling of these names. See [Social image files](#social-image-files) for the separate route-level convention.
- In development Netjes serves them from `app/`. `npm run build` copies them into `dist/client`, with a list of them that production links, so production links the same files: never one that only `public/` has.
- A file of the same name in `public/` would be served in its place: the app stops at startup in development, and the build fails, naming both.
- The document .NET writes when no sidecar is ready links them too.
- A layout's `metadata.icons` still writes its own links, next to the files'. Use one or the other: in development the browser console says so when a page has both.

Inside `manifest.webmanifest`, write URLs relative to it (`"start_url": "."`, `"src": "icon.svg"`) so they hold under a base path too.

Why the server serves and links these files: [ADR 0072](../decisions/0072-metadata-files-are-served-and-linked-by-the-server.md). For an app people add to their home screen, see [An installable app](#an-installable-app).

## The viewport

Every document has exactly one `<meta name="viewport">`, `width=device-width, initial-scale=1` unless a layout or a page sets another with `export const viewport`, the counterpart of Next.js's:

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

- The layouts' viewports and the page's merge as metadata does, outermost first, field by field: a page's `maximumScale` replaces the layout's and keeps the rest.
- `width`, `height`, `initialScale`, `minimumScale`, `maximumScale`, `userScalable` (`user-scalable=yes` or `no`), `viewportFit` and `interactiveWidget` go into the viewport tag. `themeColor`, one color or one per `media` query, writes a `theme-color` tag each and wins over `metadata.themeColor`. `colorScheme` writes `<meta name="color-scheme">`.
- A route that exports no `metadata` gets the viewport too, and so does every not-found, error and global-error page, the document of a client render, and `renderDocument` in tests.
- Don't render a `<meta name="viewport">` yourself: the document would have two. Move it to `export const viewport`. A `viewport` in `metadata.other`, or in `PageMetadata.Other` from C#, is left out, with a warning in development.

Why every document has one viewport tag: [ADR 0073](../decisions/0073-siteurl-is-the-metadata-base-and-every-document-has-one-viewport-tag.md).

## An installable app

An app people add to their home screen, and that opens without a network, is the files and settings of this guide together with a worker from the [offline guide](offline.md):

- **The manifest and the icons**, as files at the root of `app/` ([icons and the manifest](#icons-and-the-manifest)): `manifest.webmanifest`, an `icon.svg` or PNG icons, and an `apple-icon.png`, which iOS uses for the home screen. Netjes links all of them from every page. Write the manifest's URLs relative to it, so they hold under a base path too:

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

- **`viewport`** in the root layout: `themeColor` for the browser's toolbar and, to draw under a notch, `viewportFit: 'cover'` (then pad the page with `env(safe-area-inset-*)`).
- **`metadata.appleWebApp`**, for iOS: `capable`, a `title` for the icon, the `statusBarStyle` and `startupImage`s ([fields](#fields)).

  ```tsx
  // app/layout.tsx
  export const metadata: Metadata = {
    title: { default: 'Field notes', template: '%s · Field notes' },
    appleWebApp: { capable: true, title: 'Field notes', statusBarStyle: 'black-translucent' },
  };
  export const viewport: Viewport = { themeColor: '#b4441f', viewportFit: 'cover' };
  ```

- **The start page, opted in to offline.** The manifest's `start_url` is the page the installed app opens. Mark that page `.AvailableOffline()`, and, online with the worker in control, load it as a document (a full page load or a reload of the `start_url`: the load that registers the worker is not stored, the next one is) or call `await keepOffline('/')` (the path of the `start_url`). Following a Netjes `<Link>` to it stores only its payload, so an offline launch could still show the fallback page. `"."` is the base path's root. Point `start_url` at the page itself: the worker stores no redirect, so a `start_url` that redirects (a path without a locale under `MapLocaleRedirect`, say) is not stored, and a page is stored under its URL with the query string, so a `start_url` with one is a page of its own.
- **The worker.** `netjes({ serviceWorker: 'sw.ts' })` builds it to `/sw.js` and `registerServiceWorker()` installs it ([putting it in an app](offline.md#putting-it-in-an-app)). Give it a `fallback` page for the pages it has no copy of ([the fallback page](offline.md#the-fallback-page)). Netjes writes no worker and marks no page for you: without them an installed app needs the network, as a bookmark does.

The [Blog example](../../examples/Blog/README.md) shows the manifest, the icons, an opted-in start page and the worker; its layout sets neither `viewport` nor `metadata.appleWebApp`, which are yours to add as above.

## The metadata base

Link previews and search engines need absolute URLs. Set the site's public URL once, in configuration:

```json
{ "Netjes": { "SiteUrl": "https://blog.example" } }
```

The relative URLs in a page's metadata, from its files or from C#, then resolve against it: `alternates.canonical`, each of `alternates.languages`, `openGraph.url` and the Open Graph and Twitter images. A path that starts with `/` goes under the app's base path, unless it starts with it already, as `<Link>` does: with the base path `/docs`, `{ alternates: { canonical: '/intro' } }` is `https://blog.example/docs/intro`. Absolute URLs stay as they are.

- `metadata.metadataBase`, a string or a `URL`, in a layout or a page, replaces `SiteUrl` for the pages below it; `metadataBase: null` turns resolution off.
- Without either, the URLs stay as given, and in development the browser console warns once about a relative `og:image` or `twitter:image`, which no link preview can load.
- `SiteUrl` is an absolute `http` or `https` URL without a query or fragment; another value stops the app at startup. Netjes never takes it from the request's `Host`, which a client chooses.
- `MapSitemap()` and `MapRobotsTxt()` without a URL use it too ([sitemap and robots](#sitemap-and-robots)).

## Metadata from C#

For a title or description that depends on data, the loader sends it with `.WithMetadata(...)`, the counterpart of Next.js's `generateMetadata`:

```csharp
app.MapPageLoader("/blog", (string? tag, PostStore store) =>
    Page.Props(new BlogIndexProps(tag, store.Tags(), store.Posts(tag)))
        .WithMetadata(new PageMetadata { Title = tag is null ? "Blog" : $"Posts tagged {tag}" }));
```

It is merged over the files' metadata, so the layouts' title templates still apply: `Posts tagged dotnet · Netjes Blog`. A title that is the whole document title, one the layouts' templates must not wrap, is `AbsoluteTitle`, the counterpart of `title: { absolute }`: `new PageMetadata { AbsoluteTitle = "Users · Back office" }` is `Users · Back office` under a root layout with the template `%s · Netjes Blog`. A page package that sends its own full titles, or a loader that composes the whole title, uses it. When both `Title` and `AbsoluteTitle` are set, `AbsoluteTitle` is the title. `PageMetadata` has `Title`, `AbsoluteTitle`, `Description`, `Keywords`, `Robots` (`new PageMetadataRobots(Index: false)`), `Alternates` (`Canonical`, `Languages`), `OpenGraph` (`Title`, `Description`, `Url`, `SiteName`, `Type`, `Locale`, `Images`), `Twitter` (`Card`, `Site`, `Creator`, `Images`; each image is a `PageMetadataImage`, and a plain URL string converts to one), `ThemeColor`, `Other` and `Lang`, the document's language ([below](#the-lang-attribute)). Icons and authors are set in the files only.

```csharp
.WithMetadata(new PageMetadata
{
    Title = post.Title,
    Description = post.Summary,
    Alternates = new PageMetadataAlternates(Canonical: $"https://blog.example/blog/{post.Slug}"),
    OpenGraph = new PageMetadataOpenGraph { Type = "article", Images = [new PageMetadataImage($"https://blog.example/img/{post.Slug}.png", 1200, 630, post.Title)] },
})
```

A layout loader's result can carry metadata too, but only the page loader's reaches the head. Its `Lang` is the one exception: it sets the language of the pages below the layout ([below](#the-lang-attribute)).

If no Node sidecar is ready and the browser renders the page itself, the document Netjes writes has the title (`AbsoluteTitle` first, else `Title`), description and robots from C# only, the links to the [icon and manifest files](#icons-and-the-manifest), the default viewport, and the `lang` of `<html>` as a server render writes it; the layouts' templates and the files' metadata apply once the page has rendered ([Rendering and streaming](rendering-and-streaming.md)).

## The `lang` attribute

`<html lang>` tells a screen reader which language to read the page in, and the browser which dictionary, hyphenation and translation offer to use. It is `NetjesOptions.Lang`, `en` by default, or with [locale routing](routing.md#locales) the request's locale. A loader that knows the language of its pages, from their content or from the signed-in user, sets it with `PageMetadata.Lang`:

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

- The page loader's `Lang` wins, then the innermost layout loader's, then the request's locale, then `NetjesOptions.Lang`. A layout loader's also holds for the not-found, error, forbidden and unauthorized pages rendered inside its layout. `null` leaves the choice to the next one.
- The server writes it on `<html>` in the first response: in the document the sidecar renders, streamed or not, and in the one .NET writes when no sidecar is ready ([When no sidecar is ready](rendering-and-streaming.md#when-no-sidecar-is-ready)).
- A client navigation sets the attribute for the page it shows, Back and Forward included, in the commit that shows the page, before the browser paints it. A page that none of its loaders gives a lang returns to the root's: its own locale, or `NetjesOptions.Lang`, the value a full load of its URL would have. So after a Dutch post, the English blog index is `en` again. While a layout stays on screen and the router reuses its props, it keeps the lang its loader gave.
- The router changes the attribute only when that value changes from one page to the next. An app that sets `document.documentElement.lang` itself, in a script or an effect, keeps its value only until Netjes's value changes: a page whose loader gives a lang, or a page in another locale, replaces it, and a page without one after that has the root's value, not the app's.
- The value must have the shape of a BCP 47 language tag, such as `nl`, `en-GB` or `zh-Hant-TW`: any other `Lang` throws `ArgumentException`, so a value from a user or a database can put nothing else on `<html>`. Netjes checks the shape only, so check a value from outside against the languages you support before you set it.
- A page file's `export const metadata` has no `lang`. The language comes from a loader, which knows the user and the content, and so it is also in the document .NET writes when the browser renders the page.
- A part of a page in another language, such as a quote, says so in its own markup as usual: `<blockquote lang="fr">`.

## Sitemap and robots

```csharp
var siteUrl = new Uri(app.Configuration["SiteUrl"] ?? "http://localhost:5080");
app.MapSitemap(siteUrl);
app.MapRobotsTxt(siteUrl);
app.MapPages();
```

With `Netjes:SiteUrl` set ([the metadata base](#the-metadata-base)), `app.MapSitemap()` and `app.MapRobotsTxt()` take their URL from it. Without it, they stop the app at startup with a message that says to set it.

`MapSitemap(siteUrl, cacheFor)` serves `/sitemap.xml`, the counterpart of `app/sitemap.ts`, from the route table:

- every page without parameters, with locale values from the supported cultures and other route values from `.StaticParams(...)` ([Static export](static-export.md));
- not the pages that require authorization, their own or through a fallback policy, unless they are `.AllowAnonymous()`;
- not the pages marked `.ExcludeFromSitemap()`. On a [page package's](page-packages.md) mount it leaves out the package's pages, which a mount's `RequireAuthorization()` also keeps out, and not the app's own pages under the prefix.

For a localized page, the sitemap lists the supported locale URLs that route to that page pattern on a `GET` with `Accept: text/html`. Each entry includes an XHTML `link` with `rel="alternate"`, `hreflang` and `href` for each listed locale. A `StaticParams` row with an explicit locale lists that locale alone. The links use the [locale prefix mode](routing.md#alternate-locale-urls) and the same `x-default` rule as the page head. Set `NetjesLocalizationOptions.Alternates = false` to omit the links while keeping the locale URLs in the sitemap. Each listed locale has its own `<url>` and counts toward the 50,000-URL limit. A page listed for three cultures counts as three URLs.

URLs are absolute, under `siteUrl` and the app's base path, with the base path percent-encoded as a URL path. The list of pages is built at most once per `cacheFor` (an hour by default), so `StaticParams` does not run on every request. The XML is kept for the first eight base paths it is requested under in each `cacheFor`, which is one in a normal app. When the base path can come from a client (an `X-Forwarded-Prefix` the app accepts from untrusted addresses), any further one is built from the kept list on each request instead. Under a base path longer than 256 characters as the XML writes it (percent-encoded, with each `&` as `&amp;`), `/sitemap.xml` is not found (404, `Cache-Control: no-store`, logged at debug level) and nothing is built: every URL would repeat the base path, so one small request could ask for a large answer. The sitemap itself is sent with `Cache-Control: public, max-age` set to `cacheFor`.

`MapRobotsTxt(siteUrl, disallow)` serves `/robots.txt`: `Disallow` for each path given (or `Allow: /` when none is), and a `Sitemap:` line with the URL `MapSitemap` is served at: `/sitemap.xml` under `siteUrl` and the app's base path. Both endpoints allow anonymous requests. Both answer `HEAD` as well as `GET`, since crawlers and link checkers send `HEAD` too: a `HEAD` gets the status and headers of a `GET`, without the body ([HEAD requests](routing.md#head-requests)). Each answers one spelling, as a page does: `/ROBOTS.TXT` and `/Sitemap.xml` get a 308 to `/robots.txt` and `/sitemap.xml`, and so do `/robots.txt/` and `/sitemap.xml/` under `TrailingSlash.Never` ([One URL per page](routing.md#one-url-per-page)).

`netjes export` writes both, as `sitemap.xml` and `robots.txt` ([static export](static-export.md#sitemap-and-robotstxt)). The exported sitemap lists only pages the export writes, so it leaves out the pages marked `.ExcludeFromExport()`, which the sitemap the app serves still lists. Both files take their URLs from the `siteUrl` of the environment the export runs in, Production unless `ASPNETCORE_ENVIRONMENT` says otherwise ([environment variables](../reference/cli.md#environment-variables)), so the example's `http://localhost:5080` fallback would publish links to localhost: the export warns about a loopback `siteUrl`, and `SiteUrl=https://www.example.com npx netjes export` sets the right one. `.ExcludeFromExport()` on either call leaves its file out of the export. Leave `MapRobotsTxt` out too when you leave the sitemap out, since `robots.txt` always names it.

Crawlers read `robots.txt` only at the root of the host. Under a base path, serve the root file from whatever answers the root, with the `Sitemap:` line from the app's own `robots.txt`. The `disallow` paths are written as given, so include the base path in them.

Leave `/_netjes/` out of `disallow`. `<Image>` serves every image through `/_netjes/image`, so a crawler that may not fetch it cannot index your images. The other endpoints there take posts (server actions and web vitals) or hand out an antiforgery token, which a crawler has no use for.

## Third-party scripts: `<Script>`

`<Script>` loads a third-party script, like `next/script`: `afterInteractive` and `lazyOnload` scripts do not block the page, and `beforeInteractive` ones run before the page's code. Each script is added to the document once, by its `id` or `src`, however many components render it, except inline `beforeInteractive` code, which the server writes wherever a component renders it. An `afterInteractive` or `lazyOnload` script renders nothing where it stands; a `beforeInteractive` one is written into the server-rendered document ([below](#code-that-runs-before-the-first-paint)).

```tsx
import { Script } from 'netjes';

<Script src="https://analytics.example/script.js" strategy="lazyOnload" onLoad={() => console.log('loaded')} />

<Script id="consent-defaults">{`window.dataLayer = window.dataLayer || [];`}</Script>
```

| `strategy` | When the script runs |
|---|---|
| `afterInteractive` (default) | Added once the page has hydrated. |
| `lazyOnload` | Added after the page's `load` event, when the browser is idle. |
| `beforeInteractive` | In a server-rendered document: inline code runs where it stands, as the parser reaches it, before what follows it is painted; an external script runs once the shell is parsed, in order with the others, before the page's own code and hydration. A component that mounts in the browser adds it as `afterInteractive` does. |

- Inline code goes in as the children, with an `id`, which a script without `src` needs.
- `onLoad` and `onError` are called once the script has loaded or failed, also for a component that renders a script another one added before it.
- Other attributes, such as `integrity`, `crossOrigin` or `data-*`, are set on the element.
- Under a [Content-Security-Policy](security.md) with a nonce, `<Script>` puts the page's nonce on the script. For an inline script of your own, read it with `useNonce()`.

### Code that runs before the first paint

A `beforeInteractive` script with inline code is written into the server's HTML where the component stands, so the browser runs it as its parser reaches it, before it parses or paints anything below it. That is the place for code the first paint depends on, such as a theme read from storage, set on `<html>` before any of the page shows:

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

React leaves an attribute that such a script sets on `<html>` or `<body>` as it is when it hydrates the page ([Layouts](routing.md#layouts)). After a hydration error, React renders the page in the browser instead and replaces the attributes of both elements with its own, and the script does not run again.

- A browser runs inline code only once the stylesheets before it in the document have loaded, so it runs after the head's stylesheets, and before the page's own code. Put it first in the root layout, as above; a script takes no focus, so a skip link after it is still the first element Tab reaches.
- An external script (`src`) is preloaded from the head, so the browser fetches it while it parses the document. Once the shell is parsed, Netjes runs the external `beforeInteractive` scripts in it one after the other, in the order they stand in the document, with the page's nonce. They do not hold up the parser or the page's rendering: the page shows while they load. Hydration waits for them: the page's own modules run, and the page responds to clicks, once each of them has loaded or failed, so a host that is slow to answer delays the page's interactivity. A script the browser does not run, one with `noModule` or a `type` that is neither JavaScript nor `module`, such as the `text/plain` a consent manager looks for, is not preloaded and not waited for. It is still added to the head, with its `id` and attributes, where the consent manager finds it.
- All the inline code in the shell runs before any external script, so inline code cannot use what an external `beforeInteractive` script defines.
- A page with a `beforeInteractive` script runs its own modules once the shell is parsed, instead of while the rest of the shell arrives ([ADR 0044](../decisions/0044-before-interactive-scripts-run-before-the-pages-code.md)).
- Keep these scripts in the shell, outside any Suspense boundary that may still wait when the shell goes out (a `loading.tsx` included). In such a boundary, inline code runs when the boundary's content arrives, and an external script runs when that part of the page hydrates, not before the page's code.
- Render each one in one place, such as the root layout: a server-rendered document carries the inline code of every `beforeInteractive` script a component renders, so the same code rendered by two components runs twice. An external script runs once per `id`, or `src` when it has none, as with the other strategies.
- On a page the browser renders itself (after a client navigation, when no sidecar was ready, or in a `createTestApp()` test) a component that mounts adds the script after it mounts, as `afterInteractive` does. A script the server's document already ran is not added again.
- `onLoad` and `onError` are called once an external script has loaded or failed, and `onLoad` once inline code has run, after the component mounts.
- `async`, `defer` and `type="module"` do not apply. In development Netjes warns about them: an external script runs in order whatever `async` and `defer` say, and inline code with `type="module"` would wait until the whole document is parsed.
- Under a nonce-based policy the script carries the page's nonce. Under a hash-based one, list the hash of the inline code as the document carries it: Netjes writes the `s` of `<script` and `</script` (in any case) as `\u0073` (`\u0053` for `S`), as React does in its own scripts, so the code cannot end its element. JavaScript reads that as the same letter in strings, template literals, regular expressions and names, and the hash is of the text with it. Code without `<script` or `</script` in it is written as it is. A component that adds the code in the browser writes the same text, so the one hash allows it on both paths. `await inlineScriptHashes(await renderDocument(...))` from `netjes/testing` lists the hash of each such script on a page ([the document](testing.md#the-document)), and an external script's host goes in `script-src` ([security](security.md#hash-based)).
