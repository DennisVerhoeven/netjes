# Page packages

A page package carries pages, layouts, boundaries, loaders, actions and endpoints that an app mounts at a prefix, like a Razor class library or a Rails engine. It has two halves of one version: an npm package with the page files, components and styles, and a NuGet package with the C# side. The app mounts it with one C# call and one entry in `vite.config.ts`. Its pages then live under the prefix inside the app's layouts, built by the app's Vite build and routed by ASP.NET Core.

The [help center](../../examples/HelpCenter/README.md) in this repository is a page package. The [Blog](../../examples/Blog/README.md) mounts it at `/help`. [TaskBoard](../../examples/TaskBoard/README.md) mounts it in its marketing group and replaces one of its pages. The examples use its names.

Why page packages work this way:

- [ADR 0049](../decisions/0049-page-packages-are-mounted-into-the-route-table.md): the route table.
- [ADR 0050](../decisions/0050-a-page-package-ships-sources-that-the-app-builds.md): the build.
- [ADR 0051](../decisions/0051-a-page-package-has-a-generated-file-of-its-own.md): the generated files and links.
- [ADR 0052](../decisions/0052-a-page-package-whose-versions-do-not-fit-stops-the-app.md): versions.
- [ADR 0089](../decisions/0089-a-page-package-can-have-some-of-its-pages-at-a-second-prefix.md): some of the pages at a second prefix.

## Mounting a package

Install both halves at one version:

```bash
npm install @acme/help-center@1.2.0
dotnet add package Acme.HelpCenter --version 1.2.0
```

Mount the C# half before `app.MapPages()`, with the extension the package provides:

```csharp
// Program.cs
builder.Services.AddNetjes();
builder.Services.AddHelpCenter();     // the package's services, if it has any

var app = builder.Build();
app.UseNetjes();
app.UseAntiforgery();

app.MapHelpCenter("/help");           // the package's pages, loaders, actions and endpoints under /help
app.MapPostPages();                   // the app's own features
app.MapPages();                       // the app's page files, and every mounted package's
```

List the npm half in the Vite plugin's options, so the app's build compiles its pages and styles:

```ts
// vite.config.ts
import netjes from 'netjes/vite';
import { defineConfig } from 'vite';

export default defineConfig({ plugins: [netjes({ packages: ['@acme/help-center'] })] });
```

The package's `app/contact/page.tsx` now answers at `/help/contact`, inside the app's root layout.

- In development the package's pages come from `node_modules`. A page added to a package that a workspace links in is routed without a restart.
- In production they come from the client build. It writes a record of each listed package next to Vite's manifest, in `dist/client/.vite/netjes.json`.
- A package that is listed but not mounted is a route warning in production, `package-unmounted`.
- A package that is mounted but not listed stops the app in production. In development its pages fail to render, with a message that names the fix.

At startup Netjes checks the two halves against each other and against Netjes. Each of these stops the app with one line:

```text
'@acme/help-center' is mounted but not installed: npm install @acme/help-center@1.2.0
'@acme/help-center' is mounted but not in the client build: add it to netjes({ packages }) in vite.config.ts and build again
@acme/help-center is 1.2.0 on npm and Acme.HelpCenter is 1.1.0 on NuGet: install one version of both
@acme/help-center 1.2.0 supports Netjes ^0.0.4; this app runs Netjes 0.0.7
```

The Vite plugin runs the last check too, against the installed `netjes`, and stops the config on it. It stops the config as well for a listed package that is not installed or is no page package.

`npx netjes info` lists the page packages the app depends on and checks their ranges and the NuGet half's version in the project file. See [the netjes command](../reference/cli.md#netjes-info). `npm run routes` adds a Package column to the route table once something is mounted.

## The prefix

Write the prefix as the folder path it would have in `app/`. It can hold route groups and values:

| Prefix | The package's `contact/page.tsx` | Inside |
|---|---|---|
| `/help` | `/help/contact` | the app's root layout |
| `/(marketing)/help` | `/help/contact` | `app/(marketing)/layout.tsx` too |
| `/support/(desk)/help` | `/support/help/contact` | the app's layouts in `app/support/` and `app/support/(desk)/` |
| `/[tenant]/help` | `/acme/help/contact` | the app's layouts in `app/[tenant]/` |
| `/` | `/contact` | the app's root layout |

A value in the prefix is a route value like any other. The app's layout loader of `app/[tenant]/layout.tsx` binds `tenant` for the package's pages, the package's loaders can bind it, and `params` holds it.

