# 0081 – Output-cache tags can be added during a render

Status: accepted

## Context

A cached page may depend on a record that its loader only finds at request time. A tag declared on the endpoint can evict every page of that kind, but it cannot say which pages read that one record. Eviction also has a race: a render that already read the old record can finish after the eviction and put the old value back in the cache.

## Decision

- A scoped `IPageCacheTags` collects tags from page loaders, layout loaders, services and other endpoints. It resolves without output caching and does nothing when storage is bypassed. In Development this includes pages and endpoints marked by `CachePage`, not ordinary output-cached endpoints. `WithCacheTags` on a props result adds to the same collector. A loader that returns a cacheable redirect calls `IPageCacheTags.Add` directly. `Page.Defer(sp => ...)` creates its own DI scope for everything else and forwards tags to the request's collector. Reused layouts have no data in the payload and contribute no tags.
- `UseNetjes` decorates the store used by the output-cache middleware, without replacing the app's registered store. The wrapper merges tags at the start of the actual write, after every response policy has run. An integration test pins that a tag added after the response's first flush is stored and a policy can still veto storage then. Tags stay in the output cache, not the payload or HTTP headers.
- A render-time tag is case-sensitive, non-blank, free of control characters and at most 256 characters long. `netjes-` is reserved without regard to case. Netjes warns and skips invalid tags and stops adding tags at 64 distinct tags per entry, counting the final policy tags. Tags set by an output-cache policy are never removed to make room.
- The policy, store wrapper and default `IPageCache` share an internal overlap tracker. A render starts with the instance's current eviction version. If any final tag was evicted since that version, the response is not stored. Eviction waits for any matching write already admitted to finish or fail before evicting from the store. It does not wait for HTTP response completion. The history is bounded. An older render that can no longer check its tags is not stored.

## Alternatives considered

- Set tags only on the result. That works for the app's loader but does not let a service tag the records it returned.
- Set tags when the headers are sent. Deferred loads can discover tags after that point.
- Merge in a base response policy. An endpoint policy can still change the tag set afterward.
- Remember each eviction for the streaming timeout. A loader can take longer than the streaming timeout before the first byte goes out.

## Consequences

An app can keep its existing coarse tags and add precise tags for selected reads. Evict after the data change commits. Requests sharing an in-flight render can still receive its response. The overlap check is per instance even with a shared store, and neither tags nor eviction reach a CDN.
