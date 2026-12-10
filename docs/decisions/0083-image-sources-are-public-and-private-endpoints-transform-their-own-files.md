# 0083 – Image sources are public and private endpoints transform their own files

Status: accepted. Extends [ADR 0008](0008-pluggable-image-processing.md).

## Context

An app's file store is not always `public/` or an HTTP host. Public images in the store should get responsive sizes and aspect cuts. The same store may also hold private files for a back office. The optimizer shares its answers across visitors, including signed-in visitors and visitors in draft mode.

## Decision

An app registers a public source with a path prefix and stable cache namespace. The longest case-sensitive segment match wins and is given a canonical suffix. Its answer cannot depend on the visitor. The source resolves the public record before any cache lookup, within its metadata slot and deadline. A found record names the exact revision and optional tags. On a miss the optimizer requests only that revision within a separate stream slot, deadline and byte limit. An immutable key or conditional read binds the stream to the public decision, and no response reuses a validator when that revision cannot open on a miss. The stream deadline includes stream disposal. A deadline expiring on a live request returns 504. After success, timeout, disconnect or failure, a background owner finishes source I/O and closes the dedicated service scope while retaining the active slot and token. Request completion and the output-cache lock never wait for that cleanup. The stream slot is also held through processing to bound buffered images, but source I/O never takes a processing slot. A missing record does not use a cached copy. A moved record can redirect to a new URL within the same registration, preserving the variant in a short-lived 308.

The app decides which aspects the endpoint serves. The endpoint validates the transform even on a cache hit. Crop and focal point come from the source, not the public query. For a requested aspect, SkiaSharp fits the largest rectangle within the upright crop and puts its center as close to the focal point as the crop permits. Right and bottom edges within `1e-6` of the boundary on the outside are clamped to it. An otherwise invalid crop is discarded as a whole. The document advertises the allow-list and whether the processor cuts. Without a server cut, `<Image>` uses CSS to keep the shape.

Private endpoints check permission themselves and can call `IImageTransformer` for the same transform validation, processing slots and processor. It rejects SVG regardless of the optimizer setting. Serving private SVG requires an explicitly sandboxed response path in the app. Private images never go through the public optimizer, and the app sets its own response headers.

## Alternatives considered

- A source with per-request authorization in the optimizer would make a registration error enough to share a private file. The two entry points keep that decision out of the shared cache.
- Encoding crop coordinates in query strings would add unbounded variants unless the app signed them. A source already knows the framing of its own image.
- Looking up only cached bytes would save a metadata read, but would serve obsolete and withdrawn images until expiry or eviction.
- Using the request scope for source I/O would require waiting for pending cleanup during request completion. That would block the next HTTP/1.1 request on the same connection. Waiting in the handler would also hold the output-cache lock on the variant.
- Keying by request authority would split variants even when two hosts reach the same store. Changing the port would make more variants without selecting a different store.

## Consequences

The server cache key and ETag include the source namespace, store partition, path, revision, variant and processing-policy version. Separate namespaces isolate registrations on a shared cache. If a single registration can select multiple stores, the app must return the stable partition of the resolved store on `Found`, independent of the request's spelling of its authority. Policy changes, including disabling SVG or changing SkiaSharp's pixel cap, invalidate earlier variants. Browsers must revalidate copies so they do not get a fresh cache lifetime after a file is withdrawn. Tags let the app remove all its versions and variants from the server's store on change. Static and remote images keep their existing caching lifetimes.

A slow reader does not extend an image slot's lifetime. The handler hands off source cleanup before it writes a body, whether it serves an image or an error. On a cache hit the handoff runs as the response starts because the handler is bypassed. A response without a body or an interrupted request still hands off cleanup when the handler or middleware unwinds. Cleanup itself retains the slot through scope disposal, even after a successful response.