These prefixes are refused:

- a catch-all, an `@slot`, a `_private` folder or an intercepting folder;
- `.`, `..`, `%`, `\` and an empty segment;
- a value whose name one of the package's pages uses again;
- a folder that differs from one of the app's only in case: `/Help` where the app has `app/help/`.

The app's generated file routes the package's pages at their URLs, with the prefix's values first. The app links to them as to its own:

```tsx
import { Link } from 'netjes';
import { route } from '../generated/netjes.ts';

<Link href={route('/help/articles/[slug]', { slug: 'privacy' })}>Privacy</Link>
<Link href={route('/[tenant]/help', { tenant })}>Help</Link>   // a package mounted at /[tenant]/help
```

## How the folders merge

The package's pages go into the app's `app/` under the prefix's folders. The two trees merge folder by folder, route groups included. A package's `layout.tsx` at the mount wraps the app's own pages in that folder. A route group of the package wraps the app's pages in a folder of that group:

```text
app/                                      the app
  layout.tsx                              wraps everything, the package's pages included
  help/(center)/shortcuts/page.tsx        /help/shortcuts, inside both of the package's layouts
  help/faq/page.tsx                       /help/faq, inside the package's layout.tsx only

@acme/help-center/app/                    the package, mounted at /help
  layout.tsx                              wraps every page in app/help/
  (center)/layout.tsx                     wraps every page in app/help/(center)/
  (center)/articles/[slug]/page.tsx       /help/articles/privacy
  contact/page.tsx                        /help/contact
```

A package's group names and convention files are part of its semver promise: a release that renames a group moves the app's pages out of its layout.

Files that clash stop the app, and the message names both:

- An app page with the same shape as a package page stops `MapPages()`. An example is `app/help/contact/page.tsx` next to the package's `contact/page.tsx`. The app can [replace the package's page](#replacing-a-page), and the message says how: `or replace the package's page with .Override("/help/contact") on its mount`.
- Two packages' pages of one shape stop the second mount. Mount one of them at another prefix.
- Two `layout`, `template`, `loading`, `not-found` or other segment files for one folder, one the app's and one the package's, stop the mount. Only pages can be replaced.
- A package's `global-error.tsx`, `route.ts` and an intercepting folder that climbs above the mount are refused.

