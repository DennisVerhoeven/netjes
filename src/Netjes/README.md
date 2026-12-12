# Netjes

The ASP.NET Core half of [Netjes](https://github.com/DennisVerhoeven/netjes), a React framework for apps and sites on ASP.NET Core. Pages live in `app/` with the Next.js App Router conventions. This package turns them into endpoints, runs their C# loaders and server actions, renders them through a supervised pool of Node processes, and handles caching, images and the generated TypeScript types. The npm package [`netjes`](https://www.npmjs.com/package/netjes), released at the same version, is the other half: the Vite plugin, the client router and the renderer.

## Start an app

```bash
npx netjes new my-app
```

This writes an app with both halves set up. To add Netjes to an existing project, reference this package and install the npm half at the same version (0.0.6 here; the two are released together):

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

Beyond pages and actions, Netjes:

- serves the icons and manifest in `app/` and social images in route folders ([Metadata](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/metadata.md));
- redirects paths without a locale to the visitor's locale with `MapLocaleRedirect()`, and generates `hreflang` alternates for localized pages with `AddNetjesLocalization`, where the default locale can go unprefixed ([Routing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/routing.md#locales));
- stores pages offline for the app's service worker when they opt in with `.AvailableOffline()` ([Offline pages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/offline.md));
- tells proxies not to buffer streamed responses.

A page package is a NuGet package and an npm package of one version that bring pages, layouts, loaders and actions. Mount it with the extension it provides, which calls `MapPagePackage`, before `app.MapPages()`: `app.MapHelpCenter("/help")`. List the npm half in `netjes({ packages })` ([Page packages](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/page-packages.md)). Its pages merge into the app's folders under the prefix. The app stops at startup when the two halves, or the package and Netjes, have versions that do not fit.

The package adds these build targets to the project:

- `using Netjes` when implicit usings are on;
- `node_modules`, `dist` and Playwright's output folders are kept out of the build;
- `package.json`, `package-lock.json` and the `tsconfig*.json` files next to the project file are kept out of the build output and the publish folder;
- `dotnet publish` runs `npm run build` and ships `dist/`.

The app needs the .NET 10 SDK and, at build time and in production, Node.js `^22.22.2 || ^24.15.0 || >=26.0.0` (22.22.2 or a later 22, 24.15.0 or a later 24, or 26 or newer).

## Documentation

- [Getting started](https://github.com/DennisVerhoeven/netjes/blob/main/docs/getting-started.md)
- [All guides](https://github.com/DennisVerhoeven/netjes/blob/main/docs/README.md)
- [C# API](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/csharp-api.md)
- [Options](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/options.md)
- [Architecture](https://github.com/DennisVerhoeven/netjes/blob/main/docs/architecture.md)

To let the image optimizer read specific public revisions from an app's file store, use `AddNetjesImageSource`. For private raster files, use `IImageTransformer` inside the app's own permission-checked endpoint. See the [images guide](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/images.md).

Report bugs in the [issue tracker](https://github.com/DennisVerhoeven/netjes/issues). Report security problems privately, as the [security policy](https://github.com/DennisVerhoeven/netjes/security/policy) describes. MIT licensed.
