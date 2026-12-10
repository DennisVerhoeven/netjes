# 0083 – Image sources are public and private endpoints transform their own files

Status: accepted. Extends [ADR 0008](0008-pluggable-image-processing.md).

## Context

An app's file store is not always `public/` or an HTTP host. Public images in the store should get responsive sizes and aspect cuts. The same store may also hold private files for a back office. The optimizer shares its answers across visitors, including signed-in visitors and visitors in draft mode.

## Decision

An app registers a public source at a path prefix. The longest case-sensitive segment match wins and is given a canonical suffix. Its answer cannot depend on the visitor. The source resolves the public record before a cache lookup. A found record names the version and optional tags and supplies a stream that the optimizer opens only on a miss, within the processing slots and byte limit. A missing record does not use a cached copy. A moved record can redirect to a new URL within the same source, preserving the variant in a short-lived 308.

The app decides which aspects the endpoint serves. Crop and focal point come from the source, not the public query. For a requested aspect, SkiaSharp fits the largest rectangle within the upright crop and puts its center as close to the focal point as the crop permits. The document advertises the allow-list and whether the processor cuts. Without a server cut, `<Image>` uses CSS to keep the shape.

Private endpoints check permission themselves and can call `IImageTransformer` for the same validation, slots and processor. They never go through the public optimizer and are responsible for their own response headers.

## Alternatives considered

- A source with per-request authorization in the optimizer would make a registration error enough to share a private file. The two entry points keep that decision out of the shared cache.
- Encoding crop coordinates in query strings would add unbounded variants unless the app signed them. A source already knows the framing of its own image.
- Looking up only cached bytes would save a metadata read, but would serve obsolete and withdrawn images until expiry or eviction.

## Consequences

Copies from registered sources can be reused by the server, keyed by source version and variant. Browsers must revalidate them so they do not get a fresh cache lifetime after a file is withdrawn. Tags let the app remove all its versions and variants from the server's store on change. Static and remote images keep their existing caching rules.
