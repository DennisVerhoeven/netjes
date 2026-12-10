# Netjes

The ASP.NET Core half of [Netjes](https://github.com/DennisVerhoeven/netjes), a React framework for building apps and sites on ASP.NET Core. Pages live in `app/` with the Next.js App Router conventions; this package turns them into endpoints, runs their C# loaders and server actions, renders them through a supervised pool of Node processes, and handles caching, images and the generated TypeScript types. The npm package [`netjes`](https://www.npmjs.com/package/netjes), released at the same version, is the other half: the Vite plugin, the client router and the renderer.

## Start an app

```bash
npx netjes new my-app
```

That writes an app with both halves set up. To add Netjes to a project you have, reference this package and install the npm half at the same version (0.0.6 here; the two are released together):

```bash
dotnet add package Netjes --version 0.0.6
npm install netjes@0.0.6 react react-dom zod @tanstack/react-query
```

```csharp
using Microsoft.AspNetCore.Mvc; // for [FromForm]

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddNetjes();

var app = builder.Build();
app.UseNetjes();
app.UseAntiforgery(); // after authentication, if you have it

app.MapPageLoader("/", (TimeProvider time) => Page.Props(new HomeProps("Hello from C#", time.GetUtcNow())));
app.MapAction("home.greet", ([FromForm] GreetInput input) => ServerAction.Ok(new Greeting($"Hello, {input.Name}!")));
app.MapPages(); // every other page file, plus the 404 fallback

app.Run();

public sealed record HomeProps(string Message, DateTimeOffset RenderedAt);
public sealed record GreetInput { public string? Name { get; init; } }
public sealed record Greeting(string Text);
```

Beyond pages and actions it serves the icons and manifest in `app/` and social images in route folders, redirects paths without a locale to the visitor's locale (`MapLocaleRedirect()`) and generates `hreflang` alternates for localized pages (`AddNetjesLocalization`, with the default locale optionally unprefixed), lets pages opt in to offline storage with `.AvailableOffline()` for the app's service worker, and tells proxies not to buffer streamed responses ([Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md), [Routing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/routing.md#locales), [Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md)).

A page package, a NuGet package and an npm package of one version that bring pages, layouts, loaders and actions, is mounted with the extension it provides, which calls `MapPagePackage`: `app.MapHelpCenter("/help")` before `app.MapPages()`, with the npm half in `netjes({ packages })` ([Page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md)). Its pages merge into the app's folders under the prefix, and the app stops at startup when the two halves, or the package and Netjes, are versions that do not fit.

The package adds build targets to the project: `using Netjes` when implicit usings are on, `node_modules`, `dist` and Playwright's output folders kept out of the build, `package.json`, `package-lock.json` and the `tsconfig*.json` files next to the project file kept out of the build output and the publish folder, and `dotnet publish` running `npm run build` and shipping `dist/`. The app needs the .NET 10 SDK and, at build time and in production, Node.js `^22.22.2 || ^24.15.0 || >=26.0.0` (Node.js 22.22.2 or a later 22, 24.15.0 or a later 24, or 26 or newer).

## Documentation

Use `AddNetjesImageSource` to let the optimizer read specific public revisions from an app's file store. For private raster files, use `IImageTransformer` inside the app's own permission-checked endpoint. See the [images guide](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/images.md).

- [Getting started](https://github.com/DennisVerhoeven/netjes/blob/main/docs/getting-started.md)
- [All guides](https://github.com/DennisVerhoeven/netjes/blob/main/docs/README.md)
- [C# API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/csharp-api.md)
- [Options](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/options.md)
- [Architecture](https://github.com/DennisVerhoeven/netjes/blob/main/docs/architecture.md)

Report bugs in the [issue tracker](https://github.com/DennisVerhoeven/netjes/issues), and security problems privately, as the [security policy](https://github.com/DennisVerhoeven/netjes/security/policy) describes. MIT licensed.
