# 0088 – A navigation's answer can come in parts

Status: proposed, pending a decision on which pages may stream

## Context

A loading state can appear before the response. Showing a new layout with its data while the page is still loading requires sending bytes before the page loader finishes. The first bytes commit the HTTP headers.

## Proposed decision

For eligible navigations, prepare the antiforgery cookie, Vary and no-store headers first. Run layout loaders from the outside in, one at a time because they share request services. Send a line for each completed layout. A refusal stops the chain before the page loader runs. Each layout must authorize the data it sends independently of later loaders.

Send the page payload last, followed by any [deferred values](0012-streamed-documents-and-deferred-values.md). A redirect, missing page or error can end the navigation in the stream. The HTTP status remains 200. Keep cached responses whole.

## Limits of automatic fallback

Through a buffering proxy with buffering disabled for the response, the client read a layout line before releasing the loader. Kestrel rejected cookie and header writes, starting a new session, redirecting and setting status 404. Code that caught those exceptions returned normally. An uncaught failure can reach the renderer.

For a detected late write the server could request one whole response and remember the route pattern. That runs the loader twice on the first visit. It cannot cover two cases reproduced with the same code that set both cookies on a whole response. A loader checking HasStarted skipped its cookie. An OnStarting callback ran before the loader supplied the value it needed. Neither raised an exception or attempted a late write.

## Alternatives considered

- A separate request for layouts repeats routing and authorization and gives the loaders separate request scopes.
- Let pages opt in to streaming when their loaders and middleware can finish all header work up front. Other pages can still show the loading state immediately and receive a whole response.
- Stream by default and require affected apps to disable it. Upgrading can silently change which cookies reach the browser.
