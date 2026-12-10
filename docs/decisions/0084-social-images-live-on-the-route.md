# 0084 – Social images live on the route

Status: proposed; extends [ADR 0072](0072-metadata-files-are-served-and-linked-by-the-server.md)

## Context

An app can share one image site-wide or use a different image for a section such as a blog. Root icons and the web app manifest already have file conventions, but a share image belongs to a route and its descendants. A crawler must be able to fetch it at the URL it reads in the page, under a base path and on a static host too.

## Decision

- An app route folder can hold `opengraph-image` and `twitter-image` in PNG, JPEG or GIF, with alt text in a sibling `.alt.txt`. The client build copies them and records their source paths in the metadata inventory. It checks the 8 MiB and 5 MiB limits and refuses a conflicting `public/` file. Icons and manifests stay root-only.
- Only the app's route folders contribute social images. Private folders, slots and page packages do not. The server matches an exact route URL for each image, without treating any part of the request as a path on disk. A group contributes no segment and grouped or dynamic folders add a stable folder hash to the filename. The link carries a hash query for the image bytes. These are public assets, independent of page authorization.
- The server sends one `fileMetadata` entry per contributing folder on document and navigation payloads. Files replace their folder layout's image lists per kind, including in folders without a layout. Deeper metadata can replace them, and explicit metadata from the page or its loader wins.
- Static export requests the images for the concrete exported routes and writes them at those URLs. It neither publishes the backing paths and alt files nor accepts a failed image response.

## Alternatives considered

- **One global image in the document head.** Simple, but it cannot describe a section or change after a navigation.
- **Serve the app directory as static files.** It would publish source paths and make it too easy to expose unrelated files.
- **Require explicit metadata for every page.** It still works for a unique image per post, but makes a shared section image repetitive.

## Consequences

An app can add a default share image or override it in one branch without changing code. An app that needs a picture for only a signed-in visitor must not put that picture in a public metadata file. Each image links outside the internal framework path, so rules that block that path do not hide these image URLs.
