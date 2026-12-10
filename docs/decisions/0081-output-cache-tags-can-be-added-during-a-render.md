# 0081 – Output-cache tags can be added during a render

Status: accepted

## Context

A cached page may depend on a record that its loader only finds at request time. A tag declared on the endpoint can evict every page of that kind, but it cannot say which pages read that one record. Eviction also has a race: a render that already read the old record can finish after the eviction and put the old value back in the cache.

## Decision

- A scoped `IPageCacheTags` collects tags from page loaders, layout loaders, services and other endpoints. `WithCacheTags` on a page or layout result adds to the same collector. `Page.Defer(sp => ...)` creates its own DI scope for everything else and forwards tags to the request's collector. Reused layouts have no data in the payload and contribute no tags.
- The output-cache policy merges these tags after the endpoint returns, before the cache decides what to store. An integration test pins that a tag added after the response's first flush is stored and that a storage veto still works then. Tags stay in the output cache, not the payload or HTTP headers.
- A render-time tag is case-sensitive, non-blank, free of control characters and at most 256 characters long. `netjes-` is reserved without regard to case. Netjes warns and skips invalid tags and stops adding tags at 64 distinct tags per entry, including ones set by the policy already. Tags declared on an output-cache policy are not rewritten.
- A render starts with the instance's current eviction version. If any of its tags was evicted since that version, the response is not stored. Eviction also waits for any matching response that already passed this check to finish writing to the store, so the write cannot undo a completed eviction. The history is bounded. An older render that can no longer check its tags is not stored.

## Alternatives considered

- Set tags only on the result. That works for the app's loader but does not let a service tag the records it returned.
- Set tags when the headers are sent. Deferred loads can discover tags after that point.
- Remember each eviction for the streaming timeout. A loader can take longer than the streaming timeout before the first byte goes out.

## Consequences

An app can keep its existing coarse tags and add precise tags for selected reads. Eviction still requires a write to commit first. A visitor who was already receiving the response can finish receiving it. The overlap check is per instance even with a shared store, and neither tags nor eviction reach a CDN.
