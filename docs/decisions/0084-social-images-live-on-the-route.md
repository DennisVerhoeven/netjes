# 0084 – Social images live on the route

Status: accepted; extends [ADR 0072](0072-metadata-files-are-served-and-linked-by-the-server.md)

## Context

An app can share one image site-wide or use a different image for a section such as a blog. Root icons and the web app manifest already have file conventions, but a share image belongs to a route and its descendants. A crawler must be able to fetch it at the URL it reads in the page, under a base path and on a static host too.

## Decision

- An app route folder can hold `opengraph-image` and `twitter-image` in PNG, JPEG or GIF, with alt text in a sibling `.alt.txt`. The client build records their source paths in the metadata inventory and checks app page folders and ancestors for the 8 MiB and 5 MiB limits and conflicts with files copied from `public/`, including through linked directories. With page packages, the build stages readable candidates within the limits under `.vite/`. For possible mount folders, it records failures to list a folder, resolve an image link or read a candidate, as well as oversized images, without copying failed candidates. Production rejects those failures and checks public collisions only in folders that contribute to the merged route tree, once the app has mounted its packages. Icons and manifests stay root-only.
- Only the app's page folders and their ancestors contribute social images. Private folders, slots and the files inside page packages do not. The server matches an exact route URL for each image, without treating any part of the request as a path on disk. A group contributes no segment and grouped or dynamic folders add a stable folder hash to the filename. The link carries a hash query for the image bytes. These are public assets, independent of page authorization.
- The server sends one `fileMetadata` entry per contributing folder on document and navigation payloads. Files replace their folder layout's image lists per kind, including in folders without a layout. Deeper metadata can replace them, and explicit metadata from the page or its loader wins.
- Static export requests the images for the concrete exported routes and writes them at those URLs. It neither publishes the backing paths and alt files nor accepts a failed image response. Before writing, it rejects any included endpoint at a URL the live server serves as a social image, even for a page the export leaves out.

## Generated images

- An app may put `opengraph-image.tsx` or `twitter-image.tsx` (or `.jsx`) in an app page folder or its ancestor. The PNG URL uses the concrete page path, with a stable generator-folder hash for inherited, dynamic or grouped images. An app endpoint mapped at the exact PNG URL takes precedence over an inherited catch-all image. The generator receives its folder's route values and optional `MapMetadataImageLoader` props, never the page loader's props. The image loader binds route values, services and cancellation. Its size, type and alt text merge like static files.
- The Vite plugin checks the optional Satori and resvg-wasm peers at development startup and SSR build. The built sidecar imports only listed modules, describes them independently of rendering, and includes the rasterizer and Geist font only for apps with generators. No renderer enters the client build. Satori and resvg-wasm use MPL-2.0. Geist uses the SIL Open Font License.
- A generated image is its own endpoint and inherits the owning page's authorization metadata, including `[Authorize]`, policies and `AllowAnonymous`. ASP.NET Core authenticates and authorizes the actual image request and applies the fallback policy as it does to a page. An app that guards pages with exact-path middleware must include the image paths under those pages. No page or layout loader runs. The image loader decides whether there is an image for those route values. Its not-found always returns 404, even with a warm server cache.
- Opt-in output caching stores and serves only public images requested without a `Cookie` or `Authorization` header or an authenticated user. Images subject to authorization are never shared. The image loader still runs before each cache lookup and can add tags to cached renders. The renderer only resolves inline raster pictures and app-supplied font bytes. A stuck render causes the sidecar to restart. Client-rendered shells use already known descriptions, and a failed description lookup keeps the degraded payload out of caches.

## Alternatives considered

- **Draw cards in C#.** That would reuse the image processor but would need another layout engine and would not accept a generator written in JSX.
- **One global image in the document head.** Simple, but it cannot describe a section or change after a navigation.
- **Serve the app directory as static files.** It would publish source paths and make it too easy to expose unrelated files.
- **Require explicit metadata for every page.** It still works for a unique image per post, but makes a shared section image repetitive.

## Consequences

An app can add a default share image or override it in one branch without changing code. An app that needs a picture for only a signed-in visitor must not put that picture in a public metadata file. Each image links outside the internal framework path, so rules that block that path do not hide these image URLs.
