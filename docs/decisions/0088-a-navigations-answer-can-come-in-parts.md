# 0088 – A navigation's answer can come in parts

Status: accepted

## Context

A loading state can appear before the response. Showing a new layout with its data while the page is still loading requires sending bytes before the page loader finishes. The first bytes commit the HTTP headers.

## Decision

Only a page whose loader opts in with `.AnswerInParts()` can stream. The browser requests parts with `X-Netjes-Parts: 1` when it expects a loading state. Other pages keep the same response and loader order. Turning off `InstantLoading` disables both features.

For eligible navigations, prepare the antiforgery cookie, Vary and no-store headers first. Run layout loaders from the outside in, one at a time because they share request services. Send a line for each completed layout. A layout with deferred props and all layouts below it wait for the page payload, which owns the deferred values. A refusal stops the chain before the page loader runs. Each layout must authorize the data it sends independently of later loaders.

Send the page payload last, followed by any [deferred values](0012-streamed-documents-and-deferred-values.md). A redirect, missing page or error can end the navigation in the stream. The HTTP status remains 200. Keep cached responses whole.

## Limits of automatic fallback

Through a buffering proxy with buffering disabled for the response, the client read a layout line before releasing the loader. Kestrel rejected cookie and header writes, starting a new session, redirecting and setting status 404. Code that caught those exceptions returned normally. An uncaught failure can reach the renderer.

For a detected late write the server requests one whole response and remembers the route pattern. That runs the loader twice on the first visit. Two loaders that set cookies on whole responses gave no signal in the trials. A loader checking HasStarted skipped its cookie. An OnStarting callback ran before the loader supplied the value it needed. Neither raised an exception or attempted a late write. Middleware that kept a response collection before the endpoint started can catch and suppress a rejected write through that collection. The endpoint cannot detect this either.

## Alternatives considered

- A separate request for layouts repeats routing and authorization and gives the loaders separate request scopes.
- Stream by default and require affected apps to disable it. Upgrading can silently change which cookies reach the browser.
