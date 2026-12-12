# 0085 – Social image ownership follows routing

Status: accepted. Amends [ADR 0084](0084-social-images-live-on-the-route.md).

## Context

A generated image endpoint inherits the owning page's authorization. A dynamic pattern can fit the concrete page URL even when routing selects a different endpoint there. A generated PNG URL can also overlap an app endpoint. Static image files and captions can change independently of the Vite chunks.

## Decision

- Before authorization and output caching, probe ASP.NET Core routing at the concrete page URL without executing its endpoint. The generated image can proceed only if the probe selects the page endpoint whose authorization it inherits.
- During static export, probe the PNG URL. An app endpoint that wins routing can write the response with `.IncludeInExport()`. A generated image that wins routing still reserves its URL when its page is excluded from export. Static images are served before routing and keep their precedence.
- Add a fingerprint of the static social images and their alt text to the page output-cache key. When a generated image description fails, keep the page out of the server output cache and use the ordinary rules for offline eligibility.

## Alternatives considered

Matching route templates alone misses endpoint order, constraints and literal precedence. The routing probe uses the same matcher that selects endpoints for live requests.

## Consequences

A more specific page can supply its own generator at a concrete address that also fits a dynamic route. During a rolling deploy, a shared output cache keeps both builds' share metadata separate even if their client chunks match.
