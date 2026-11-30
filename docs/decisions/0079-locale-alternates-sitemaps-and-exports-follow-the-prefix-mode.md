# 0079 – Locale alternates, sitemaps and exports follow the prefix mode

Status: accepted

## Context

A localized route serves the same page pattern in multiple cultures. A language switcher and search crawler need the URL for each culture. The default culture's URL can be unprefixed, and a static host can serve only the files the export writes.

## Decision

- Successful localized pages carry their alternate paths in the page payload, with the same route values and without the query string. Documents and client navigations use those paths for `hreflang` unless a metadata source supplies its own `alternates.languages`. An empty map suppresses the links. `metadataBase` or `SiteUrl` resolves them to absolute URLs. `useAlternateLocales()` reads the generated paths.
- `MapSitemap` and the export expand the locale parameter over the supported cultures. A `StaticParams` row that specifies a locale applies to that locale alone. Other parameters still need rows. The sitemap writes each locale's URL and its siblings as `xhtml:link` elements in the XHTML namespace.
- With a prefixed default, `x-default` uses the URL without the locale where `MapLocaleRedirect` can redirect it. With an unprefixed default, `x-default` uses the default culture's unprefixed page.
- The exported page and sitemap alternates are drawn from the export plan. Prefix mode has no exported `x-default` because the static host has no locale redirect. Unprefixed mode keeps `x-default` when the corresponding page is emitted.

## Alternatives considered

An app could supply its own links and repeat the supported culture list in every sitemap and export. A shared expansion keeps those URLs aligned with the configured prefix mode. Each app can supply its own language metadata or disable generation with `NetjesLocalizationOptions.Alternates = false`.

## Consequences

Apps that emit their own hreflang tags can remove them or move their values to `alternates.languages`. Localized pages count once per listed locale toward the sitemap's URL limit. Apps that explicitly list locale-specific static rows can keep those rows.
