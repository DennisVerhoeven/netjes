# 0087 – The browser guesses a loading state, the server still owns routing

Status: accepted, narrows [0002](0002-server-owns-routing.md)

## Context

The browser needs a page's file name to show its loading state before the server answers. The module map already names the files. A second route table would have to follow changes to endpoint conventions it cannot see.

## Decision

Use the file names, base path, locale and mounts to guess a loading state only. When the match is ambiguous, leave the current page visible. Keep the shared layouts and show the first loading state below them, falling back to the deepest shared layout's own. Give a fast answer 100 milliseconds to arrive first.

One navigation owns two entries, the page on screen and the destination. It tracks their addresses, positions in history, values, scroll positions, focus and titles as they become known. The page and shared layouts write to the outgoing entry even when the browser already shows the destination address. Early layouts write to the destination and lose those edits if the account changes. One operation ends the navigation by keeping the destination, returning to the outgoing entry or handing control to the browser.

Always request the original URL. Only the server chooses the page, runs authorization and supplies data. A mistaken guess can show the wrong fallback or none at all. It cannot select a loader, provide props or override a redirect. Loading components must be safe to show to anyone.

## Consequences

Use React Activity to keep page state and DOM nodes through a [failed navigation](0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md). A wrapper element would change direct-child selectors and could break list or table markup during hydration. With instant loading enabled and a `loading.tsx` file, React adds HTML comments for hydration and keeps the same page and layout elements.

React Activity cleans up effects when the preview hides a page and runs them again if the page returns. A successful navigation cleans up the old page’s effects at cover time. A subscription may therefore stop before the destination arrives. On return, query observers follow the query client’s refetch rules. A script callback or a Web Vital already delivered to that component is not replayed.

A call to `router.replace()` keeps the page visible until the answer arrives, while a click on `<Link replace>` can show a preview. The router skips the loading state and early layouts while any text field, select or editable area has focus, unless submitting its own form started the navigation.

A page with unsaved changes protected by `useNavigationGuard` stays on screen until the next page arrives. A reader can edit during the delay, so check for guards just before showing the fallback and again before showing an early layout. Include guards in shared layouts. Keeping the page visible lets the reader answer a confirmation where the app renders it. A guard inside an Activity the app hides unregisters through its usual effect cleanup.

Skip the preview for open dialogs and native popovers, a focused file input or a pending form action on the page. Restore focus to the last focused field unless the user has focused something else.

A preview gets the requested URL and incoming history values. Only server-supplied layout data can supply parameters, mounts and locale. Keep alternate URLs empty until the page arrives. Leave the committed title and announcement alone while waiting.

When cookies change, a page still on screen keeps its components, state and action result until the fresh page arrives. If a loading component already covers the page, the router discards the hidden page and any early layouts immediately. Back, Forward and a new navigation fetch the destination again. If the navigation fails, the router fetches the original page again. The loading component stays visible until the fresh page arrives. The loading component keeps the current shared props until the fresh page arrives, but if recovery fails the error page receives no previous page data. History entries and prefetched pages from before a cookie change still require a fresh request.
