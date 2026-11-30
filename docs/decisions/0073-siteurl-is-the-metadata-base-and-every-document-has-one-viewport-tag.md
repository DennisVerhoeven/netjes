# 0073 – SiteUrl is the metadata base, and every document has one viewport tag

Status: accepted

## Context

Link previews and search engines need absolute URLs in `og:image`, `og:url`, the canonical link and the language alternates. Apps wrote them absolute by hand, often from a configuration value they also passed to `MapSitemap(siteUrl)`. Next.js resolves relative ones against `metadataBase`. A server can be tempted to take the base from the request's `Host`, but a client chooses that header, so a cached page could carry another site's URLs.

`Document` wrote `<meta name="viewport" content="width=device-width, initial-scale=1">` itself. A page that needed another viewport (`viewport-fit=cover` for a notch, a theme color per color scheme) rendered a second tag, and browsers read the first or the last depending on the browser. Next.js sets these with `export const viewport`.

## Decision

- `NetjesOptions.SiteUrl` (`Netjes:SiteUrl`) is the site's public URL, validated at startup as an absolute `http` or `https` URL without a query, a fragment or credentials. Netjes never takes it from the request. It travels as `document.siteUrl`.
- `resolveMetadata` resolves the relative URLs of `alternates.canonical`, `alternates.languages`, `openGraph.url` and the Open Graph and Twitter images against `metadata.metadataBase`, or else `SiteUrl`, followed by the base path. A root-relative path gets the base path unless it starts with it, as `<Link>` does. `metadataBase: null` turns resolution off; absolute URLs stay. Without a base, URLs stay as given, and development warns once about a relative image.
- `MapSitemap()` and `MapRobotsTxt()` without a URL use `SiteUrl` and throw at startup without one; the export warns when `SiteUrl` is a loopback address.
- `export const viewport` in layouts and pages is read next to `metadata` and merged the same way. The route tree writes the head for every route, metadata or not: exactly one viewport tag (default `width=device-width, initial-scale=1`), a `theme-color` tag per color (`viewport.themeColor` over `metadata.themeColor`) and `color-scheme`. `Document` writes none. The client-render shell keeps the default, which React replaces when it renders the document.

## Alternatives considered

- **The base from the request's `Host` or forwarded headers.** A client could put another site's URLs into pages the output cache then serves to everyone.
- **A C# viewport on `PageMetadata`.** A viewport belongs to the layout's design, not to data; the client-render shell keeps the default until React renders.
- **Keeping the hard-coded tag in `Document` and letting pages add one.** Two tags, read differently by different browsers.

## Consequences

- An app sets `Netjes:SiteUrl` once and writes relative URLs in its metadata; `MapSitemap()` and `MapRobotsTxt()` need no argument.
- A layout that rendered its own `<meta name="viewport">` now makes a second tag, and moves its values to `export const viewport`.
- Every document, the not-found, error and global-error pages and `renderDocument` included, has exactly one viewport tag.
