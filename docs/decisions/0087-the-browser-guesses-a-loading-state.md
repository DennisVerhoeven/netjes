# 0087 – The browser guesses a loading state, the server still owns routing

Status: accepted, narrows [0002](0002-server-owns-routing.md)

## Context

The browser needs a page's file name to show its loading state before the server answers. The module map already names the files. A second route table would have to follow changes to endpoint conventions it cannot see.

## Decision

Use the file names, base path, locale and mounts to guess a loading state only. When the match is ambiguous, leave the current page visible. Keep the shared layouts and show the first loading state below them, falling back to the deepest shared layout's own. Give a fast answer 100 milliseconds to arrive first.

Always request the original URL. Only the server chooses the page, runs authorization and supplies data. A mistaken guess can show the wrong fallback or none at all. It cannot select a loader, provide props or override a redirect. Loading components must be safe to show to anyone.

## Consequences

Keep the previous subtree mounted under React's Activity so a [failed navigation](0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md) can restore it. In a trial through a buffering proxy, the draft input and open menu survived a layout line followed by failure. Unmounting lost the draft. Hiding cleaned up the effect and revealing ran it again. A shared layout outside Activity stays visible throughout an ordinary navigation.

When cookies change, a page still on screen keeps its components, state and action result until the fresh page arrives. If a loading component already covers the page, the router discards the hidden page and any early layouts immediately. Back, Forward and a new navigation fetch the destination again. If the navigation fails, the router fetches the original page again. The loading component stays visible until the fresh page arrives. The loading component keeps the current shared props until the fresh page arrives, but if recovery fails the error page receives no previous page data. History entries and prefetched pages from before a cookie change still require a fresh request.
