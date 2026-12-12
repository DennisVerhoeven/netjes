# 0081 – Output-cache tags can be added during a render

Status: accepted

## Context

A cached page may depend on a record that its loader only finds at request time. A tag declared on the endpoint can evict every page of that kind, but it cannot say which pages read that one record. Eviction also has a race: a render that already read the old record can finish after the eviction and put the old value back in the cache.

## Decision

- A scoped `IPageCacheTags` collects tags from page loaders, layout loaders, services and other endpoints. It resolves without output caching and does nothing when storage is bypassed. In Development this includes pages and endpoints marked by `CachePage`, not ordinary output-cached endpoints. `WithCacheTags` on a props result adds to the same collector. A loader that returns a cacheable redirect calls `IPageCacheTags.Add` directly. `Page.Defer(sp => ...)` creates its own DI scope for everything else and forwards tags to the request's collector. Reused layouts have no data in the payload and contribute no tags.
- `UseNetjes` adapts the store from the middleware builder without replacing the app's registered store. The adapter merges tags on the buffered write that ASP.NET Core's formatter makes for the current cache key, after every response policy has run. Direct `IOutputCacheStore` writes, including those by other middleware, pass through unchanged, as do buffered writes for other keys. An integration test pins that a tag added after the response's first flush is stored and a policy can still veto storage then. Tags stay in the output cache, not the payload or HTTP headers.
- A render-time tag is case-sensitive, non-blank, free of control characters and at most 256 characters long. `netjes-` is reserved without regard to case. Netjes warns and skips invalid tags and stops adding tags at 64 distinct tags per entry, counting the final policy tags. Tags set by an output-cache policy are never removed to make room.
- The policy, store adapter and default `IPageCache` share an internal overlap tracker. A render starts with the instance's current eviction version. If any final tag was evicted since that version, the adapter skips the write and releases the cache middleware's pending response so waiting requests render for themselves. The original caller keeps its response. The adapter uses two internal ASP.NET Core 10 hooks to identify the response key and release that pending response. Integration tests pin both behaviors. Eviction waits for any matching write already admitted to finish or fail before evicting from the store. It does not wait for HTTP response completion. The history is bounded. An older render that can no longer check its tags is neither stored nor reused.

## Alternatives considered

- Set tags only on the result. That works for the app's loader but does not let a service tag the records it returned.
- Set tags when the headers are sent. Deferred loads can discover tags after that point.
- Merge in a base response policy. An endpoint policy can still change the tag set afterward.
- Skip only the store write. The cache middleware would still share the rejected response with waiting requests. [ASP.NET Core output-cache middleware](https://github.com/dotnet/aspnetcore/blob/v10.0.14/src/Middleware/OutputCaching/src/OutputCacheMiddleware.cs#L115-L175)
- Remember each eviction for the streaming timeout. A loader can take longer than the streaming timeout before the first byte goes out.

## Consequences

An app can keep its existing coarse tags and add precise tags for selected reads. Evict after the data change commits. A render already sent to its original caller cannot be recalled, but a rejected render is not reused. The overlap check is per instance even with a shared store, and neither tags nor eviction reach a CDN.