The `overlap` route warning also covers a literal page next to a parameter page, when one is the app's and the other the package's. The app's `app/help/[section]/page.tsx` next to the package's `settings/page.tsx` at `/help/settings` is warned, whichever side is which. Without the warning, a package update that adds a page would take a URL from the app silently. See [Route warnings](routing.md#two-pages-that-match-the-same-urls).

## Some of the pages at a second prefix

An app can put part of a package somewhere else. Here the daily work of a back office is at `/desk`, and its people and settings are at `/office`:

```csharp
app.MapBackOffice("/desk", new PagePackagePlacement("/office", ["/people", "/settings"], except: ["/people/join"]));
```

| The package's page | Its address |
|---|---|
| `/` and `/orders/[id]` | `/desk` and `/desk/orders/7` |
| `/people` and `/people/[id]` | `/office/people` and `/office/people/42` |
| `/settings/theme` | `/office/settings/theme` |
| `/people/join`, the exception | `/desk/people/join` |

The package's extension passes the placement on to `MapPagePackage`. See [Letting an app place your pages](#letting-an-app-place-your-pages).

- Write the paths as the package links to them: whole literal segments, without its route groups. Each one is the page there and every page below it. Where a placed path and an exception both hold a page, the longest decides.
- The second prefix takes everything the first does: groups, values, a place beside the first (`/office`), inside it (`/desk/office`) or around it (`/office` for a package mounted at `/office/desk`).
- Each page has one address. `/desk/people` is free, and the app can have a page of its own there.
- The package's links, forms, router and redirects go to the prefix that has the page. The package writes the same paths as before, and its generated file does not change. Run `npx netjes generate` for the app's own file, which routes each page at its new address.

The package's folders follow their pages. Its `layout.tsx` is at `/desk` and at `/office`, because both have pages below it. It is one file with one layout loader, which runs under its own conventions at either address. The client router keeps a layout on screen while you stay under one prefix, and renders it anew when you go to the other. Until that page arrives, the layout you leave stays around its [`loading.tsx`](routing.md#while-a-page-loads), with the data it has. The new one starts with its own props and no state of the old one.

One prefix can be inside the other, and a page of the outer one can be inside the inner one. With the prefixes `/desk` and `/desk/work`, the package's own `/work/history` is at `/desk/work/history`, beside `/desk/work/people`:

| The package's file | The pages it is around |
|---|---|
| `layout.tsx` | all of them, once, at `/desk` |
| `work/layout.tsx` | `/desk/work/history`, and not `/desk/work/people` |
| `people/layout.tsx` | `/desk/work/people` |

A package's file is around the package's pages in and below its own folder, wherever their addresses are. The app's files in `app/desk/work/` are around the pages of both prefixes there. A page of the app in that folder renders inside the package's files whose folder is nearest, those of the inner prefix when both are as near.

An app's layouts wrap the pages in the folders they are in. Put `app/(staff)/layout.tsx` around the second prefix alone with `/(staff)/office`. Protect both addresses: conventions on the mount reach both, and a layout loader of the app above `/desk` does not cover `/office`.

`.Override` takes the address the app links to, `/office/people`, and the app's page goes in that folder. An unknown URL below either prefix renders the app's `not-found.tsx`, until the mount has [`ConfigureNotFound`](#404-and-error-pages-under-a-mount), which then covers both.

These stop the app:

- two prefixes with one URL, such as `/desk` and `/(staff)/desk`;
- a path with a value, a group or a slash at the end, one that is there twice, and an exception that is not below a placed path;
- two pages of the package at one address: with a second prefix `/desk/office`, its `office/people/page.tsx` at the first one and its `people/page.tsx` at the second are both `/desk/office/people`.

One case to avoid: with one prefix inside the other, a parallel slot's page with a parameter (`@side/[...rest]/page.tsx`) in a folder around both can also match the pages of the inner prefix.

## Replacing a page

`.Override(pattern)` on the mount renders the app's page in place of the package's, at the URL the app links to. Call it before `MapPages()`:

```csharp
app.MapHelpCenter("/(marketing)/help")
    .Override("/help/contact");     // renders app/(marketing)/help/contact/page.tsx
```

The app's page stays in the folder of the package's page, inside every folder whose files wrap that page, and names its parameters as the package's does. It renders with the package's loader, page action and conventions, so it reads the package's props schema from the package's generated file:

```tsx
// app/(marketing)/help/contact/page.tsx
import { pages } from '@acme/help-center/generated';
import { definePage } from 'netjes';

export default definePage(pages['/contact'], function Contact({ email, hours }) {
  return <p>Write to <a href={`mailto:${email}`}>{email}</a>, {hours}.</p>;
});
```

The pattern is matched by shape, with literals in any case and one trailing slash ignored. `/HELP/Contact/` names the same page.

`.Override` throws when:

- the package has no page there, or the app has none;
- the two name their parameters differently;
- the page belongs to another package;
- the pattern is not below the mount;
- the app mapped a loader or page action of its own for the page first.

In the other order, `MapPageLoader` and `MapPageAction` throw for a replaced page. A layout, a boundary or any other file of the package cannot be replaced.

## Protecting a mounted package

Conventions on the mount, such as `RequireAuthorization()`, apply to the package's own endpoints. These are its page files, page loaders, page actions, server actions and the endpoints it maps through its mount. They do not reach the app's pages under the prefix. They do not reach the package's layout loaders either, which are no endpoints and keep their own conventions:

```csharp
app.MapHelpCenter("/help").RequireAuthorization();   // the package's pages and endpoints; not app/help/faq/page.tsx
app.MapPages().RequireAuthorization();               // every file page without a loader: the app's and, after the mount's, the package's
```

The app's pages under the prefix keep the protection they had: their own loader's conventions, `MapPages()`'s, and those of the layout loaders above them. A layout loader covers every page below its layout, from either source. So an app layout loader above the mount protects the package's pages too:

```csharp
app.MapLayoutLoader("/members", (ClaimsPrincipal user) => Page.Props(new MembersProps(user.Identity!.Name!)))
    .RequireAuthorization();
app.MapHelpCenter("/members/help");   // the package's pages need a signed-in user, as the app's below app/members/ do
```

A layout loader that a package maps through its mount covers the app's pages in its folder the same way. Had the help center's loader of `app/(center)` carried `RequireAuthorization()`, TaskBoard's shortcuts page would need a signed-in user too.

The reverse is a risk. An app page in one of the package's folders renders inside the package's layouts. It runs their loaders for every visitor the page lets in, even when the mount requires a signed-in user. With `RequireAuthorization()` on the help center's mount at `/(marketing)/help`, TaskBoard's shortcuts page would still show the list of articles to anyone. A package whose layout loaders send what not every visitor may see puts `RequireAuthorization()` on them itself, which protects the app's pages in their folders too.

A page can refuse a visitor whom the mount's conventions refuse as well. Those conventions then decide how much of the package the visitor sees. The page's 401 or 403 stops at the package's first folder on the way. That folder's boundary renders without the package's layout, as at a layout loader that refuses the visitor, and no layout loader of the package runs.

## 404 and error pages under a mount

A package brings its own `not-found.tsx` and `error.tsx`. An unknown URL below the mount, such as `/help/nope`, renders the package's `not-found.tsx` with status 404. It renders inside the package's layout and the app's layouts above the mount. Without packages, an app renders the root `not-found.tsx` for every unknown URL.

`Page.NotFound()` from an app page does the same when the page's folders do not reach the mount, such as a root `app/[[...slug]]/page.tsx`. The exception is a page whose own nearest not-found is at the mount's URL or below it. A page inside the mount's folder renders its own nearest not-found, as every page does.

A URL is below the mount when its path starts with the prefix's URL, literals in any case. `/HELP/nope` is below `/help`. `/helpx/nope` and `/help%2Fnope` are not. With a mount inside another, the deepest one takes the URL. A mount at the root URL leaves unknown URLs to the app's `not-found.tsx` and renders its own only in an app that has none.

Before anything on the way loads, Netjes authorizes each layout loader there, under its own conventions and `MapPages()`'s authorization. It also authorizes each folder of the package, under its mount's conventions. A visitor that one of them refuses gets the nearest not-found above it, with status 404. The loaders from there down never run for them.

The loaders that do run, run for the user a page there would have. The schemes that the policies on the way name sign the visitor in, and that user stays on the request, as the authorization middleware leaves it for a page. Take a package mounted inside a back office's section, behind a policy that names the back office's scheme. Its not-found renders inside that section for the back office's staff, still signed in. See [ADR 0059](../decisions/0059-a-not-founds-layout-loaders-run-for-the-user-their-policies-sign-in.md).

A fallback policy that refuses a visitor challenges the unknown URL first, as everywhere, because the fallback endpoint carries no authorization of its own. A package with a sign-in scheme of its own would then send its staff, and everyone else, to the site's login for a mistyped URL. `ConfigureNotFound(...)` on the mount gives the unknown URLs below it an endpoint of their own, with the conventions you give it and no others:

```csharp
app.MapHelpCenter("/help")
    .ConfigureNotFound(notFound => notFound.AllowAnonymous());
```

Under the fallback policy, `/help/nope` is now the package's not-found with status 404, and the rest of the app keeps its policy. The layout loaders on the way are still authorized one by one, so a visitor the package refuses gets the not-found above its protected folders. A mount inside this one with no `ConfigureNotFound` of its own takes these conventions. Call it before `MapPages()`.

A mount at the root URL cannot have one. Neither can a mount whose URL is values alone, such as `/[tenant]`. A value matches any segment, so its not-found would answer the unknown URLs below the app's other mounts too. See the [C# API](../reference/csharp-api.md#pagepackagebuilder) and [ADR 0060](../decisions/0060-the-not-found-below-a-mount-takes-conventions-of-its-own.md).

## The app's root layout

A package that draws a whole page around its own pages (header, navigation and footer) must not render inside the app's site header. Keep the app's root layout to what every page needs, and put the site's chrome in a route group layout of its own:

```text
app/
  layout.tsx                  providers and the skip link only
  (site)/layout.tsx           the site's header and footer
  (site)/page.tsx             /
  (site)/blog/[slug]/page.tsx /blog/hello
```

```csharp
app.MapBackOffice("/back-office");   // outside (site): inside the bare root layout only
```

The URLs do not change, because a route group adds no URL segment. The client router moves between the groups without loading a new document.

A package that draws its own shell declares it with `PagePackage.DrawsItsOwnShell`. The `package-shell` route warning then names an app whose root layout has no route group layout directly below it, such as `app/(site)/layout.tsx`. See the [C# API](../reference/csharp-api.md#pagepackage). A package that draws no shell, as the help center does, renders inside the app's chrome and needs none of this.

Keep the "Skip to content" link first in the root layout. Its target, `<main id="content">`, moves into the layouts that draw the chrome. These are the site's group layout and the shell of a package that draws one, which gives its main element that id.

## Export, sitemap and Content-Security-Policy

A package's pages are exported and listed in the sitemap by the same rules as the app's own pages. A page action, a page that needs a signed-in user, or a dynamic page without static parameters stops `netjes export`. An app that exports its site and mounts such a package leaves the package's pages out on the mount, as the Blog does:

```csharp
app.MapHelpCenter("/help").ExcludeFromExport();   // .ExcludeFromSitemap() leaves them out of sitemap.xml
```

Both conventions cover the package's pages, not the app's pages under the prefix. See [Static export](static-export.md#what-cannot-be-exported).

A package's pages render under the app's Content-Security-Policy and add no inline script of their own. A page that streams needs a policy with a nonce, see [Hash-based](security.md#hash-based). A package whose pages stream declares it with `PagePackage.RequiresNonce`. The `package-nonce` route warning then names an app whose `NetjesOptions.ContentSecurityPolicy` refuses inline scripts without a `{nonce}`.

## Updating a package

Install both halves at the new version, then run `npx netjes generate`. The app's generated file routes the package's pages, so a release that adds or renames a page changes it. `netjes generate --check` fails until the file is written again. An app that updates only one half stops at startup with the version line above.

A release can add a page of a shape the app has, or a segment file in a folder where the app has one. The app then stops at startup and names both files. Replace the package's page with `.Override`, or move the app's.

## Writing a page package

Develop a page package inside an app that mounts it, as the help center is developed in the Blog. An npm workspace links the npm half into the app's `node_modules`, a project reference brings the C# half, and the app writes the package's generated file.

### The npm half

```json
{
  "name": "@acme/help-center",
  "version": "1.2.0",
  "type": "module",
  "files": ["app", "src", "styles", "generated"],
  "exports": { ".": "./src/index.ts", "./generated": "./generated/netjes.ts" },
  "peerDependencies": { "netjes": "^0.0.7", "react": "^19.3.1", "zod": "^4.6.7", "@tanstack/react-query": "^5.105.0" },
  "netjes": { "pages": "app", "sources": ["app", "src"], "css": "styles/help-center.css", "nuget": "Acme.HelpCenter" }
}
```

The `netjes` field marks a page package. `peerDependencies.netjes` names the Netjes versions it supports, and the app checks them against the Netjes it runs. The package's code imports `netjes`, React, zod and TanStack Query as peers, so the app's one copy of each serves both.

| Field | Default | What it is |
|---|---|---|
| `pages` | `app` | The folder of the package's page, layout and boundary files, under the conventions of `app/`. |
| `sources` | `pages`, and `src` when the package has it | The folders that hold its Tailwind classes. |
| `css` | none | A stylesheet that the app's Tailwind build imports. It holds the package's tokens. |
| `nuget` | none | The NuGet package of its C# half, which `netjes info` and the version check name. |

Every path is relative and stays inside the package. The package ships its pages and components as TypeScript and its styles as Tailwind classes, which the app's build compiles. It ships no `public/` folder: an image or a font is an import, which Vite bundles. See the [Vite plugin](../reference/vite-plugin.md#page-packages).

### pnpm workspaces

In a pnpm workspace with isolated dependencies, put `netjes`, `react` and the other shared runtime libraries your pages import in the page package's `peerDependencies`. Declare compatible versions in its `devDependencies` too, so its own typecheck and tests resolve them. The app supplies the shared peers and declares its own `vite`, `tailwindcss` and `@tailwindcss/vite` in its `devDependencies`.

A page package can use Netjes's strict TypeScript flags by package name. Set `include` to the package's files and `types` to the ambient types they need. This example checks browser-only pages and components:

```json
{
  "extends": "netjes/tsconfig.strict-app.json",
  "compilerOptions": { "types": [] },
  "include": ["app", "src", "generated"]
}
```

Declare each shared config as a devDependency of the workspace package whose config references it. The Vite plugin checks a linked page package's `extends` chain from the config that declares each reference, also when the app and the page package have separate `node_modules` directories. A shared config published through package exports needs a JSON entry that both TypeScript and the app's Vite version can resolve.

The plugin adds Tailwind `@source` entries for listed page packages. Another workspace library can supply components with Tailwind classes that Tailwind does not scan. Add an `@source` for it in the app's stylesheet, with a path relative to that stylesheet. `apps/site/app/globals.css` can include `@source "../../../packages/ui/src";`.

Setting `server.fs.allow` in the app's Vite config replaces the default workspace-root entry. Netjes adds its own real path and the real paths of the listed page packages to your list. Include the app root and any other workspace source directories Vite must serve.

Why the app's own Vite and Tailwind run the dev server, and why a package extends Netjes's flags by package name: [ADR 0077](../decisions/0077-the-app-supplies-vite-and-tailwind.md).

### Pages and links

A package's pages read their props through its own generated file. They link with the components it exports, which put the mount in front of every href:

```tsx
// app/(center)/layout.tsx
import { defineLayout } from 'netjes';
import { layouts, Link, route } from '../../generated/netjes.ts';

export default defineLayout(layouts['app/(center)'], function CenterLayout({ articles, children }) {
  return (
    <div>
      <nav aria-label="Articles">
        {articles.map((a) => <Link key={a.slug} href={route('/articles/[slug]', { slug: a.slug })}>{a.title}</Link>)}
      </nav>
      {children}
    </div>
  );
});
```

Write hrefs below the mount, as if the package were mounted at the root. Here `route('/articles/[slug]', ...)` is `/articles/privacy`. The file's `Link` turns it into `/help/articles/privacy` where the app mounted the package at `/help`, and into `/acme/help/articles/privacy` under `/[tenant]/help`. It then puts the app's base path in front.

Each page payload carries the mounts' URLs for the request (`mounts`), and the components read them from the page being rendered. So two renders at once, of two tenants, each link below their own.

`Form`, `SubmitButton` and `useRouter` work the same way. `usePathname` gives the path below the mount. `useHref` gives a URL below the mount for a plain `<a>` or a `fetch`:

```tsx
import { endpointUrl, useHref } from '../generated/netjes.ts';

const url = useHref(endpointUrl('POST /messages'));   // /help/messages, under the base path
```

A mounted href is a path below the mount or a link within the page (`?page=2`, `#top`). Another host, a scheme and a `..` segment throw, because they would leave the mount. To link to the app's pages or to another site, use the core `Link` from `netjes` with an `Href` that the package's C# side sends. Such a URL is the app's, with the mount already in it.

On a page outside a mount whose prefix has a value, a package component that links below the mount throws, because there is no tenant to link below. See [`mounted`](../reference/react-api.md#mounted).

### Styles

A package styles its pages with Tailwind classes built from its own tokens. The tokens are CSS variables with the package's own prefix. Its `css` file defines them and maps them into Tailwind's theme:

```css
/* styles/help-center.css */
:root {
  --help-accent: #0f6f6a;
  --help-ink: #13302e;
}

@theme inline {
  --color-help-accent: var(--help-accent);
  --color-help-ink: var(--help-ink);
}
```

The Vite plugin imports that file into the app's stylesheet after its `@import "tailwindcss"`. It adds each `sources` folder as an `@source`, so the app's Tailwind build generates the package's classes, such as `bg-help-accent`. The app's Tailwind version and theme apply.

An app restyles the package by setting the variables in its own stylesheet, as TaskBoard does. The app's build needs Tailwind on: `tailwind: false` together with `packages` makes the plugin throw. Hand-written package CSS shares the app's stylesheet, so scope it under the package's own root element.

### The C# half

The C# half is a class library with `<FrameworkReference Include="Microsoft.AspNetCore.App" />` and a reference to the `Netjes` package. It holds the descriptor and the extension the app calls:

```csharp
public static class HelpCenterPackage
{
    public static PagePackage Package { get; } = new("@acme/help-center", typeof(HelpCenterPackage).Assembly);
}

public static class HelpCenterEndpoints
{
    public static PagePackageBuilder MapHelpCenter(this IEndpointRouteBuilder app, string prefix = "/help")
    {
        var help = app.MapPagePackage(HelpCenterPackage.Package, prefix);
        var mount = help.Mount;

        help.MapPageLoader("/", (HelpCenterStore store) => Page.Props(new HomeProps(store.Links())));
        help.MapLayoutLoader("app/(center)", (HelpCenterStore store) => Page.Props(new CenterProps(store.Links())));
        help.MapPageAction("/articles/[slug]", (string slug, [FromForm] FeedbackForm form, HelpCenterStore store, HttpContext http) =>
        {
            store.AddFeedback(slug, form.Comment);
            return Page.Redirect(mount.Url($"/articles/{Uri.EscapeDataString(slug)}?feedback=sent", http.Request.RouteValues));
        });
        help.MapAction("help.vote", (VoteInput input, HelpCenterStore store) => ServerAction.Ok(store.Vote(input.Slug, input.Helpful)));
        help.MapPost("/messages", (MessageRequest request, HelpCenterStore store) => TypedResults.Ok(store.AddMessage(request)));

        return help;
    }
}
```

`PagePackage`'s version is the assembly's informational version without its `+` suffix. It must equal the npm half's version.

With instant loading, every visitor receives the mount folders in the document, so use public names for route groups and parameters too.

`MapPagePackage` returns a builder that maps everything below the mount:

- `MapPageLoader` and `MapPageAction` take a pattern below the mount (`/` is the mount's own page). They accept only the package's own pages.
- `MapLayoutLoader` takes the layout's folder in the package, `app/(center)`, or its URL below the mount. It accepts only the package's own layouts.
- `MapAction` maps at `/_netjes/actions/{name}`, as on the app. Server action names share one namespace with the app and every other package, so start them with the package's name (`help.vote`). Names that differ only in case count as one. A second one stops the app.
- `MapGet`, `MapPost` and the other minimal API calls map below the mount's URL: `/help/messages`.
- The prefix's values bind as they do for the package's pages. A loader of a package mounted at `/[tenant]/help` can take `string tenant`.

`MapPageLoader`, `MapPageAction`, `MapLayoutLoader` and `MapAction` throw on a `MapGroup` made from the mount. The app's own `MapPageLoader`, `MapPageAction` and `MapLayoutLoader` throw for the package's pages and layouts, and the message names the mount. Return the builder so the app can add conventions and overrides.

Build every URL the C# side writes, such as a redirect, an email or a cookie's path, with `PagePackageMount.Url(path, values)`. Pass the request's route values for the prefix's own values. `mount.Url("/articles")` is `/help/articles`. A service of the package that runs outside a request finds the mount in the singleton `PagePackageMounts`. See [C# API](../reference/csharp-api.md#pagepackagemount).

An endpoint of the package renders one of its own pages with `mount.Render`, for example a form shown again after a rate limiter refused it. Write the pattern below the mount: `mount.Render("/sign-in", props)` renders `/help/sign-in` where the package is mounted at `/help`, wherever the app put it.

Set `DrawsItsOwnShell` on the descriptor when the package's layout draws a whole page. Set `RequiresNonce` when its pages stream (`Page.Defer`, or a Suspense boundary still waiting when the shell goes out).

### Letting an app place your pages

Take a [`PagePackagePlacement`](../reference/csharp-api.md#pagepackageplacement) in your extension and pass it on. Map each minimal API endpoint with `GroupFor`, which gives the route group of the prefix that has the path:

```csharp
public static PagePackageBuilder MapBackOffice(this IEndpointRouteBuilder app, string prefix, PagePackagePlacement? placement = null)
{
    var office = placement is null
        ? app.MapPagePackage(BackOfficePackage.Package, prefix)
        : app.MapPagePackage(BackOfficePackage.Package, prefix, placement);

    office.MapPageLoader("/people", (PeopleStore store) => Page.Props(new PeopleProps(store.All())));   // at either prefix
    office.GroupFor("/people").MapGet("/people/export", (PeopleStore store) => TypedResults.File(store.Export(), "text/csv"));
    return office;
}
```

`MapPageLoader`, `MapPageAction`, `MapLayoutLoader` and `MapAction` stay on the builder and find the prefix themselves. An endpoint mapped on the builder itself is below the first prefix. When the placement has its path, the app stops with a message that names the `GroupFor` call, because the package's links go to the other prefix.

Build URLs with `mount.Url(path)` and render with `mount.Render(path)`, as always. Both pick the prefix. `mount.Pattern` is the first prefix alone, so do not put a path behind it yourself.

### Its generated file

The app the package is developed in writes the package's generated file next to its own:

```csharp
app.MapHelpCenter("/help").WriteTypes("../HelpCenter/generated/netjes.ts");
```

Netjes writes it when that app starts in Development and on `netjes generate`. `netjes generate --check` in that app fails when the file is out of date. Run it in the package's CI.

The file holds the zod schemas of what the package maps through its mount, and its routes. Routes are keyed below the mount, without the prefix's values, so the file is the same wherever an app mounts the package. The package ships it.

The file declares no `module 'netjes'`, so it type-checks in one program with the app's file. Its `Href` checks only the shape of a URL, since a URL from the C# side is the app's. See [A page package's file](../reference/react-api.md#a-page-packages-file).

### Schemas the app reads too

The app's generated file holds none of a package's schemas. Schemas the app's code reads too, such as the props of each block a package stores and the app's pages render, go in an export of the package. Add it through the mount:

```csharp
var mount = app.MapPagePackage(Package, prefix);
mount.AddTypeScriptExport("blocks", "hero", new Dictionary<string, Type> { ["props"] = typeof(HeroBlock) });
mount.AddTypeScriptExport("blocks", "quote", new Dictionary<string, Type> { ["props"] = typeof(QuoteBlock) });
```

The app's and the package's generated files then hold the schemas of `HeroBlock` and `QuoteBlock` and the export:

```ts
export const blocks = {
  "hero": { "props": HeroBlock },
  "quote": { "props": QuoteBlock },
} as const;
```

The app's code imports the export from its own file: `blocks.hero.props.parse(value)`. The package's code imports it from the package's file.

- The package owns the export. Another package cannot add to it.
- A second entry of one key throws at startup. So does an export name that is no identifier or that the file already uses.
- The export's name is taken in both files, so a C# type of the app with that name gets another name.
- A type of the export named like one of the app's own types gets another name in the app's file. The app's schemas keep their names, also when `[TypeScriptName]` gives the name. The package's file keeps the given name.
- `netjes generate --check` fails on the app's file when an export changes, and on the package's file in the app that writes it. Apps run `netjes generate` after updating the package. See [C# API](../reference/csharp-api.md#pagepackagebuilder).

An export of what the app registers through the package, such as the typed data of the widgets an app adds, belongs to that app alone. The package's file ships with the package, so it must not hold it. Pass `appOnly: true` to write the export and its types' schemas in the app's file only:

```csharp
mount.AddTypeScriptExport("widgets", "new-users", new Dictionary<string, Type> { ["data"] = typeof(NewUsersData) }, appOnly: true);
```

All entries of one export need the same `appOnly`. An export that mixes them throws at startup and names the entry.

### Checking it

- **Types.** The app's `npm run typecheck` does not see a package's pages: only the page module map imports them. Type-check them in the package under the strictest flags an app may set: `strict`, `exactOptionalPropertyTypes`, `noUncheckedIndexedAccess` and `noPropertyAccessFromIndexSignature`. Include the package's `app`, `src` and `generated` folders, as the help center's `tsconfig.json` does.
- **Documents.** In the app the package is developed in, `renderDocument` from `netjes/testing` renders a package's page inside the app's layouts and the package's. `mounts` names the prefix: `renderDocument('@acme/help-center/app/contact/page.tsx', { mounts: { '@acme/help-center': '/help' }, props })`. See [The document](testing.md#the-document).
- **Components.** `createTestApp({ mounts: { '@acme/help-center': '/help' } })` gives the package's `Link` and `Form` the mount's URL. See [Options](testing.md#options).
- **The C# side.** Test the loaders and actions through the app that mounts the package, with `WebApplicationFactory`, as for the app's own. See [C# tests](testing.md#c-tests-of-loaders-and-actions). A service that builds URLs from its mount needs no app. `PagePackageMount.ForTests(package, "/help")` makes the mount at any prefix, including `"/[tenant]/help"`. `PagePackageMounts.ForTests(mount)` makes the singleton the service takes. The test reads the URL the service builds without routing a request.

### Versions

Release both halves together, at one version. The C# half takes it from the project's `<Version>` and the npm half from its `package.json`. An app that runs two versions stops at startup.

Write the range of Netjes versions once, in `peerDependencies.netjes`. The .NET app and the Vite plugin both read it as npm does. Before 1.0, `^0.0.7` holds 0.0.7 alone. A package that works with later 0.0.x releases states a wider range, such as `>=0.0.6 <0.1.0`.

## What is not there

- **Replacing a layout, a boundary or another segment file.** `.Override` replaces pages only.
- **Mounting inside a `MapGroup`.** `MapPagePackage` throws there. A group's prefix stays out of the route table, so the package's links and the app's `route()` would not know it. Put the group's prefix in the mount's, `/[tenant]/help`, and its conventions on the mount.
- **Mounting one package twice.** The second mount throws.
- **A package without Tailwind, files in `public/`, or Yarn Plug'n'Play.**
- **Removing a package's pages from the client bundle** when the app replaces them or does not mount the package. They are built and shipped all the same.
- **Putting the app's components into a package's pages.** A package that needs one reads it from a React context of its own, provided in the app's root layout.
