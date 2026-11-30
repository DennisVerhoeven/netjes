# 0080 – Streamed responses tell proxies not to buffer them, and an event stream is never output-cached

Status: accepted

## Context

Netjes streams three responses: a document, whose shell goes out before its deferred parts; a client navigation's NDJSON payload with deferred values; and the document .NET writes when no sidecar is ready, with deferred values. Apps also map server-sent event endpoints beside their pages. Each is worth having only if its first part reaches the browser before the rest.

Measured with three events two seconds apart and a client that accepts gzip: nginx 1.27 with `gzip on` held an event stream, an NDJSON response and an HTML response until each had ended. `X-Accel-Buffering: no` made it pass each part on, still gzip-encoded and flushed per part. `Content-Encoding: identity` also did, since nginx then leaves the body alone. `Cache-Control: no-transform` did not. Without gzip, nginx's default `proxy_buffering on` streamed. Caddy 2.10 (`encode gzip zstd`) and Traefik 3.5 (`compress`) compressed and still flushed each part, and Caddy left a `no-transform` response uncompressed. .NET 10's `TypedResults.ServerSentEvents` sends `Content-Encoding: identity` and `no-cache,no-store`, but no `X-Accel-Buffering`.

An app's output-cache policy that caches every GET also covers an event stream. ASP.NET Core's output cache holds back the requests for one key while the first of them runs, so a second subscriber waits for the first one's stream to end, and the response it may store is copied into memory as it is sent.

## Decision

- Netjes's own streamed responses send `X-Accel-Buffering: no`: a streamed document, an NDJSON payload with deferred values and the client-render shell with deferred values. A complete document (a crawler's, the export's, or any with `StreamDocuments` off) does not, since it has nothing to pass on early. A value the app set first is kept.
- Every `text/event-stream` response that passes through `UseNetjes`, whoever wrote it, gets `X-Accel-Buffering: no` unless it has a value of its own, and `no-transform` added once to its `Cache-Control` (`no-cache, no-transform` when it has none), from one response-start callback added before routing. An app opts out with `X-Accel-Buffering: yes`. There is no option.
- A base output-cache policy turns output caching off before the endpoint runs for a request whose endpoint declares that it produces `text/event-stream` (as `TypedResults.ServerSentEvents` does, or `.Produces(200, contentType: "text/event-stream")`), or whose `Accept` asks for `text/event-stream` at any quality but 0, a page's too. It is added after the app's own base policies, so one that turns caching on cannot turn it back on. A `text/event-stream` response neither told is still not stored once it has ended.
- Netjes adds no event-stream result type and no heartbeat helper.

## Alternatives considered

- **`Content-Encoding: identity` on streamed responses.** It also stops nginx buffering, but it turns compression off for every proxy, including those that compress and still flush, and for the large streamed documents that gain the most from it.
- **`no-transform` alone.** nginx ignores it.
- **Refusing storage only once the response is known.** The output cache has by then held back every other request for the key while the stream ran, and copied the stream into memory.
- **An option to turn the headers off.** An app that wants a proxy to buffer sets `X-Accel-Buffering: yes`, which every rule here keeps.

## Consequences

- Behind nginx with gzip, streamed documents, payloads and event streams arrive part by part. A response that reaches nginx uncompressed (Netjes's own streams, an event stream the app writes by hand) is still compressed; `TypedResults.ServerSentEvents` sends `Content-Encoding: identity`, so nginx passes its stream on uncompressed. An app that relied on nginx buffering one sets `X-Accel-Buffering: yes`.
- A hand-written event stream that a client requests without `Accept: text/event-stream` is still run under the output cache's lock for its key; the deployment guide tells an app to declare it. A policy put on the endpoint itself (`CacheOutput`, `[OutputCache]`) runs after the base policies and is the app's own choice.
- Any request can skip a base policy's output caching by asking for `text/event-stream`, a page's too: the page is rendered, neither served from the cache nor stored. A query the page does not read already does as much. A page's `CachePage` is a policy on the endpoint and still applies.
- Proxies Netjes was not measured against, CDNs and tunnels are covered by `no-transform` and by guidance in the deployment guide, not by tests.
