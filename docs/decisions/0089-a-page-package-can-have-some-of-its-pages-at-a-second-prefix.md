# 0089 – A page package can have some of its pages at a second prefix

Status: accepted; extends [ADR 0049](0049-page-packages-are-mounted-into-the-route-table.md) and [ADR 0051](0051-a-page-package-has-a-generated-file-of-its-own.md)

## Context

One mount puts all of a package's pages below one prefix. An app that mounts a back office may want the daily work at `/desk` and the pages that only a few people open, such as people and settings, at `/office`. It may also need `/desk/people` for a page of its own. Mounting the package twice would give every page two addresses, register each loader and server action twice, and leave its links without one answer. Splitting the package in two would break its shared layouts, its generated file and its release.

## Decision

`MapPagePackage(package, prefix, placement)` takes a `PagePackagePlacement`: a second prefix, the package's paths to put there, and exceptions that stay. The package stays one package with one mount.

- **One address per page.** A path holds itself and everything below it, by whole segments, in any case. The longest of the placed paths and the exceptions decides. A page is in the route table once. Its old address is free, for a page of the app too.
- **Folders follow their pages.** A layout, a boundary or a default slot is under each prefix that has a page in or below its folder. It is one file with one loader, and a segment of its own under each prefix, with its own id, key and policies. Where one prefix is inside the other and a folder is around all the pages there, the file is at the outer one only, so nothing wraps a page twice.
- **An address decides what clashes, a folder what wraps.** A page of the outer prefix can be inside the inner one: `/work/history` at `/desk/work/history`, with a second prefix `/desk/work`. The package's `work/layout.tsx` is for the pages of its own `work` folder. It is not around the pages the app put at `/desk/work`, which the package knows nothing of. So a folder can be two segments, and the app's files in it are around the pages of both.
- **The shell stays while the other prefix loads.** The layout on screen is another segment than the one on its way, and may have other data. It stays around the loading screen with what it has, and the page arrives with a layout of its own, with new props and no state of the old one.
- **One question, one answer.** The C# `PagePackageMount.Url` and `Render`, the builder's loaders and the browser's links all ask the placement which prefix has a path. The package writes its own paths and never learns of the second prefix. Its generated file is the same with and without one.
- **The browser gets the rule.** Payloads carry `placements`, the second prefix's URL and its paths, in documents, navigations and streamed layouts. An app without a placement sends nothing new.
- **Endpoints name their path.** A minimal API endpoint is mapped before its path is known to belong to either prefix. `GroupFor(path)` on the mount gives the route group that has the path. An endpoint mapped under the wrong prefix stops the app and names the call, because its links would go elsewhere.

What cannot be right stops the app as it starts: two prefixes with one URL, a path that is not literal, an exception that is not below a placed path, and two of the package's pages at one address.

## Alternatives considered

- **A rule per page in the app**, such as `.At("/people", "/office/people")`. It reads well for two pages and says nothing about the layouts, the endpoints and the pages a later release adds.
- **A prefix per route group of the package.** A group is a folder for a layout. Which pages an app wants apart is the app's choice and crosses groups.
- **Refusing every page of the outer prefix inside the inner one.** It spares the segments that share a folder. It also stops an app in which each page has its own address, for the name of a folder in a package the app can't change.
- **Rewriting URLs in front of routing.** The route table, generated types, route warnings, exports and telemetry would then name addresses nobody visits.
- **Following every endpoint automatically.** Minimal APIs fix an endpoint's group when it is mapped, and moving it afterwards would skip the conventions of groups an app or a package makes itself.

## Consequences

- A package offers the second prefix by taking a placement in its extension and mapping its endpoints with `GroupFor`. It works the same without a placement.
- The browser places a package's files with the server's rule to guess a loading state ([ADR 0087](0087-the-browser-guesses-a-loading-state.md)). A test generates apps with prefixes beside each other and inside each other and compares both sides: pages, folders, loading states, documents and links.
- An unknown URL below the prefixes gets the app's not-found until the mount has `ConfigureNotFound`, which then covers both.
- A parallel slot's page with a parameter, such as `@side/[...rest]/page.tsx`, can match pages of the other prefix when one prefix is inside the other and the slot is in a folder around both.
