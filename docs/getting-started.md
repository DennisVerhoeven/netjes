# Getting started

This tutorial takes you from an empty folder to a Netjes app running in a container. You build a notes app: a page fed by a C# loader, a page per note, a server action with validation, a component test, a production build and a Docker image. It assumes you know React and C#.

## Before you start

You need:

- The .NET 10 SDK or newer. `dotnet --version` shows 10 or higher.
- Node.js 22.22.2 or a later 22, 24.15.0 or a later 24, or 26 and newer. `node --version` shows it. The `engines` range is `^22.22.2 || ^24.15.0 || >=26.0.0`, because the app's tools, Vitest and jsdom among them, need these releases. Node.js 23 and 25 are not supported.
- Docker, for the last step only.

CI runs the .NET and JavaScript tests on Linux, macOS and Windows. The tests that need Docker run on Linux only. The end-to-end suites and the package check run on Linux.

## Create the app

```bash
npx netjes new my-app --package-manager npm
```

`netjes new` copies the app template into `my-app`, runs `npm install` in it and prints where things are:

```text
Created MyApp in my-app (using the Netjes 0.0.10 packages)

  app/                 the pages: page.tsx is /, about/page.tsx is /about, layout.tsx wraps them
  components/          React components, each with a Vitest test
  Features/            the C# side, one folder per feature: loaders and server actions
  Program.cs           the ASP.NET Core app (MyApp.csproj)
  generated/netjes.ts  types and zod schemas from C#, rewritten by netjes generate; never edit it
  tests/MyApp.Tests/   C# tests of loaders and actions, run by dotnet test tests/MyApp.Tests
  e2e/                 Playwright tests against a development and a production server, run by npm run test:e2e
  Dockerfile           and the docker-compose files: Docker for development and production

Next:
  cd my-app
  npm run dev    then open http://localhost:5080
```

