# The netjes command

`netjes` comes with the `netjes` npm package. It creates apps, runs them in development and production, builds them, and asks the app itself for its generated types and its route table ([ADR 0007](../decisions/0007-a-node-cli-that-asks-the-app.md)).

In an app, run it with `npx netjes <command>` or through the npm scripts the template sets up (`npm run dev`, `npm run generate`, `npm run routes`). It needs Node.js `^22.22.2 || ^24.15.0 || >=26.0.0` (the range the `netjes` package and the app template declare as `engines`) and the .NET 10 SDK or newer; `netjes info` checks both.

```text
netjes <command> [arguments] [options]
netjes help [<command>]
netjes --version
```

| Command | What it does |
|---|---|
| [`new <dir>`](#netjes-new) | Create an app: ASP.NET Core with React pages, Tailwind CSS, TanStack Query, zod, Vitest, xUnit and Playwright |
| [`dev`](#netjes-dev) | Run the app in Development: `dotnet watch` with C# hot reload, Vite HMR for pages |
| [`build`](#netjes-build) | Generate the types, then build the client and server bundles into `dist/` |
| [`start`](#netjes-start) | Run the app in Production, from a build or a published app |
| [`generate`](#netjes-generate) | Write `generated/netjes.ts` from the C# types |
| [`routes`](#netjes-routes) | Print the route table and its warnings, as the app sees them |
| [`export [dir]`](#netjes-export) | Build, then write every page, and each endpoint marked `IncludeInExport`, into a folder as static files |
| [`info`](#netjes-info) | Check the tools and the project setup |
| [`agents [dir]`](#netjes-agents) | Add `AGENTS.md`, `CLAUDE.md` and the Netjes skill for coding agents to an existing app |

`netjes`, `netjes help` and `netjes --help` list the commands and the options every command takes, and end with a link to this page at the release tag of the installed version (`https://github.com/DennisVerhoeven/netjes/blob/v<version>/docs/reference/cli.md`), which describes that version's commands and options. `netjes help <command>`, `netjes <command> --help` and `netjes <command> -h` print a command's usage, its options with their defaults, and examples.

## Options and arguments

Every command takes these:

| Option | What it does | Default |
|---|---|---|
| `--cwd <dir>` | Run in another directory, usually the app's folder. It must exist. | the current directory |
| `-h`, `--help` | Show help, for the command when one is given. | |
| `-v`, `--version` | Print the version of netjes and exit. | |

Options can come before or after the command and its arguments. `--name Shop` and `--name=Shop` are the same; a value that starts with `-` needs the `=` form (`--cwd=-site`). `--` ends the options: what follows is an argument even if it starts with `-`.

Each command accepts only its own options and the ones above. An unknown command or option, an option without its value, a value for a flag, or one argument too many is a usage error: netjes prints one line on stderr, with a suggestion when one is close, starts nothing, and exits 1.

```console
$ netjes nwe my-shop
netjes: unknown command 'nwe'; did you mean `netjes new`?
$ netjes generate --chek
netjes generate: unknown option '--chek'; did you mean '--check'?
```

## netjes new

```text
netjes new <dir> [--name <Name>] [--packages] [--package-manager npm|pnpm] [--compose] [--skip-install]
```

Creates an app in `<dir>`, installs its packages, and prints where things are and what to run next. Besides the pages and the C# side, the app has a C# test project, `tests/<Name>.Tests` ([the test project](../guides/testing.md#the-test-project)), and a Playwright suite, `e2e/` with `playwright.config.ts` ([the suite of a new app](../guides/testing.md#the-suite-of-a-new-app)). Fetch Playwright's browser once with `npx playwright install chromium` or `pnpm exec playwright install chromium`.

| Argument or option | What it does | Default |
|---|---|---|
| `<dir>` | The folder to create the app in. It must not exist yet, or be empty. | asked for in a terminal; required otherwise |
| `--name <Name>` | The .NET project name and root namespace. | the folder name in PascalCase: `my-shop` gives `MyShop` |
| `--packages` | Use the Netjes NuGet and npm packages even when netjes runs from a Netjes checkout. | off; outside a checkout the packages are used anyway |
| `--package-manager npm\|pnpm` | Choose the package manager for installation and the generated Docker setup. | pnpm when detected, otherwise npm |
| `--compose` | Include the Compose files and a Docker development stage for a standalone pnpm app. npm apps already include them. | off for pnpm |
| `--skip-install` | Write the app and print its install command for you to run. | off |

```bash
npx netjes new my-shop
npx netjes new my-shop --name Shop --skip-install
pnpm dlx netjes new apps/my-shop
```

`netjes new` selects pnpm when launched by pnpm or when an ancestor of the target has `pnpm-workspace.yaml` or `pnpm-lock.yaml`. Use `--package-manager npm` or `--package-manager pnpm` to choose explicitly. With pnpm, the next steps are `pnpm dev` and `pnpm run build`.

For a standalone pnpm app, run `docker build .` from the app folder to build the production image. Pass `--compose` when creating the app to also get the three Compose files and a `dev` stage. Start the development stack with `docker compose up` or develop on the host with `pnpm dev`. See [pnpm images](../guides/deployment.md#pnpm-images).

In a pnpm workspace the CLI rejects `--compose` and warns if the new folder is outside the `packages` globs. Add the folder to those globs and run `pnpm install` to include it in the workspace lockfile. The scaffold writes `Dockerfile` and `Dockerfile.dockerignore` in the app and appends any root `.dockerignore` rules to the generated ignore file. From the workspace root, build with `docker build -f apps/my-shop/Dockerfile .`, using the app's actual path.

Names. The project gets three names: a .NET name (the `.csproj`, the root namespace and the assembly), an npm package name and a title. From the folder name `my-shop` they are `MyShop`, `my-shop` and `My Shop`; a name that starts with a digit gets `App` in front (`1shop` gives `App1shop`), and accents are dropped (`Mijn Café` gives `MijnCafe`, `mijn-cafe` and `Mijn Cafe`). `--name` is used as given for the .NET name, and must be letters and digits starting with a letter; the npm name and the title are made from it (`--name MyShop` gives `my-shop` and `My Shop`). netjes refuses, before it writes anything:

- `--name` with anything other than letters and digits, or starting with a digit (`--name my-shop`; it suggests `--name MyShop`);
- a folder name with no ASCII letters or digits, unless `--name` is given;
- a C# keyword as `--name`, such as `class` or `event` (a keyword cannot name a namespace);
- the name of a type the app's code or its test project uses by its simple name: `Program`, `SiteProps`, `Page`, `ServerAction`, `WebApplication`, `ValueTask`, `DateTimeOffset`, `TimeProvider`, `IEndpointRouteBuilder`, `FromFormAttribute`, `IWebHostBuilder`, `NetjesOptions`, `ISsrRenderer`, `Task`, `CancellationToken`, `NetjesHeaders`, `JsonNode`, `TestContext`, `Assert`, `FormUrlEncodedContent` and `HttpStatusCode`. A root namespace of that name hides the type, and the build fails (CS0101, CS0118 or CS0234). A folder named `page` or `task` is refused for the same reason, as it gives `Page` or `Task`;
- an npm name that is one of the app's own dependencies, such as `react`, `vite` or `netjes` (npm refuses to install a package into one of the same name).

How the app references Netjes. From the published package, the `.csproj` gets `<PackageReference Include="Netjes" Version="[x.y.z]" />` and `package.json` gets `"netjes": "x.y.z"`, both the exact version of the netjes that ran `new`: the C# and npm halves speak one protocol. Run from a Netjes checkout (contributors), it references that checkout instead (a `ProjectReference` and a `file:` dependency), unless `--packages` is given. Such an app imports the package's compiled modules from the checkout's `packages/netjes/dist/`, so build them first, with `npm ci && npm run build` at the checkout's root, and again after changing `packages/netjes`.

Without `<dir>`, netjes asks for the folder when stdin and stdout are a terminal, and fails as a usage error otherwise, so scripts and CI never hang on a prompt. An empty answer or Ctrl+D at the prompt is a usage error too; Ctrl+C stops netjes with exit code 130, before it writes anything.

When installation fails, netjes prints where the app is and returns the package manager's exit code. Fix the error and run `npm install` or `pnpm install` in the app.

Why it follows the package manager: [ADR 0078](../decisions/0078-netjes-new-follows-the-package-manager.md).

## netjes dev

```text
netjes dev [--no-watch]
```

Runs `dotnet watch run` in Development. The app starts its Node sidecar, which runs the Vite dev server, so C# changes hot reload and pages update through Vite HMR. The app listens on `http://localhost:5080` unless `ASPNETCORE_URLS` is set; the Vite dev server uses port 5173 (`Netjes:ViteDevPort`).

| Option | What it does | Default |
|---|---|---|
| `--no-watch` | Run once with `dotnet run` instead of `dotnet watch`. | off |

```bash
netjes dev
ASPNETCORE_URLS=http://localhost:3000 netjes dev
```

There is no `--port` option (nor `-p`): the app's URL sets the port, so `netjes dev --port 3000` fails and says to set `ASPNETCORE_URLS=http://localhost:3000` when you run `netjes dev`. `netjes start` answers the same way. netjes runs the app without its launch profiles, so a profile's `applicationUrl` does not apply either.

Before it starts anything, netjes checks that the folder has a `.csproj`, that `netjes` and `vite` are installed (`npm install`), that the app's port is free when the app gets one localhost URL, and that the Vite dev server's port is free. It reads Vite's port from the same settings as the app: `Netjes__ViteDevPort` from the environment, else `Netjes:ViteDevPort` from `appsettings.Development.json` (or the file of the environment `ASPNETCORE_ENVIRONMENT` names) or `appsettings.json`, else 5173. A port the app sets in code is not seen: netjes checks the one it read instead, and the app itself reports when the port it set is taken. Setting `Netjes__ViteDevPort` to the same port makes netjes check that one. Each of the checks fails with one line saying what to do, and exit code 1:

```text
netjes dev: port 5173 is in use, and the Vite dev server needs it; stop what is using it, or move Vite to another port: Netjes__ViteDevPort=5174 netjes dev
```

When the Vite dev server or the Node.js processes cannot start, such as for an error in `vite.config.ts` or a package it imports that is not installed, the app logs why in one log entry and exits with code 1, and `dotnet watch` waits for a file to change before it starts the app again (Ctrl+R starts it at once).

Stop it with Ctrl+C. `dotnet watch` does not stop on SIGTERM, so a tool that runs `netjes dev` for you (an IDE task, a process manager) should stop it with SIGINT.

## netjes build

```text
netjes build
```

Writes `generated/netjes.ts` (as `netjes generate` does), then runs `vite build` and `vite build --ssr`, which write `dist/client/` and `dist/server/`. It stops at the first step that fails, with that step's exit code. It runs the vite installed in the app's `node_modules`; when there is none it says to run `npm install`, and never downloads one.

`dotnet publish` runs `npm run build` itself (through `build/Netjes.targets`) and ships `dist/` with the app.

## netjes start

```text
netjes start [--dll <path>]
```

Runs the app in Production: `dotnet run -c Release` in the project, or `dotnet <path>` for a published app. In Production the app in the project serves the build in `dist/`; when `dist/` has none, netjes says to run `netjes build` first and starts the app anyway (an app can keep its build elsewhere with `NetjesOptions.DistDirectory`), which then stops with one line saying there is no build, and exit code 1. A published app runs from the folder the `.dll` is in, as it does when you start it by hand there: it serves the published `dist/` and reads the published `appsettings*.json`, not the project's. A relative path is resolved against the folder `netjes` runs in, or `--cwd`. `netjes` stops with an error when the path is not a file.

| Option | What it does | Default |
|---|---|---|
| `--dll <path>` | Run a published app's `.dll` (from `dotnet publish`) instead of the project, and run it from the `.dll`'s folder. | `dotnet run -c Release` in the project |

```bash
netjes build && netjes start
dotnet publish -c Release -o bin/publish && netjes start --dll bin/publish/MyShop.dll
```

ASP.NET Core listens on `http://localhost:5000` unless `ASPNETCORE_URLS` says otherwise.

## netjes generate

```text
netjes generate [--check] [-c <name>]
```

Writes `generated/netjes.ts`: zod schemas for what the loaders and actions return, typed server action references, typed routes and typed endpoint URLs. The app also rewrites it when it starts with `Netjes:Mode` set to `Development`, in any environment, a test host's `Testing` included (see `TypesFile` in [the options](options.md#files-and-mode)); commit it. It also writes the generated file of each page package whose mount has `.WriteTypes(path)` ([C# API](csharp-api.md#pagepackagebuilder)), and `--check` checks each of those as well, naming every file that is out of date.

| Option | What it does | Default |
|---|---|---|
| `--check` | Write nothing, and exit 1 when `generated/netjes.ts`, or a page package's file that a mount writes, is out of date. For CI. | off |
| `-c, --configuration <name>` | The build configuration to run the app in, such as `Release`: it is passed to `dotnet run -c`, so the command reuses an existing build of that configuration instead of making a Debug one. | `dotnet`'s own: Debug |

When `--check` finds the file out of date, the error shows where it differs: the first block of changed lines, as `- 12: old line` from the committed file and `+ 12: new line` from the generated one, with line numbers, up to 20 lines and then a count of the rest. When the file differs again further down, a last line says up to which line. A missing file is reported as missing.

Like `routes`, it runs the app once in command mode: the app starts as usual, so every `Map...` call and option applies, but it binds only a throwaway loopback port, starts no Node sidecar and needs no build; it writes its result and exits. Startup code that needs a database can skip that work with `if (app.GetNetjesCommand() is null)`. A `Map...` call that throws, such as a loader whose parameters minimal APIs cannot bind, stops the app before it writes anything: the app prints the exception's message, then its stack trace, and the command exits with the app's exit code, which is not 0. It exits 2 when `NetjesOptions.TypesFile` is null, and then writes no page package's file either.

## netjes routes

```text
netjes routes [--json] [-c <name>]
```

Prints the pages as the app maps them (pattern, file, loader, page action, props type, output caching, authorization), the other endpoints (the built-in ones such as `/_netjes/image`, your own minimal API endpoints and the [server actions](../guides/actions-and-forms.md) at `/_netjes/actions/<name>`), and the [route warnings](../guides/routing.md#route-warnings). Warnings do not change the exit code. When the app mounts a [page package](csharp-api.md#page-packages), the table gets a Package column, after File, which names the package of each page and of each endpoint mapped through its mount, and marks a page the app's file replaces with `(override)`; a Packages list follows the endpoints, with each package's npm and NuGet versions, its prefix and its overrides. Without a mount the table is as before.

| Option | What it does | Default |
|---|---|---|
| `--json` | Print the report as JSON. | off: a table |
| `-c, --configuration <name>` | The build configuration to run the app in, as for [`netjes generate`](#netjes-generate). | `dotnet`'s own: Debug |

The report is the only thing on stdout; the build and app output go to stderr, so `netjes routes --json | jq` works. Its shape:

```json
{
  "routes": [{ "pattern": "/blog/[slug]", "template": "/blog/{slug}", "file": "app/blog/[slug]/page.tsx", "package": null, "overrides": null,
               "layouts": ["app/layout.tsx"], "loader": true, "action": false, "props": "PostProps", "cached": true, "authorized": false },
             { "pattern": "/help/contact", "template": "/help/contact", "file": "app/help/contact/page.tsx", "package": "@netjes-examples/help-center",
               "overrides": "@netjes-examples/help-center/app/contact/page.tsx", "layouts": ["app/layout.tsx", "@netjes-examples/help-center/app/layout.tsx"],
               "loader": true, "action": true, "props": "ContactProps", "cached": false, "authorized": false }],
  "endpoints": [{ "method": "*", "route": "/healthz", "name": "Health checks", "package": null },
                { "method": "POST", "route": "/_netjes/actions/help.vote", "name": "Server action help.vote", "package": "@netjes-examples/help-center" }],
  "packages": [{ "name": "@netjes-examples/help-center", "version": "0.0.4", "nuget": "Netjes.Examples.HelpCenter", "nugetVersion": "0.0.4",
                 "prefix": "/help", "pattern": "/help", "overrides": ["/help/contact"] }],
  "warnings": [{ "kind": "overlap", "message": "…", "files": ["app/[id]/page.tsx", "app/[...rest]/page.tsx"] }]
}
```

`method` is the HTTP method an endpoint answers, or `"*"` for one that answers every method, as `MapHealthChecks` does.

A route's `package` is the npm name of the page package whose page it is, and `null` for the app's own. A page the app's file replaces with `.Override()` is still the package's, since it renders with the package's loader and page action: its `file` is the app's, and `overrides` the package's file it replaces (`null` for every other page). An endpoint's `package` is the package whose mount it is mapped through: a server action, or a minimal API endpoint such as one `MapPost` maps. The package's loaders and page actions serve its pages, so they show in `routes`, not here. The app's own endpoints below the mount's URL, and Netjes's, have `null`.

`packages` lists the mounted page packages in the order of their mounts, and is empty without one: `version` is the npm half's, `nuget` and `nugetVersion` the NuGet half's (`nuget` as the npm half's `netjes` field names it, or else the assembly's name), `prefix` the mount's prefix in folder syntax as `MapPagePackage` took it (`/(marketing)/help`), `pattern` its URL pattern without route groups (`/help`), and `overrides` the URL patterns where the app's file replaces one of the package's pages.

A warning's `kind` names one of the [route warnings](../guides/routing.md#route-warnings):

| `kind` | What it means |
|---|---|
| `query-binding` | A loader parameter reads the query string instead of a route value. A page package's loaders and layout loaders are not held to bind the parameters of the prefix it is mounted at (`tenant` under `/[tenant]/help`); the app's loaders under the mount are. |
| `overlap` | Two pages match the same URLs. A literal page next to a parameter one (`/blog/new` next to `/blog/[slug]`) counts only when both come from the app, or from one package: the app's `app/help/[section]/page.tsx` next to a package's `settings/page.tsx` at `/help/settings` is warned, both ways round. An app page that replaces a package's page counts as the package's. |
| `ambiguous-endpoint` | An endpoint ties with a page or a page action. |
| `form-input` | A form input refuses a post without a checkbox. |
| `package-shell` | A page package that draws its own shell (`PagePackage.DrawsItsOwnShell`) is mounted, and the app has a root layout of its own, which wraps every page, but no route group layout directly below it, such as `app/(site)/layout.tsx`. The fix is to keep the root layout to what every page needs and move the app's header and footer into such a group. |
| `package-unmounted` | In production, the client build holds a page package, listed in `netjes({ packages })`, that the app does not mount, so its pages ship and no URL serves them. Development and the commands read `node_modules` and no build, so they do not report it. |
| `package-nonce` | A page package whose pages stream (`PagePackage.RequiresNonce`) is mounted, and `NetjesOptions.ContentSecurityPolicy` is a policy without `{nonce}` that refuses inline scripts, as a hash-based policy does: its `script-src-elem`, else `script-src`, else `default-src` allows none, so it blocks what streams. No warning without a policy, or under one that allows inline scripts or restricts no scripts. |

`files` lists the page and layout files the warning is about: for `package-shell` the app's root layout. It is empty for a server action's form input, `package-unmounted` and `package-nonce`.

## netjes export

```text
netjes export [dir] [--no-build]
```

Builds the app (as `netjes build` does), then runs it once in Production and writes every page as static HTML into `dir`, with `404.html`, the client assets, and a file for each endpoint marked `.IncludeInExport()`, such as `sitemap.xml` and `robots.txt` from `MapSitemap` and `MapRobotsTxt`. [Static export](../guides/static-export.md) has the rules: which pages and endpoints can be exported, `.StaticParams(...)` for dynamic pages, and where the output may go.

The export logs a warning, in the category `Netjes.Export.QueryString`, for each page loader of a page it writes, each layout loader above one, and each endpoint marked `.IncludeInExport()` that reads the query string, which the export never sends. The file is still written and the exit code does not change. A loader or an endpoint that requires a query value still fails the export, and its warning says so ([loaders that read the query string](../guides/static-export.md#loaders-that-read-the-query-string)). It also logs a warning, in `Netjes.Export.StaticExportService`, when `MapSitemap` or `MapRobotsTxt` has a loopback `siteUrl` ([sitemap and robots.txt](../guides/static-export.md#sitemap-and-robotstxt)).

| Argument or option | What it does | Default |
|---|---|---|
| `[dir]` | The folder to write the site to, inside the app. A relative path is resolved against the folder `netjes` runs in, or `--cwd`. | `out` |
| `--no-build` | Export the build already in `dist/`. | off: build first |

Before it builds, netjes checks that `dir` is inside the folder it runs in. A folder outside it, such as `..`, `../site` or a path elsewhere on the disk, or that folder itself, ends the command with one line on stderr and exit code 1, and nothing is built:

```console
$ netjes export ../site
netjes export: the output folder /home/me/site must be inside the app (/home/me/my-shop), such as 'out'; nothing was built
```

On macOS and Windows that check ignores letter case, as .NET does. On macOS and Linux, netjes takes the folder it runs in by its real path, with any symlink resolved, since that is the folder the app finds itself in, and resolves a relative `dir` against it. After the build, the app checks the folder again, with the rest of the rules, against `Netjes:Root`. With `--no-build`, netjes still resolves a relative `dir` that way, but does not check the folder, and the app alone decides: an app whose `Netjes:Root` is above the project folder can export to a folder inside it, such as `../site`, and a folder the app refuses costs a compile and a start before the export stops.

## netjes info

```text
netjes info
```

Checks the tools and the project, one line each: `✓` for what is in order, `!` for a warning, `✗` for a problem. Every `!` and `✗` line is followed by an indented line that says how to fix it. It exits 1 when there is a `✗`, and 0 otherwise. When the app depends on [page packages](csharp-api.md#page-packages), npm packages whose `package.json` has a `netjes` field, a line after the Vite config names them with their versions (`✓ page packages: @acme/help-center 1.2.0`), and a line follows for each problem with one; without them there is no such line.

```text
netjes 0.0.5 in /home/me/my-shop

✓ Node.js 24.15.0
✓ .NET SDK 10.0.403 (MyShop.csproj targets net10.0)

✓ npm packages: netjes 0.0.5, vite 8.3.5, react 19.3.1, react-dom 19.3.1
✓ MyShop.csproj references Netjes 0.0.5, the version of the npm package
✓ vite.config.ts uses netjes()
✓ package.json has a build script (dotnet publish runs it)
✓ app/ has 2 pages
! generated/netjes.ts is older than Features/Home/HomePage.cs
  Run `netjes generate` if the C# types changed; `netjes generate --check` tells for sure
```

| Check | Fails (`✗`) when | Warns (`!`) when |
|---|---|---|
| Node.js | outside `^22.22.2 \|\| ^24.15.0 \|\| >=26.0.0`: older than 22.22.2, or a 24 older than 24.15.0. A prerelease is placed by its version, as npm checks `engines`: `24.16.0-rc.1` passes, and `26.0.0-rc.1`, which comes before 26.0.0, does not | an odd release line (23, 25), which falls between the supported ones |
| .NET SDK | `dotnet` is missing, `dotnet --version` fails (often a `global.json` that asks for an SDK that is not installed), or the SDK is older than the app's `TargetFramework` (and 10.0): any .NET 10 SDK builds an app that targets `net10.0` | |
| npm packages | `netjes`, `vite`, `react` or `react-dom` is not installed, or a version is outside the installed netjes's peer range, read as npm reads ranges: `^0.0.4` holds 0.0.4 alone, and a prerelease is in a range only when the range names a prerelease of that version | the netjes running `info` is another version than the app's (run `npx netjes info`) |
| Netjes reference | the `.csproj` references an exact Netjes version (`x.y.z` or `[x.y.z]`) other than the npm package's, or a checkout that is not there. A range, a floating version or an MSBuild property such as `$(NetjesVersion)` is shown, not compared. | the `.csproj` references no Netjes package (fine when `Directory.Packages.props` does) |
| Vite config | there is no `vite.config.*`, or it does not use `netjes()` | |
| `package.json` | it is missing, is not valid JSON, or has no `build` script | |
| `app/` | it is missing; or `pages/` still has pages router files (named with their `app/` files) or API routes in `pages/api/` | it has no `page.tsx` |
| Page packages | a page package the app depends on has no `peerDependencies.netjes`, or one that leaves out the installed netjes (`@acme/help-center 1.2.0 supports Netjes ^0.0.4; this app runs Netjes 0.0.5`), read strictly as npm reads ranges; or the `.csproj` references the NuGet package its `netjes` field names at another exact version than the npm package's. A range, a floating version or an MSBuild property is not compared, as for Netjes | it is not in `netjes({ packages })` in the Vite config, so no build holds its pages |
| `generated/netjes.ts` | it is missing | a `.cs` file in the app is newer, the root `tests/` folder left out (a hint only: `netjes generate --check` is exact) |

## netjes agents

```text
netjes agents [dir] [--name <Name>] [--force]
```

Writes what `netjes new` gives coding agents into an existing app: `AGENTS.md` (how this app is built and tested, with links to the Netjes docs and `llms.txt`), a `CLAUDE.md` that imports it, and the Netjes skill in `.claude/skills/netjes/`. `AGENTS.md` lists the C# test command only when `tests/<Name>.Tests/<Name>.Tests.csproj` exists, with `<Name>` the name it gives the app, and `npm run test:e2e` only when `playwright.config.ts`, an `e2e/` folder and a `test:e2e` script exist. It looks when it writes `AGENTS.md`: after adding a suite, run `npx netjes agents --force`, and keep your own additions with `git diff`. It prints each file as `wrote` or `kept`: a file that exists is kept unless `--force` is given. When it keeps a `CLAUDE.md` that does not import `AGENTS.md`, it says to add the `@AGENTS.md` line. When the folder has no `.csproj` (or more than one) and `--name` is not given, it warns on stderr that the app is named after the folder, and still writes the files. After upgrading Netjes, `rm -r .claude/skills/netjes && npx netjes agents` refreshes the skill and keeps the rest. The [coding agents guide](../guides/coding-agents.md) has more.

| Argument or option | What it does | Default |
|---|---|---|
| `[dir]` | The app folder. | the current folder |
| `--name <Name>` | The app's name in `AGENTS.md`, and the `<Name>` of the test project it looks for. | the name of its `.csproj`, else the folder name |
| `--force` | Replace the files that exist. | off: keep them |

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success. |
| 1 | A usage error; a check that failed before anything ran (no `.csproj`, packages not installed, the port is in use, a name or folder that `netjes new` refuses, an output folder outside the app, which `netjes export` refuses before it builds); or a failed check (`netjes info` found a `✗`, `netjes generate --check` found the types out of date). |
| 127 | `dotnet` or `npm` is not installed, or not on `PATH`. netjes says what to install. |
| 130 | Ctrl+C at the `netjes new` prompt. |
| other | The exit code of the process netjes ran (`dotnet`, `npm` or `vite`), passed on unchanged; 128 + n when signal n ended it (130 for SIGINT, 143 for SIGTERM). |

## Output

- Results go to stdout: help, the version, the route table or its JSON, the `info` report, what `new` created. Errors and hints go to stderr.
- A reader that stops early, as in `netjes routes | head`, is not an error: netjes drops the rest of its output and exits as it would have.
- `dotnet`, `npm` and `vite` write to the terminal directly, with their own formatting. Under `routes`, the app's stdout goes to stderr, so that stdout holds only the report.
- In command mode (`generate`, `routes`, `export`) the host's own lifetime messages ("Now listening on" a throwaway port, "Press Ctrl+C to shut down") are left out; the app's other logs are not.
- Colour only where it helps: the marks of `netjes info` and the label of an error, when the stream is a terminal. See `NO_COLOR` and `FORCE_COLOR` below.
- netjes asks a question in one case only: `netjes new` without a folder, in a terminal. Everything else takes its input from arguments, so it runs the same in scripts and CI.

## Environment variables

| Variable | Effect |
|---|---|
| `NO_COLOR` | Any non-empty value turns colour off ([no-color.org](https://no-color.org)). It wins over `FORCE_COLOR`. |
| `FORCE_COLOR` | Colour even when the output is not a terminal; `0` or `false` turns it off. |
| `TERM=dumb` | No colour. |
| `ASPNETCORE_URLS` | Where the app listens. `netjes dev` sets `http://localhost:5080` unless it is set; `start` leaves it to ASP.NET Core; command mode uses `http://127.0.0.1:0`. |
| `ASPNETCORE_ENVIRONMENT` | `dev`, `generate`, `routes` and the type step of `build` run in `Development`, `start` and `export` in `Production`, unless it is set. |
| `Logging__LogLevel__Microsoft.Hosting.Lifetime` | In command mode netjes sets it to `Warning`, unless it is set. |
| `NETJES_COMMAND`, `NETJES_OUTPUT`, `NETJES_CHECK` | Set by netjes to put the app in command mode. netjes removes inherited ones (in any letter case) from every process it starts, so a leftover one cannot turn `netjes start` into an export. The app reads them only from its process environment. |
| `NETJES_VITE_HOST`, `NETJES_VITE_ORIGIN` | Passed on to the app's sidecar: the Vite dev server's host (localhost unless set; `0.0.0.0` exposes it, see [the dev server](vite-plugin.md#the-dev-server)) and origin. `netjes dev` checks the Vite port on that host. |
| `Netjes__*` | ASP.NET Core configuration for `NetjesOptions`, passed on, such as `Netjes__ViteDevPort=5174`. |

## In CI

```bash
npm ci
npx netjes generate --check                # the committed types match the C# code
npm run typecheck
npm test
dotnet test tests/MyApp.Tests -c Release   # name the project: a plain dotnet test at the app's root runs no tests
dotnet publish -c Release -o bin/publish   # runs npm run build, and ships dist/ with the app
```

[Testing](../guides/testing.md#in-ci) adds the Playwright suite to these steps.

To build the client in a step of its own (`npx netjes build`), pass `-p:NetjesSkipClientBuild=true` to `dotnet publish`, as the template's `Dockerfile` does, so that it is not built twice.

`netjes info` makes a quick first step in a CI job, too: it fails, with a reason, on a missing or old SDK or Node.js and on packages that do not match.
