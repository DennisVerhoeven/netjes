![Netjes](assets/netjes-lockup.svg#gh-light-mode-only)
![Netjes](assets/netjes-lockup-on-ink.svg#gh-dark-mode-only)

# Netjes

[![CI](https://github.com/DennisVerhoeven/netjes/actions/workflows/ci.yml/badge.svg)](https://github.com/DennisVerhoeven/netjes/actions/workflows/ci.yml)

**Website:** [netjes.io](https://netjes.io) · **Documentation:** [netjes.io/docs](https://netjes.io/docs)

**Build React apps and sites on ASP.NET Core.** *Netjes* is Dutch for neat and tidy, said "NET-yes".

Netjes is a React framework for .NET teams. You write pages in `app/` with the Next.js App Router conventions, and the server side in C#. ASP.NET Core receives every request and owns routing, data loading, server actions, authorization and caching. A supervised pool of Node processes renders the React tree to HTML, and the browser hydrates it. Later navigations fetch the next page's props as JSON from the same C# endpoints.

## Why Netjes

- **The server is ASP.NET Core.** Loaders and actions are minimal API handlers. They get dependency injection, model binding, ASP.NET Core authentication, `RequireAuthorization()` and the data access you already use. There is no second server to deploy or keep in step.
- **The pages are React.** Layouts, loading and error boundaries, client navigation, Suspense and streaming. Vite, Tailwind CSS, TanStack Query and Vitest come set up.
- **Types come from C#.** The C# records are the source. `generated/netjes.ts` holds zod schemas, typed server action references, typed routes and typed endpoint URLs. A renamed property or a mistyped link is a type error.
- **Forms work without JavaScript.** A form that calls a C# server action posts as a plain HTML form when scripts are off. The page comes back with its errors and what was typed.

## A small example

A page, its C# loader and a server action. `Program.cs` registers Netjes and maps the feature:

```csharp
builder.Services.AddNetjes();
builder.Services.AddSingleton<PostStore>();

var app = builder.Build();
app.UseNetjes();
app.UseAntiforgery(); // after authentication, if you have it

app.MapPostPages();
app.MapPages(); // every other page file, plus the 404 fallback
app.Run();
```

```csharp
// Features/Posts/PostPages.cs
using Microsoft.AspNetCore.Mvc; // for [FromForm]

public static class PostPages
{
    public sealed record PostProps(string Slug, string Title, string Body, int Likes);

    public sealed record LikeInput
    {
        public string Slug { get; init; } = "";
    }

    public static void MapPostPages(this IEndpointRouteBuilder app)
    {
        // The page's loader, in place of a server component: it binds like a minimal API handler.
        app.MapPageLoader("/blog/[slug]", (string slug, PostStore posts) =>
            posts.Find(slug) is { } post
                ? Page.Props(new PostProps(post.Slug, post.Title, post.Body, posts.LikesOf(slug)))
                    .WithMetadata(new PageMetadata { Title = post.Title })
                : Page.NotFound());

        // A server action: POST /_netjes/actions/posts.like, behind antiforgery and an origin check.
        app.MapAction("posts.like", ([FromForm] LikeInput input, PostStore posts) =>
        {
            if (posts.Find(input.Slug) is null)
            {
                return ServerAction.NotFound();
            }

            posts.Like(input.Slug);
            return ServerAction.Ok().Refresh(); // the page loads again, with the new count
        });
    }
}
```

```tsx
// app/blog/[slug]/page.tsx
import { Form, Link, definePage, useAction } from 'netjes';
import { pages, route, serverActions } from '../../../generated/netjes.ts';

// pages['/blog/[slug]'] is the zod schema of the C# PostProps record.
export default definePage(pages['/blog/[slug]'], function Post({ slug, title, body, likes }) {
  const [, like, pending] = useAction(serverActions['posts.like']);
  return (
    <article>
      <Link href={route('/blog')}>All posts</Link>
      <h1>{title}</h1>
      <p>{body}</p>
      {/* Without JavaScript this is a plain form post, and the page comes back with the new count. */}
      <Form action={like}>
        <input type="hidden" name="slug" value={slug} />
        <button disabled={pending}>Like ({likes})</button>
      </Form>
    </article>
  );
});
```

`app/blog/[slug]/page.tsx` is the route `/blog/{slug}`. ASP.NET Core matches the route, runs the loader and renders the page on the server. `<Link>` navigates in the browser. In development the app rewrites `generated/netjes.ts` when it starts, so `pages['/blog/[slug]']` and `serverActions['posts.like']` follow the C# records.

## Quick start

You need the .NET 10 SDK and a supported Node.js. [Requirements](#requirements) lists the versions.

```bash
npx netjes new my-app
cd my-app
npm run dev          # http://localhost:5080
```

`netjes new` writes an ASP.NET Core app with a root layout, a page with a C# loader and a form that calls a validated server action. It adds component tests, a C# test project, a Playwright suite, Tailwind CSS, the generated types and Docker files for development and production.

Edit a page and Vite updates the browser. Edit the C# and `dotnet watch` applies it.

[Getting started](docs/getting-started.md) takes that app from the first page to a deployed container. If you know the Next.js App Router, [Coming from Next.js](docs/coming-from-nextjs.md) maps each of its concepts to the Netjes counterpart.

## Features

- **Routing** with the App Router file conventions: layouts, templates, route groups, dynamic, catch-all and optional catch-all segments, parallel and intercepting routes, and `loading`, `error`, `not-found`, `forbidden` and `unauthorized` boundaries. Each page has one URL. Missing addresses get redirects and 410 responses (`MapNotFoundHandler`). The client router prefetches, restores back and forward from memory, and announces and focuses after navigating to another page. Base paths and locale routing redirect to the visitor's locale, can leave the default locale without a prefix, and add `hreflang` alternates. [Routing](docs/guides/routing.md)
- **Data loading** in C#: page loaders, shared props for every page and public configuration read at runtime. Layout loaders are skipped on navigations within their section. TanStack Query is seeded from the loader, so queries render on the server. [Data loading](docs/guides/data-loading.md)
- **Server actions and forms.** Actions are C# endpoints with typed references and DataAnnotations validation. `<Form>` falls back to a plain post without JavaScript. Antiforgery, same-origin checks, revalidation, uploads and downloads are included. [Actions and forms](docs/guides/actions-and-forms.md)
- **Page packages.** An npm and NuGet package pair supplies pages, layouts, loaders and actions. One C# call mounts it at a prefix and merges its pages into the app's folders. The app's Vite and Tailwind build builds them. Links follow the mount, the package has its own generated file, and the app can replace one of its pages or put some of them at a second prefix. [Page packages](docs/guides/page-packages.md)
- **Rendering and streaming.** Documents stream. `Page.Defer` handles slow values. `loading.tsx` and Suspense show fallbacks. Crawlers get complete documents. `dynamic()` loads a component on demand, and `clientOnly()` renders it only in the browser. In production the browser renders a page itself while no Node process is ready. [Rendering and streaming](docs/guides/rendering-and-streaming.md)
- **Caching.** Pages are output-cached, with static and render-time cache tags (`WithCacheTags`, `IPageCacheTags`). Revalidate by tag or path from actions or from anywhere. Draft mode bypasses the cache. `.CacheQueryKeys` keeps query strings a page does not read out of it. [Caching](docs/guides/caching.md)
- **Metadata** from page files or from C#: titles with templates, descriptions, and Open Graph, Twitter and robots tags. Static and generated social images sit beside routes (`opengraph-image`, `twitter-image`). Icons and a web app manifest are files in `app/`. Also `viewport`, absolute URLs from one `SiteUrl`, a sitemap and `robots.txt` from the route table, and `<Script>`. [Metadata](docs/guides/metadata.md)
- **Offline pages.** A page that opts in with `.AvailableOffline()` is kept in the service worker's cache, one per visitor, and shown when the network fails. It makes an installed app possible. [Offline pages](docs/guides/offline.md)
- **Images.** `<Image>` uses an optimiser endpoint with configured widths and allow-listed remote hosts. It serves public files from an app's file store (`AddNetjesImageSource`) and aspect cuts around a crop and focal point. `IImageTransformer` resizes private rasters. SkiaSharp adds optional resizing and WebP. [Images](docs/guides/images.md)
- **Static export.** `netjes export` writes every page as a complete HTML file, with `sitemap.xml`, `robots.txt` and any endpoint marked `.IncludeInExport()`. [Static export](docs/guides/static-export.md)
- **Security defaults.** `UseNetjes()` sends `nosniff` on every response, and every document gets the other security headers. A Content-Security-Policy with nonces or hashes is opt-in. Actions have body limits, redirects are safe, and the image endpoint is guarded. [Security](docs/guides/security.md)
- **Testing.** The Vite plugin sets up Vitest, and a harness renders pages and components with a fake router and fake actions. `renderDocument` and `inlineScriptHashes` give a page's whole document and the hashes of its inline scripts. C# tests run against the real app. New apps get a C# test project and a Playwright suite for a development and a production server. [Testing](docs/guides/testing.md)
- **Deployment.** `dotnet publish` runs the client build and ships it with the app. It also covers Docker, health checks, OpenTelemetry traces and metrics, and several instances behind a load balancer. [Deployment](docs/guides/deployment.md)
- **Coding agents.** New apps come with an `AGENTS.md` and a Netjes skill. The docs are published as `llms.txt` and `llms-full.txt`. [Coding agents](docs/guides/coding-agents.md)

## Documentation

| | |
|---|---|
| Start | [Getting started](docs/getting-started.md), [Coming from Next.js](docs/coming-from-nextjs.md) |
| Guides | [Routing](docs/guides/routing.md), [Data loading](docs/guides/data-loading.md), [Actions and forms](docs/guides/actions-and-forms.md), [Page packages](docs/guides/page-packages.md), [Rendering and streaming](docs/guides/rendering-and-streaming.md), [Caching](docs/guides/caching.md), [Offline pages](docs/guides/offline.md), [Images](docs/guides/images.md), [Metadata](docs/guides/metadata.md), [Static export](docs/guides/static-export.md), [Redirects, rewrites and headers](docs/guides/redirects-rewrites-headers.md), [Security](docs/guides/security.md), [Testing](docs/guides/testing.md), [Deployment](docs/guides/deployment.md), [Coding agents](docs/guides/coding-agents.md) |
| Reference | [React API](docs/reference/react-api.md), [C# API](docs/reference/csharp-api.md), [Options](docs/reference/options.md), [The netjes command](docs/reference/cli.md), [Vite plugin](docs/reference/vite-plugin.md) |
| How it works | [Architecture](docs/architecture.md), [Design decisions](docs/decisions/README.md) |
| Project | [Roadmap](docs/roadmap.md), [Changelog](CHANGELOG.md), [Contributing](CONTRIBUTING.md), [Security policy](SECURITY.md) |

[docs/README.md](docs/README.md) lists every page.

Two example apps show the pieces together. Both mount the [help center](examples/HelpCenter/README.md), an example page package. The [Blog](examples/Blog/README.md) has a catch-all docs section, a guestbook that works without JavaScript, a JSON API used through TanStack Query, streaming, images and a static export. [TaskBoard](examples/TaskBoard/README.md) is a multi-tenant project tracker. It has cookie authentication, Postgres through EF Core, protected sections, optimistic updates, Testcontainers tests and a production Docker Compose stack behind a TLS proxy.

## Packages

| Package | What it holds |
|---|---|
| [`netjes`](packages/netjes/README.md) on npm | The Vite plugin, the client router and components, the sidecar that renders pages, the `netjes` command and the app template |
| [`Netjes`](src/Netjes/README.md) on NuGet | The ASP.NET Core library: routing from `app/`, loaders, server actions, rendering, caching, the image endpoint, type generation |
| [`Netjes.Images.SkiaSharp`](src/Netjes.Images.SkiaSharp/README.md) on NuGet | Optional image processing for `<Image>` and `IImageTransformer`: resizing, aspect cuts and WebP |

The three are released together under one version. An app uses the same version of `netjes` and `Netjes`. `netjes new` pins it and `netjes info` checks it.

## Requirements

- The .NET 10 SDK. Apps target `net10.0`.
- Node.js `^22.22.2 || ^24.15.0 || >=26.0.0`, at build time and next to the app in production. The odd releases 23 and 25 are not supported.
- React and React DOM 19.2 or newer in the 19.x series, Vite 7 or newer, and zod 4 for the generated schemas. Use zod 4.4.0 or newer: older versions make pages under a Content-Security-Policy without `'unsafe-eval'` report a violation, see [zod in the browser](docs/guides/security.md#zod-in-the-browser). `netjes new` installs them.
- Docker, only for the template's container setup.
- Linux, macOS or Windows. CI runs the .NET and JavaScript tests on all three. The tests that need Docker run on Linux only, and so do the end-to-end suites and the package check.

## Status

Netjes is at 0.0.10. Until 1.0, a new version can change the API. The [changelog](CHANGELOG.md) says what changed and what to do about it.

Not supported:

- Showing the target's `loading.tsx` at once on a client navigation. The router waits for the next page's payload, then shows it.
- Client navigation in static exports: exported pages navigate with full page loads.
- Intercepting folders outside a `@slot`.

The [roadmap](docs/roadmap.md) has what comes next.

Left out by design:

- React Server Components. Data comes from C# loaders as props, and every component ships to the browser. See [ADR 0010](docs/decisions/0010-app-router-with-csharp-layout-loaders.md).
- Serverless and edge hosts. Pages render in long-lived Node processes next to the .NET app. See [ADR 0001](docs/decisions/0001-react-renders-in-node-sidecars.md).

## Community

Ask questions in [GitHub Discussions](https://github.com/DennisVerhoeven/netjes/discussions). Report bugs in the [issue tracker](https://github.com/DennisVerhoeven/netjes/issues). Read [CONTRIBUTING.md](CONTRIBUTING.md) before a pull request, and follow the [Code of Conduct](CODE_OF_CONDUCT.md). Report security problems privately, as [SECURITY.md](SECURITY.md) describes, not in the issue tracker.

## Licence

Netjes is released under the [MIT licence](LICENSE). Apps that opt into [generated social images](docs/guides/metadata.md#generated-social-images) bundle the optional [Satori](https://github.com/vercel/satori) and [resvg-wasm](https://github.com/thx/resvg-js) peers under MPL-2.0. The bundled [Geist font](https://github.com/vercel/geist-font) is under the SIL Open Font License.
