# 0087 – The browser guesses a loading state, the server still owns routing

Status: accepted, narrows [0002](0002-server-owns-routing.md)

## Context

The browser needs a page's file name to show its loading state before the server answers. The module map already names the files. A second route table would have to follow changes to endpoint conventions it cannot see.

## Decision

Use the file names, base path, locale and mounts to guess a loading state only. For mounted packages the document supplies the folders that a URL cannot reveal, including route groups and parameter names. An older document with mounts but no folder map skips the guess. When the match is ambiguous, leave the current page visible. Keep the shared layouts and show the first loading state below them, falling back to the deepest shared layout's own. Give a fast answer 100 milliseconds to arrive first.

When the default language has no prefix, the document lists the supported language names in `unprefixedLocales`, default first. The browser then follows the server's order: a page at the address as it stands wins, and only when no page outside the language folder has that address is it looked up again with the default language in front. The language folder stays in the layout path. No other address gains or loses a language, so a literal `app/en/` folder is a folder like any other. The name of the language folder and the language in an address are compared without regard to case. This works without packages or alternate links.

Two tests compare the guess with the server's own answers: one over every combination of language, package and address, one over generated page folders. They found no wrong guess and no missing one for localized or unlocalized pages, including shared groups, parallel slots, catch-alls and nested mounts. Slot and interception files do not supply standalone destinations. The browser declines ties, invalid URL escapes, empty segments (`/a//b`), escaped slashes, destinations outside the app and package routes without a known mount.

One navigation owns two entries, the page on screen and the destination. It tracks their addresses, positions in history and values. The provider sets the title, moves focus and scrolls the page using the state the navigation saved before the preview. The page and shared layouts write to the outgoing entry even when the browser already shows the destination address. Early layouts write to the destination and lose those edits if the account changes. One operation ends the navigation by keeping the destination, returning to the outgoing entry or handing control to the browser. If the browser is still stepping back, the next visit can fetch its page but waits for the step to land before writing history.

A push discards every entry ahead of the current one. The Navigation API sees only entries on this origin. Start from a known end of the tab, established by a router push, a document activation of type `push` or a fresh single entry. Check the tab length and position again before pushing. Wait for the page after replacement, reload or traversal without a known end, when another script changed the entry, at the 50-entry limit or when a multi-entry arrival has no activation information. An ordinary link from another site can push early when the browser confirms the append. Back from a provisional push returns to the covered page. Before a push the browser can leave the document. An unreadable response during a preview restores that entry with no HTTP error status. Without a preview the browser loads the document.

Always request the original URL. Only the server chooses the page, runs authorization and supplies data. A mistaken guess can show the wrong fallback or none at all. It cannot select a loader, provide props or override a redirect. Loading components must be safe to show to anyone.

## Consequences

Use React Activity to keep page state and DOM nodes through a [failed navigation](0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md). A wrapper element would change direct-child selectors and could break list or table markup during hydration. With instant loading enabled and a `loading.tsx` file, React adds HTML comments for hydration and keeps the same page and layout elements.

React Activity cleans up effects when the preview hides a page and runs them again if the page returns. A successful navigation cleans up the old page’s effects at cover time. A subscription may therefore stop before the destination arrives. On return, query observers follow the query client’s refetch rules. A script callback or a Web Vital already delivered to that component is not replayed.

A call to `router.replace()` keeps the page visible until the answer arrives, while a click on `<Link replace>` can show a preview. The router skips the loading state and early layouts while any text field, select or editable area has focus, unless submitting its own form started the navigation.

A page with unsaved changes protected by `useNavigationGuard` stays on screen until the next page arrives. A reader can edit during the delay, so check for guards just before showing the fallback and again before showing an early layout. Include guards in shared layouts. Keeping the page visible lets the reader answer a confirmation where the app renders it. A guard inside an Activity the app hides unregisters through its usual effect cleanup.

Skip the preview for open dialogs and native popovers, a focused file input or a pending form action on the page. Restore focus to the last focused field unless the user has focused something else.

A preview gets the requested URL, incoming history values and mount URLs resolved for that destination. Early layouts use the server’s parameters, mount URLs and locale. Keep alternate URLs empty until the page arrives. The live region stays silent while waiting. The current title stays until the new page arrives unless the loading component renders its own `<title>`.

When cookies change, a page still on screen keeps its components, state and action result until the fresh page arrives. If a loading component already covers the page, the router discards the hidden page and any early layouts immediately. Back, Forward and a new navigation fetch the destination again. The loading component keeps the current shared props while waiting. If the visit ends without a new page, the router restores the original entry and loads its address as a document. The browser handles redirects and errors. The new document has no pending preview to retry. History entries and prefetched pages from before a cookie change still require a fresh request.