The folder name sets the .NET project name and root namespace: `my-app` becomes `MyApp`. `--name Shop` sets another. The app references the `Netjes` NuGet package and the `netjes` npm package at the exact version that created it, because the two halves speak one protocol. [The netjes command](reference/cli.md#netjes-new) lists the options.

For pnpm, run `pnpm dlx netjes new my-app`, then `cd my-app` and `pnpm dev`. For a standalone pnpm app, add `--compose` when scaffolding to get the Compose files, then run `docker compose up`. See [pnpm images](guides/deployment.md#pnpm-images) for Docker.

## What is in it

```text
my-app/
  app/
    layout.tsx               the root layout: a skip link, the header, the navigation and the title template
    page.tsx                 /, with props from a C# loader
    about/page.tsx           /about, a page without a loader
    not-found.tsx            unknown URLs, and Page.NotFound() from a loader
    error.tsx                errors below the root layout
    document.test.ts         a test of the home page's whole document, rendered with renderDocument
    icon.svg                 the app's icon, served at /icon.svg and linked from every page: the Netjes mark until you put your own there
  components/                Greeting.tsx and HelloForm.tsx, each with a *.test.tsx next to it
  Features/Home/HomePage.cs  the home page's loader and the home.greet server action
  Program.cs                 services and the request pipeline
  SiteProps.cs               the shared props every page and layout gets
  generated/netjes.ts        zod schemas, typed actions, routes and endpoint URLs, generated from the C# types
  styles/global.css          Tailwind CSS, imported by app/layout.tsx
  tests/MyApp.Tests/         the C# tests: AppFactory.cs runs the app in memory, HomePageTests.cs tests the home page
  e2e/home.spec.ts           Playwright tests of the home page, with and without JavaScript; playwright.config.ts runs them
  MyApp.csproj, package.json, vite.config.ts
  tsconfig.json, tsconfig.app.json, tsconfig.node.json   the type check: the app's code, and the files that run in Node
  appsettings.json, appsettings.Development.json
  Properties/launchSettings.json   the launch profile for dotnet run and IDEs
  Dockerfile, docker-compose.yml, docker-compose.override.yml, docker-compose.prod.yml
  AGENTS.md, CLAUDE.md, .claude/skills/netjes/   guides for coding agents
```

`Program.cs` is short. Every request goes through ASP.NET Core:

```csharp
using MyApp;
using MyApp.Features.Home;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddNetjes(options =>
    // Available in every page and layout through useSharedProps(sharedProps); typed in generated/netjes.ts.
    options.UseSharedProps(_ => ValueTask.FromResult(new SiteProps("My App"))));
builder.Services.AddHealthChecks().AddNetjes();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseNetjes();
app.UseAntiforgery(); // after authentication, if you add it

app.MapHealthChecks("/healthz");
app.MapHomePage();
app.MapPages(); // every other page file, plus the 404 fallback

app.Run();
```

`UseNetjes()` serves static files, routes requests to pages and renders errors. Each feature maps its own loaders and actions, as `MapHomePage()` does. `MapPages()` comes last. It maps every page file that has no loader, and the not-found page for everything else.

## Run the dev server

```bash
cd my-app
npm run dev
```

`npm run dev` runs `netjes dev`, which starts `dotnet watch` in the Development environment. The app starts a Node process that runs the Vite dev server and renders pages through it. Open http://localhost:5080.

Two edits to try:

- In `components/Greeting.tsx`, change the button's text. Vite's hot module replacement updates the browser in place and keeps the click count. `components/Greeting.test.tsx` finds the button by its text, so change it there too, or `npm test` fails.
- In `Features/Home/HomePage.cs`, change `"Hello from C#"`. `dotnet watch` applies the change to the running app. Reload the page to see it. `tests/MyApp.Tests/HomePageTests.cs` and `e2e/home.spec.ts` check that message, so change it there too, or those tests fail.

Hot reload applies changes inside methods. Code that runs once at startup, such as `Program.cs` and the `Map...` calls, needs a restart. Press Ctrl+R in the terminal that runs `npm run dev`. Ctrl+C stops it.

To use another port, set `ASPNETCORE_URLS=http://localhost:3000 npm run dev`. The Vite dev server uses port 5173. If another app's Vite dev server holds it, `npm run dev` says so. Move it with `Netjes__ViteDevPort=5174 npm run dev`.

When the Vite dev server cannot start, the app logs the reason in one entry and stops, and `dotnet watch` waits. An error in `vite.config.ts` comes with Vite's code frame. A missing package it imports comes with the advice to run `npm install`. Fix the problem, then press Ctrl+R.

In Development, `appsettings.Development.json` limits `AllowedHosts` to `localhost`, `127.0.0.1` and `[::1]`. A request for any other host name gets a 400. This stops a hostile web page from pointing its own domain at your machine and reading the dev app (DNS rebinding). To reach the dev server by another name, add that name there.

### Debugging

To step through the C# code, start the app from your IDE (Visual Studio, Rider). It runs the launch profile in `Properties/launchSettings.json`, as `dotnet run` does. The app starts in Development on http://localhost:5080 with its Node process and the Vite dev server, without `dotnet watch`. Stop `npm run dev` first, because both use the same ports.

To keep `npm run dev` running, attach the debugger to the app's own process. `dotnet watch` starts the app as the executable named after the project: `MyApp`, or `MyApp.exe` on Windows. That process runs your C# code. The `dotnet` processes above it belong to `dotnet watch`, and the `node` process below it renders the pages.

While a debugger is attached:

- .NET applies no hot reload updates to that process. C# edits reach it only after a restart with Ctrl+R.
- Edits to the pages still update the browser.
- Each restart starts a new process, so attach again. A restart is Ctrl+R or an edit that hot reload cannot apply.

The browser's developer tools debug the pages' code, which also runs in the browser.

## Add a page

A page is a React component in `app/`. The file names follow the Next.js App Router: `app/notes/page.tsx` is `/notes`. Create it:

```tsx
// app/notes/page.tsx
import type { Metadata } from 'netjes';

export const metadata: Metadata = { title: 'Notes' };

export default function Notes() {
  return (
    <section className="space-y-6">
      <h1 className="text-3xl font-bold tracking-tight">Notes</h1>
      <p className="text-slate-600">Nothing here yet.</p>
    </section>
  );
}
```

Open http://localhost:5080/notes. ASP.NET Core routes a new page file at once. The tab title is "Notes · My App", from the title template in `app/layout.tsx`. A page without a C# loader renders with empty props.

Links between pages are typed: `<Link href>` accepts the URLs of the app's pages, listed in `generated/netjes.ts`. The dev server rewrites that file when it starts. While it runs, update the file yourself after adding a page:

```bash
npx netjes generate
```

Then add the page to the navigation in `app/layout.tsx`, next to the other two links:

```tsx
<Link href="/notes" className={navLink}>
  Notes
</Link>
```

`<Link>` navigates in the browser. It fetches the next page's props from the server as JSON, swaps the page in and keeps the layout mounted. [Routing](guides/routing.md) covers the other file conventions: layouts, loading and error boundaries, route groups, catch-all segments, parallel and intercepting routes.

## Load data in C#

A C# loader supplies the page's data. This app keeps the notes in memory. Create `Features/Notes/NoteStore.cs`:

```csharp
namespace MyApp.Features.Notes;

public sealed record Note(int Id, string Text, DateTimeOffset CreatedAt);

/// <summary>Notes kept in memory, until the app stops. A real app would use a database here.</summary>
public sealed class NoteStore(TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly List<Note> _notes = [];

    public IReadOnlyList<Note> All()
    {
        lock (_lock)
        {
            return [.. _notes.OrderByDescending(note => note.Id)];
        }
    }

    public Note? Find(int id)
    {
        lock (_lock)
        {
            return _notes.Find(note => note.Id == id);
        }
    }

    public Note Add(string text)
    {
        lock (_lock)
        {
            var note = new Note(_notes.Count + 1, text, time.GetUtcNow());
            _notes.Add(note);
            return note;
        }
    }
}
```

Then the loader, in `Features/Notes/NotesPages.cs`:

```csharp
namespace MyApp.Features.Notes;

public static class NotesPages
{
    public sealed record NotesProps(IReadOnlyList<Note> Notes);

    public static void MapNotesPages(this IEndpointRouteBuilder app)
    {
        app.MapPageLoader("/notes", (NoteStore notes) => Page.Props(new NotesProps(notes.All())));
    }
}
```

`MapPageLoader` maps the page at `/notes` with this delegate as its loader. The delegate is a minimal API handler. Its parameters bind from route values, the query string and services, and it takes `.RequireAuthorization()` and any other endpoint convention. `Page.Props(...)` returns a `PageResult<NotesProps>`, which names the props type for the generated schema.

Register the store and map the feature in `Program.cs`:

```csharp
using MyApp;
using MyApp.Features.Home;
using MyApp.Features.Notes;

// ...
builder.Services.AddHealthChecks().AddNetjes();
builder.Services.AddSingleton<NoteStore>();

// ...
app.MapHomePage();
app.MapNotesPages();
app.MapPages(); // every other page file, plus the 404 fallback
```

That is startup code, so press Ctrl+R to restart. On start, the app rewrites `generated/netjes.ts` with schemas for the new records:

```ts
export const Note = z.object({
  id: z.number().int(),
  text: z.string(),
  createdAt: z.iso.datetime({ offset: true, local: true }),
});
export type Note = z.infer<typeof Note>;
export const NotesProps = z.object({
  notes: z.array(Note),
});
export type NotesProps = z.infer<typeof NotesProps>;

export const pages = {
  "/": HomeProps,
  "/about": z.object({}),
  "/notes": NotesProps,
} as const;
```

The schemas follow the JSON the app sends: camelCase names, `DateTimeOffset` as an ISO date string, and nullability as declared. Now make the page read its props:

```tsx
// app/notes/page.tsx
import { Link, type Metadata, definePage } from 'netjes';
import { pages, route } from '../../generated/netjes.ts';

export const metadata: Metadata = { title: 'Notes' };

export default definePage(pages['/notes'], function Notes({ notes }) {
  return (
    <section className="space-y-6">
      <h1 className="text-3xl font-bold tracking-tight">Notes</h1>
      {notes.length === 0 ? (
        <p className="text-slate-600">Nothing here yet.</p>
      ) : (
        <ul className="space-y-2">
          {notes.map((note) => (
            <li key={note.id}>
              <Link href={route('/notes/[id]', { id: String(note.id) })} className="underline">
                {note.text}
              </Link>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
});
```

`definePage` parses the props with the schema before the component sees them, and types them: `notes` is a `Note[]`. The `route('/notes/[id]', ...)` call belongs to the next step. It is a type error until that page exists.

Hot reload applies a change to a C# type that reaches the browser, but `generated/netjes.ts` stays as it was until the next start. Run `npx netjes generate` or restart. [Data loading](guides/data-loading.md) covers layout loaders, shared props, public configuration and seeding TanStack Query from a loader.

## A page per note

A dynamic segment takes square brackets. Add a loader for `/notes/[id]` to `MapNotesPages`, and a props record next to `NotesProps`:

```csharp
public sealed record NoteProps(Note Note);

// in MapNotesPages:
app.MapPageLoader("/notes/[id]", (int id, NoteStore notes) =>
    notes.Find(id) is { } note
        ? Page.Props(new NoteProps(note)).WithMetadata(new PageMetadata { Title = $"Note {note.Id}" })
        : Page.NotFound());
```

The `id` parameter binds the `[id]` route value by name, as in any minimal API. `Page.NotFound()` renders `app/not-found.tsx` with status 404. `.WithMetadata(...)` sets the page's title from C#, and the layout's template completes it. A value that is not a number, such as `/notes/abc`, does not bind. It gets a 400 and the error page.

Create `app/notes/[id]/page.tsx`:

```tsx
import { Link, definePage } from 'netjes';
import { pages, route } from '../../../generated/netjes.ts';

export default definePage(pages['/notes/[id]'], function NotePage({ note }) {
  return (
    <article className="space-y-4">
      <Link href={route('/notes')} className="underline">
        All notes
      </Link>
      <p className="text-xl">{note.text}</p>
      <p className="text-slate-500">
        Written <time dateTime={note.createdAt}>{note.createdAt}</time>
      </p>
    </article>
  );
});
```

Restart with Ctrl+R, since `MapNotesPages` runs at startup. `route('/notes/[id]', { id })` builds the URL with the value encoded. A missing or misspelt parameter is a type error.

## A server action with validation

A server action adds the notes. It is a C# endpoint that React calls like a function and that a plain form posts to when JavaScript is off. Add the input record and the action to `NotesPages.cs`:

```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;

namespace MyApp.Features.Notes;

public static class NotesPages
{
    public sealed record NotesProps(IReadOnlyList<Note> Notes);

    public sealed record NoteProps(Note Note);

    public sealed record NewNote
    {
        [Required(ErrorMessage = "Write something first."), StringLength(200, ErrorMessage = "Keep it under 200 characters.")]
        public string? Text { get; init; }
    }

    public static void MapNotesPages(this IEndpointRouteBuilder app)
    {
        app.MapPageLoader("/notes", (NoteStore notes) => Page.Props(new NotesProps(notes.All())));

        app.MapPageLoader("/notes/[id]", (int id, NoteStore notes) =>
            notes.Find(id) is { } note
                ? Page.Props(new NoteProps(note)).WithMetadata(new PageMetadata { Title = $"Note {note.Id}" })
                : Page.NotFound());

        // Called from components/NewNoteForm.tsx as serverActions['notes.add'].
        app.MapAction("notes.add", ([FromForm] NewNote input, NoteStore notes) =>
        {
            notes.Add(input.Text!.Trim());
            return ServerAction.Ok().Refresh();
        });
    }
}
```

`MapAction("notes.add", ...)` maps `POST /_netjes/actions/notes.add`. It requires an antiforgery token, which `<Form>` adds, and a request from the app's own origin.

Before the delegate runs, Netjes checks the DataAnnotations on its input. When they fail, the action answers 422 with the errors per field and the delegate never runs.

The input has `init` properties, not constructor parameters. A field the post leaves out, such as an unchecked checkbox, then keeps its default instead of making form binding refuse the post ([Validation](guides/actions-and-forms.md#validation)).

`.Refresh()` tells the browser to load the page on screen again, so the new note shows up.

The form, in `components/NewNoteForm.tsx`:

```tsx
import { Form, useAction } from 'netjes';
import { serverActions } from '../generated/netjes.ts';

export function NewNoteForm() {
  const [state, formAction, pending] = useAction(serverActions['notes.add']);
  const error = state?.ok === false ? state.errors.text?.[0] : undefined;
  return (
    <Form action={formAction} className="space-y-2">
      <label className="block space-y-1">
        <span className="font-medium">New note</span>
        <input
          name="text"
          defaultValue={state?.ok === false ? String(state.values?.text ?? '') : ''}
          aria-invalid={error ? true : undefined}
          aria-describedby={error ? 'text-error' : undefined}
          className="block w-full rounded-lg border border-slate-300 px-3 py-2 aria-invalid:border-red-600"
        />
      </label>
      {error && (
        <p id="text-error" className="text-sm text-red-700">
          {error}
        </p>
      )}
      <button type="submit" disabled={pending} className="rounded-full bg-slate-900 px-4 py-2 font-medium text-white">
        {pending ? 'Saving…' : 'Add note'}
      </button>
    </Form>
  );
}
```

Put `<NewNoteForm />` on the notes page, under the heading, with `import { NewNoteForm } from '../../components/NewNoteForm.tsx';`. Restart (the action is mapped at startup), and the generated file gains a typed reference:

```ts
export const serverActions = {
  "home.greet": serverAction<FormData, Greeting>("home.greet", { result: Greeting }),
  "notes.add": serverAction<FormData, void>("notes.add"),
} as const;
```

`useAction` wraps React's `useActionState`. `state` is `null` before the first post, `{ ok: true, result }` after a success, and `{ ok: false, errors, values }` after a failure. React resets a form after its action runs, so `values` hands back what was typed, for the `defaultValue`. The error keys are the JSON names of the input's properties, here `text`.

Now turn JavaScript off in your browser's developer tools and add a note again. `<Form>` renders a real `<form method="post">` with the antiforgery token in a hidden field. A valid post redirects back to `/notes` with status 303. An invalid one renders the page again in the same request, with status 422, the error under the field and the text still in it. [Actions and forms](guides/actions-and-forms.md) has the rest: JSON actions, page actions, redirects, revalidation, uploads, and what a failed post hands back.

## Test it

The template sets up Vitest with jsdom and Testing Library. `netjes/testing` renders components inside a fake app: a router that records navigations, and server actions answered by your test. Create `components/NewNoteForm.test.tsx`:

```tsx
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createTestApp } from 'netjes/testing';
import { expect, it } from 'vitest';
import { NewNoteForm } from './NewNoteForm.tsx';

it('shows the error from C# next to the field, and keeps what was typed', async () => {
  const app = createTestApp({
    actions: {
      'notes.add': () => ({ ok: false, status: 422, errors: { text: ['Keep it under 200 characters.'] } }),
    },
  });
  render(<NewNoteForm />, { wrapper: app.Wrapper });

  await userEvent.type(screen.getByLabelText('New note'), 'Far too long');
  await userEvent.click(screen.getByRole('button', { name: 'Add note' }));

  expect(await screen.findByText('Keep it under 200 characters.')).toBeDefined();
  expect(screen.getByLabelText<HTMLInputElement>('New note').value).toBe('Far too long');
});
```

Run the checks the template's `AGENTS.md` lists before you finish a change:

```bash
npm test                         # Vitest
npm run typecheck                # strict TypeScript, against the generated types
dotnet build                     # C#, with warnings as errors
dotnet test tests/MyApp.Tests    # the C# tests, in memory: no Node and no client build
npx netjes generate --check      # fails when generated/netjes.ts is out of date
npm run routes                   # the route table, and warnings about likely mistakes
```

For a change to a page or a form, also run `npm run test:e2e`, which runs the Playwright tests in `e2e/` against a development and a production server. Install the browser once first, with `npx playwright install chromium`.

Run `netjes generate --check` in CI. It runs the app once, without serving requests or starting Node, and fails when the committed file no longer matches the C# types. [Testing](guides/testing.md) covers page tests, C# tests of loaders and actions against the real app, and Playwright.

## Build and run in production

```bash
npx netjes build     # generated/netjes.ts, then dist/client and dist/server
npx netjes start     # the app in Production, on http://localhost:5000
```

`netjes build` regenerates the types and runs `vite build` and `vite build --ssr`. `dist/client/` holds the browser bundles. `dist/server/` holds the server bundle and the script of the Node process that renders it.

`netjes start` runs `dotnet run -c Release` in the Production environment. The app starts its Node process with the built bundle, and there is no Vite dev server. The notes are in memory, so a restart clears them.

Publish the app to deploy it:

```bash
dotnet publish -c Release -o bin/publish
(cd bin/publish && dotnet MyApp.dll)
```

Publishing into `bin/`, `obj/` or a `publish/` folder in the project is safe. The build leaves them out of the app's content.

`dotnet publish` runs `npm run build` and copies `dist/` into the output, through build targets the `Netjes` package adds. It does not regenerate `generated/netjes.ts`, which is why CI runs `netjes generate --check`. The machine that runs the app needs Node.js as well as the ASP.NET Core runtime.

Outside Development the template sends HSTS on https responses. It redirects http to https once the app knows its https port (`ASPNETCORE_HTTPS_PORT`). Until then it logs that it cannot determine the port. Behind a proxy that terminates TLS, add `UseForwardedHeaders()` before `UseNetjes()` and trust only that proxy.

## Run it in Docker

An npm app, and a standalone pnpm app created with `--compose`, has a `Dockerfile` with a development and a production target, plus three Compose files:

```bash
docker compose up                                                     # development: dotnet watch and Vite, http://localhost:8080
docker compose -f docker-compose.yml -f docker-compose.prod.yml up -d # production, on port 8080
```

Both publish the app on host port 8080. To change it, set `APP_PORT` in the shell or in a `.env` file next to the Compose files: `APP_PORT=8090 docker compose up`.

Development:

- Bind-mounts the source, so edits reload as they do outside Docker.
- Binds the app's port (`APP_PORT`, 8080 unless set) and Vite's (`VITE_PORT`, 5173 unless set) to localhost only.
- Keeps the Data Protection keys on a volume.

The production image:

- Builds the client in one stage and publishes the app in another.
- Runs on the ASP.NET Core runtime image with a Node binary next to it, as a non-root user.
- Starts the app under tini, a small init. tini passes the signal of `docker stop` on to the app and makes a crash end the container. See [deployment](guides/deployment.md#a-crash-in-a-container).

In production, Compose also:

- Makes the filesystem read-only and drops capabilities.
- Limits CPU and memory, and restarts the container.
- Checks `/healthz`.
- Keeps ASP.NET Core's Data Protection keys, which sign antiforgery tokens, in a named volume.

ASP.NET Core logs a warning that those keys are not encrypted at rest. To encrypt them, configure one of its `ProtectKeysWith...` options.

The image restores `Netjes` from NuGet and fetches `netjes` from the npm registry. Keep the lockfile your package manager wrote: `package-lock.json` for npm, `pnpm-lock.yaml` for pnpm. [Deployment](guides/deployment.md) covers configuration, health checks, telemetry, proxies and running several instances.

## Add Netjes to an existing app

Add Netjes to an existing ASP.NET Core project in these steps:

1. Reference the NuGet package: `dotnet add package Netjes --version 0.0.10`. The package adds build targets that:

   - add `using Netjes` when `ImplicitUsings` is on;
   - keep `node_modules`, `dist` and Playwright's output folders out of the build;
   - keep `package.json`, `package-lock.json` and the `tsconfig*.json` files next to the project file out of the build output and the publish folder;
   - make `dotnet publish` run `npm run build` and ship `dist/`.

   If a file also imports another namespace with a type named like one in `Netjes` (`Href`, `Page`, `TrailingSlash`), the compiler reports error CS0104, an ambiguous reference. Qualify the name or alias one of the two: `using CmsHref = MyCms.Href;`.
2. Next to the project file, add a `package.json` with `"type": "module"` and these scripts:

   ```json
   {
     "type": "module",
     "scripts": {
       "dev": "netjes dev",
       "build": "vite build && vite build --ssr",
       "test": "vitest run",
       "typecheck": "tsc -p tsconfig.app.json --noEmit && tsc -p tsconfig.node.json --noEmit",
       "generate": "netjes generate",
       "routes": "netjes routes"
     }
   }
   ```

   Install `netjes` at the same version as the NuGet package. The versions below match the [0.0.10 template](https://github.com/DennisVerhoeven/netjes/blob/v0.0.10/packages/netjes/template/package.json); keep a lockfile to make installs reproducible. The Playwright suite's package is installed with the suite, as [the suite of a new app](guides/testing.md#the-suite-of-a-new-app) says.

   ```bash
   npm install netjes@0.0.10 'react@^19.3.1' 'react-dom@^19.3.1' 'zod@^4.6.7' '@tanstack/react-query@^5.105.0'
   npm install -D 'vite@^8.3.7' 'typescript@^7.0.2' '@types/node@^22.20.5' '@types/react@^19.3.0' '@types/react-dom@^19.3.0' 'tailwindcss@^4.3.3' '@tailwindcss/vite@^4.3.3' \
     'vitest@^5.0.5' 'jsdom@^30.1.3' '@testing-library/react@^16.3.3' '@testing-library/dom@^10.4.2' '@testing-library/user-event@^14.6.8'
   ```
3. Add a `vite.config.ts`:

   ```ts
   import netjes from 'netjes/vite';
   import { defineConfig } from 'vite';

   export default defineConfig({ plugins: [netjes()] });
   ```
4. Add a `tsconfig.json`, the one `netjes new` writes, and the two configs it points to:

   ```json
   {
     "files": [],
     "references": [{ "path": "./tsconfig.app.json" }, { "path": "./tsconfig.node.json" }]
   }
   ```

   `tsconfig.app.json` type-checks every `.ts` and `.tsx` file in the project without Node's types, so a component that reads `process` fails the check. It excludes the Node-side files and the folders of installed packages and build output. Add any other folder whose TypeScript is not the app's browser code, such as a project with a tsconfig of its own, to its `exclude`. Add Node-side TypeScript outside `scripts/` to the `include` of `tsconfig.node.json`.

   ```json
   {
     "compilerOptions": {
       "target": "ES2022",
       "module": "ESNext",
       "moduleResolution": "bundler",
       "lib": ["ES2023", "DOM", "DOM.Iterable"],
       "types": ["vite/client"],
       "jsx": "react-jsx",
       "strict": true,
       "noUncheckedIndexedAccess": true,
       "noImplicitOverride": true,
       "isolatedModules": true,
       "verbatimModuleSyntax": true,
       "allowImportingTsExtensions": true,
       "skipLibCheck": true,
       "noEmit": true
     },
     "include": ["**/*.ts", "**/*.tsx"],
     "exclude": ["node_modules", "dist", "**/bin", "**/obj", "publish", "out", "e2e", "scripts", "vite.config.ts", "playwright.config.ts"]
   }
   ```

   `tsconfig.node.json` type-checks the files that run in Node (`vite.config.ts`, `playwright.config.ts`, `e2e/` and `scripts/`) with Node's types. It keeps the DOM types, which the callbacks of a Playwright test that run in the page use.

   ```json
   {
     "extends": "./tsconfig.app.json",
     "compilerOptions": {
       "types": ["node"]
     },
     "include": ["vite.config.ts", "playwright.config.ts", "e2e", "scripts"],
     "exclude": ["node_modules"]
   }
   ```

   Type-check with the `typecheck` script from step 2. `tsconfig.json` lists no files, so `tsc -p tsconfig.json --noEmit` and a bare `tsc --noEmit` check nothing and exit 0. Change any script or CI step that runs either of them to `npm run typecheck`.

   `netjes` ships JavaScript with declaration files, so `tsc` checks your own code alone, also under stricter options such as `exactOptionalPropertyTypes` or `noPropertyAccessFromIndexSignature`. See [TypeScript setup](reference/vite-plugin.md#typescript-setup).
5. Add a root layout, page and stylesheet. For example, `app/layout.tsx`:

   ```tsx
   import type { LayoutProps } from 'netjes';
   import '../styles/global.css';

   export default function RootLayout({ children }: LayoutProps) {
     return <main>{children}</main>;
   }
   ```

   `app/page.tsx`:

   ```tsx
   export default function Home() {
     return <h1 className="text-3xl font-bold">Hello from Netjes</h1>;
   }
   ```

   `styles/global.css`:

   ```css
   @import "tailwindcss";
   ```
   Ignore `node_modules/`, `dist/`, `test-results/` and `playwright-report/` in Git. Keep the lockfile.

6. For a minimal app, use this `Program.cs` (or add these services and middleware to your existing pipeline):

   ```csharp
   using Netjes;

   var builder = WebApplication.CreateBuilder(args);
   builder.Services.AddNetjes();
   var app = builder.Build();
   app.UseNetjes();
   app.UseAntiforgery(); // after authentication, if configured
   app.MapPages();
   app.Run();
   ```
   Put `app.UseNetjes()` before `app.UseAuthentication()` and `app.UseAuthorization()`. It sets up routing. Leave an existing `UseAntiforgery()` after authorization. Keep nested test projects out of the web project with `<DefaultItemExcludes>$(DefaultItemExcludes);tests/**;e2e/**</DefaultItemExcludes>` in a property group.

   The next step starts the app. Guard startup work that needs data files or a database with `if (app.GetNetjesCommand() is null)`. Keep route registration outside that guard. A `WebApplicationFactory` starts Node and Vite too. For server tests, use Development rendering mode and replace `ISsrRenderer` as in [the test project](guides/testing.md#the-test-project).

7. Run `npx netjes generate`. It writes `generated/netjes.ts` from the C# types. In development the app also rewrites the file at startup when the C# types changed. Commit it.
8. Start the dev server with `npm run dev` (the `netjes dev` script from step 2) or `npx netjes dev`. It runs the app with `dotnet watch` and Vite hot reloading on `http://localhost:5080`, unless `ASPNETCORE_URLS` says otherwise.

Open `http://localhost:5080` to see “Hello from Netjes”. `npx netjes info` should report the SDK and Node versions, Netjes 0.0.10 for both packages, the Vite config and the app directory. It checks: Node.js and the SDK, the installed packages and their versions, the Vite config and the `app/` folder. [Vite plugin](reference/vite-plugin.md) lists the plugin's options, including how to turn off Tailwind CSS, the query client or the Vitest defaults. [The test project](guides/testing.md#the-test-project) explains how to add the C# test project a new app has, and [the suite of a new app](guides/testing.md#the-suite-of-a-new-app) explains its Playwright suite.

See [Existing apps](guides/existing-apps.md) to keep existing routes, sign-in and tests.
See [Upgrading](guides/upgrading.md) to move both packages to another version.

## Next

- [Coming from Next.js](coming-from-nextjs.md), if you know the App Router.
- The [guides](README.md#guides), one per topic.
- The [Blog](../examples/Blog/README.md) and [TaskBoard](../examples/TaskBoard/README.md) examples, for a docs section, a guestbook, authentication, Postgres and streaming in working apps.
