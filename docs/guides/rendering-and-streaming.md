# Rendering and streaming

How a Netjes page becomes HTML: Node processes, streaming, `Page.Defer`, crawlers, the fallback when no process is ready, late and browser-only components, and error pages. Routing and loaders are in [routing](routing.md) and [data loading](data-loading.md).

## How a page is rendered

A request for a page goes through ASP.NET Core first. The page's endpoint runs the C# loaders, the layouts' and the page's. Netjes then builds the page payload: which page and layouts to show, their props, the route parameters, the shared props and the seeded queries. What happens next depends on the request:

- **Document request**, a browser loading the URL: the payload goes to a Node process, the sidecar. The sidecar renders the whole HTML document with React and streams it back. The payload is embedded in the document, and the browser hydrates it. Once the client router runs, `<html>` carries `data-netjes-hydrated`, which end-to-end tests wait for. See [testing](testing.md#wait-for-hydration).
- **Client navigation**, from `<Link>`, `router.push` or a `<Form>` post: the browser asks the same URL for the payload as JSON. No Node process is involved. The browser loads the page module and renders it itself.

Only document requests need the sidecar. .NET checks authorization before sending layouts. When a page answers in parts, the first layout commits HTTP 200. The final payload can still carry a redirect or an error status.

## The sidecar pool

Netjes starts the Node processes when the app starts and stops them when it stops. An app needs only `AddNetjes()` and `UseNetjes()`, with `node` on the path. `NetjesOptions.NodeExecutable` names another executable.

- **Development:** one process. It also runs the Vite dev server (port 5173, `ViteDevPort`), which compiles your pages on demand, so an edit shows on the next request. When the app begins to stop, the dev server releases its port at once and the app finishes its requests. The app that `dotnet watch` starts next can take the port. A process that finds the port taken waits up to 5 seconds for it.
- **Production:** each process imports the server build in `dist/server/`. `NetjesOptions.SidecarProcesses` sets how many run (default 1). A process renders one page at a time on one core, so for pages that take real CPU time to render, set about one process per core. Each render goes to the ready process with the fewest renders in flight.

```json
{
  "Netjes": {
    "SidecarProcesses": 4
  }
}
```

The app does not start until every process has reported ready, within `StartupTimeout` (60 seconds). The app logs one entry and exits with code 1 when:

- A process cannot be started at all: Node.js is not found, or the sidecar script is not installed or built.
- In development, the Vite dev server does not start.

The entry says why and what to do.

Each process listens on a random port on `127.0.0.1` and accepts only requests that carry the token .NET gave it. It exits when the app's end of its standard input closes, so it never outlives the app.

### Timeouts

| Option | Default | Limits |
|---|---|---|
| `RenderTimeout` | 15 s | How long a process takes to render the shell of a streamed document: everything outside Suspense boundaries that are still waiting. In production it is also how long a health ping waits for an answer, never less than 5 s ([Restarts](#restarts)). |
| `StreamTimeout` | 60 s | How long a whole document takes, deferred values and Suspense boundaries included. A complete document (for a crawler, below) waits up to this long. |

A render that runs out of time fails with the error page.

### Restarts

A process that exits is restarted after 1 second. Each further crash in a row doubles the delay: 2, 4, 8 and 16 seconds, then 30 seconds from then on. The delay goes back to 1 second once a process has stayed up for 30 seconds. Each exit is logged with the last lines the process printed.

In production, a process that stops answering without exiting is restarted the same way. It may be stuck in a loop, deadlocked or stopped by a signal. Netjes detects it in three steps:

1. A process that has answered no render for 5 seconds gets a health ping (`GET /health`).
2. A process that does not answer within `RenderTimeout`, and never less than 5 seconds, is taken out of the ready ones and killed. Netjes logs an error and restarts it as it restarts a crashed one.
3. A render already sent to that process fails with the error page.

A process kept busy by a long render for less than that wait is left alone, and so is one that waits on data while it renders. Development pings nothing, because the process also runs the Vite dev server and can stop at a breakpoint in your code.

A sidecar script of your own (`Netjes:SidecarScript`) must answer `GET /health`, with any status and without reading a request body.

Renders while a process is down go like this:

- A render already sent to the process when it dies fails with the error page. Netjes never sends it again, because it may be the render that brought the process down.
- A render that finds its process gone before anything was sent goes to another ready process. When none is ready, it waits for the restart within its own `RenderTimeout` (`StreamTimeout` for a complete document). A render with deferred values stays on the process it started on and waits for that one.
- In production, a document request that finds no process ready at all does not wait. It gets the [client-rendered fallback](#when-no-sidecar-is-ready).

A render waits for a restart when `ClientRenderFallback` is off, in development, in `netjes export`, and when it is the first to find its process gone. Other production documents get the fallback.

### Health

`AddNetjes()` on the health checks builder adds a check named `netjes`:

```csharp
builder.Services.AddHealthChecks().AddNetjes();
// ...
app.MapHealthChecks("/healthz");
```

The check reports:

- Healthy when every process is ready.
- Degraded while some are restarting. Renders go to the others.
- Unhealthy when none is ready.

A process that stopped answering counts as restarting from the moment it is taken out. The template's Docker health check calls `/healthz`. See [deployment](deployment.md#health-checks).

## Navigations in parts

A [loading component](routing.md#while-a-page-loads) works with an ordinary page response. To show a new layout while its page loader is still running, [opt in on that page](data-loading.md#sending-layouts-first). The router advertises support with `X-Netjes-Parts: 1` when it anticipates a fallback, including on an intent prefetch.

The server sends newline-delimited JSON. Each layout line carries the branch loaded so far. The router mounts new layouts around the fallback and preserves their state when the page arrives. Below a shared `template.tsx` that remounts on navigation, the loading state stays until the page arrives so the template cannot reset an early layout’s state. A layout with deferred props and all layouts below it wait for the page payload, which owns the deferred values. A redirect or a boundary can finish the navigation instead. If the stream breaks before a preview appears, the browser loads the destination as a document. Once a preview appears, a broken stream brings the previous page back instead. If the router learned of a cookie change while that page was covered, it discards the page and early layouts and [loads the original address as a document](routing.md#while-a-page-loads).

## Streamed documents

A document streams. The sidecar sends the shell as soon as it is ready, with a fallback in place of each Suspense boundary that is still waiting. It sends each boundary's content as it becomes ready. The browser hydrates the shell while the rest arrives, so the page is interactive before its slow parts are there. A page with an external `beforeInteractive` script hydrates once that script has loaded or failed. See [Metadata](metadata.md#code-that-runs-before-the-first-paint).

A boundary is either of these:

- A `loading.tsx` file, which wraps the page below its folder in `<Suspense fallback={<Loading />}>`.
- A `<Suspense>` you write in a component.

A page waits inside a boundary for a `Page.Defer` value it reads with `use()`, or for code that loads late with `React.lazy` or `dynamic()`.

A boundary whose content is ready when the shell goes out is written in place in the HTML, however large it is. A page that waits on nothing renders complete and shows without JavaScript. Only what is still waiting comes later, with a small inline script that replaces the fallback. Without JavaScript the script does not run, and the fallback stays. [ADR 0012](../decisions/0012-streamed-documents-and-deferred-values.md) explains the choice.

Under a hash-based Content-Security-Policy, which output-cached pages need, those inline scripts are blocked. Such pages must not stream. See [security](security.md#content-security-policy).

A streamed document, and a client navigation's NDJSON with deferred values, carry `X-Accel-Buffering: no`. With it, nginx with gzip on passes each part on instead of holding the response until it ends. See [Streamed responses through proxies](deployment.md#streamed-responses-through-proxies).

## Slow data with Page.Defer

`Page.Defer` puts a value that is still being computed into the props. The page renders without waiting for it, and the value streams in when it is ready, like a slow `fetch` behind a Suspense boundary in a Next.js server component. Use it for parts that can arrive later, such as comments, an activity feed or recommendations.

```csharp
public sealed record PostProps(PostDetail Post, Deferred<IReadOnlyList<PostSummary>> Related);

app.MapPageLoader("/blog/[slug]", (string slug, PostStore store, HttpContext http) =>
    store.Find(slug) is { } post
        ? Page.Props(new PostProps(
            new PostDetail(post.Slug, post.Title, post.Body, post.Tags, post.PublishedOn),
            Page.Defer(RelatedAsync(store, slug, http.RequestAborted))))
        : Page.NotFound());
```

The prop's type is `Deferred<T>`. In the generated types it is a `deferred()` schema, which `definePage` parses into a thenable. Read it with React's `use()` inside a Suspense boundary:

```tsx
import { definePage } from 'netjes';
import { Suspense, use } from 'react';
import { type PostSummary, pages } from '../../../generated/netjes.ts';

function Related({ related }: { related: PromiseLike<PostSummary[]> }) {
  const posts = use(related);
  return <ul>{posts.map((post) => <li key={post.slug}>{post.title}</li>)}</ul>;
}

export default definePage(pages['/blog/[slug]'], function Post({ post, related }) {
  return (
    <article>
      <h1>{post.title}</h1>
      <Suspense fallback={<p>Finding related posts…</p>}>
        <Related related={related} />
      </Suspense>
    </article>
  );
});
```

The value is validated against its schema when it arrives. `deferred(schema)` from `netjes/zod` builds the same schema by hand.

### The two overloads

| Overload | When the work starts | Services |
|---|---|---|
| `Page.Defer(Task<T> task)` | When you call it. You hand over a task that is already running. | Whatever the task captured, in the request's own scope. |
| `Page.Defer(Func<IServiceProvider, Task<T>> load)` | Once the page's payload is written, after the loaders have finished. | A DI scope of its own, disposed when the value is done. |

A task that uses a scoped service runs at the same time as the rest of the request. An EF Core `DbContext` must not be used by two operations at once. The TaskBoard example creates a context of its own for the deferred work, from an `IDbContextFactory<TaskBoardDb>`:

```csharp
var activity = Page.Defer(ActivityAsync(contexts, access.ProjectId, number, http.RequestAborted));

static async Task<IReadOnlyList<ActivityItem>> ActivityAsync(
    IDbContextFactory<TaskBoardDb> contexts, Guid projectId, int number, CancellationToken cancellationToken)
{
    await using var db = await contexts.CreateDbContextAsync(cancellationToken);
    return await db.Activity
        .Where(a => a.ProjectId == projectId && a.TaskNumber == number)
        .OrderByDescending(a => a.At)
        .Take(30)
        .Select(a => new ActivityItem(a.Id, a.Summary, a.Actor.Name, a.At))
        .ToListAsync(cancellationToken);
}
```

The second overload needs no factory. It gives the work a service provider of its own scope, so the `TaskBoardDb` it resolves is not the loaders' one:

```csharp
var activity = Page.Defer(services => ActivityAsync(
    services.GetRequiredService<TaskBoardDb>(), access.ProjectId, number, http.RequestAborted));

static async Task<IReadOnlyList<ActivityItem>> ActivityAsync(
    TaskBoardDb db, Guid projectId, int number, CancellationToken cancellationToken) =>
    await db.Activity
        .Where(a => a.ProjectId == projectId && a.TaskNumber == number)
        .OrderByDescending(a => a.At)
        .Take(30)
        .Select(a => new ActivityItem(a.Id, a.Summary, a.Actor.Name, a.At))
        .ToListAsync(cancellationToken);
```

`Page.Defer` works in the props of pages and layouts, anywhere in the props object, and in any number.

### On the wire

- A document carries a placeholder for each value. The value follows in the same response, as a small inline script, once it is ready.
- A client navigation gets NDJSON instead of JSON: the payload on the first line, then one line per value as it completes.

A value that throws, or has not arrived when `StreamTimeout` runs out, rejects on the client. `use()` throws it to the nearest `error.tsx`. The failure is logged as a warning (category `Netjes.Deferred`).

What the client sees as the error:

| Case | Message | `error.withheld` |
|---|---|---|
| Value threw, error details on (`IncludeErrorDetails`, on in the Development environment) | The exception's message | false |
| Value threw, error details off | "Something went wrong" (the server sends an empty error) | true |
| Value did not arrive in time | "The value did not arrive in time" | false |
| Value's task was cancelled | "The value was cancelled" | false |

The last two are the same in every environment.

## Complete documents

These readers get the whole document at once, with every boundary in place and no fallbacks:

- Crawlers and link previews. Their `User-Agent` matches `NetjesOptions.CrawlerUserAgents`, a case-insensitive regular expression. The default covers search engine bots, social previews, Lighthouse and similar tools.
- Every document, when `NetjesOptions.StreamDocuments` is `false`.
- `netjes export`, which writes complete documents to files. See [static export](static-export.md).

The response starts once every deferred value has arrived, up to `StreamTimeout`. The values still follow as inline scripts, so the browser can hydrate what they rendered. Client navigations stream NDJSON either way.

## When no sidecar is ready

In production, a document request that finds no Node process ready does not wait for one. All processes have crashed or stopped answering and are restarting. Loaders and authorization run as usual, and the status is the one the page would have had. .NET then writes the document itself:

- A head with the stylesheets, the client entry and the CSP nonce.
- The `<title>`, description and robots from the loader's `PageMetadata`.
- A body with only the page payload.
- The `<html lang>` a server render writes, from the loaders' `PageMetadata.Lang` or the app's. See [The `lang` attribute](metadata.md#the-lang-attribute).

The browser renders the page instead of hydrating it, and `Page.Defer` values stream in after it as usual. [ADR 0013](../decisions/0013-client-rendered-fallback.md) has the reasoning.

The fallback document behaves like this:

- Each such document logs this warning: `No Node sidecar was ready to render {Route} ({Path}); the page was sent for the browser to render.`
- Each also adds one to the `netjes.sidecar.fallbacks` counter on the `Netjes` meter, tagged `netjes.route` and `http.route`.
- It is never stored in the output cache.
- It goes out with `Cache-Control: no-store` in place of any header the page set. It also goes out without the headers a CDN reads ahead of `Cache-Control`: `CDN-Cache-Control`, `Surrogate-Control` and the others listed in [caching](caching.md#cdns-and-proxies). No browser, and no CDN that goes by the response's headers, keeps it once the processes are back.
- Visitors, crawlers and link previews without JavaScript get an empty page with the title, description and robots from C#. Layout title templates and the metadata that page and layout files export apply once the page renders.
- Once the page has rendered, the client router runs as it does on a hydrated page. It puts the same `data-netjes-hydrated` on `<html>`, so end-to-end tests wait for it here too. See [testing](testing.md#wait-for-hydration).
- The health check reports Unhealthy while the fallback lasts.
- A render that reached a process and failed there, or timed out, still gets the error page.
- Development and `netjes export` never fall back. In development the process also runs the Vite dev server the browser loads from.

`NetjesOptions.ClientRenderFallback = false` (`Netjes__ClientRenderFallback=false`) turns the fallback off. Such a request then waits for a restart, up to `RenderTimeout` (`StreamTimeout` for a complete document), and gets the error page if none comes.

## Components that load late or only in the browser

`dynamic()` loads a component's module on demand, in a chunk of its own, like `next/dynamic`:

```tsx
import { dynamic } from 'netjes';

const Chart = dynamic(() => import('./Chart.tsx'), { loading: Spinner });
const Map = dynamic(() => import('./Map.tsx'), { ssr: false, loading: Spinner });
```

- With `ssr` (the default), the component renders on the server like any other. On a page whose chunk the browser has not loaded yet, it suspends until the module is there.
- With `ssr: false`, the server and the first render in the browser show `loading`. The component renders after hydration. Use it for code that needs `window` or a browser-only library.

`clientOnly(Component, { fallback })` renders an existing component only in the browser, after hydration. `fallback` (default nothing) shows on the server and until then.

Both are in the [React API reference](../reference/react-api.md).

## Error pages

Netjes renders the nearest boundary for the page status. After the first layout has gone out, the HTTP status stays 200 even if the page fails.

- **An exception in a loader, in an action without JavaScript, or in the React render:** the nearest `error.tsx` above the segment that failed, inside the layouts above it. The page status is 500, or the status of a `BadHttpRequestException`. A layout loader that throws renders the boundary above its own layout.
- **`Page.NotFound()`, `Page.Forbidden()`, `Page.Unauthorized()`, and empty 401, 403 and 404 responses** (from authorization, say): the nearest `not-found.tsx`, `forbidden.tsx` or `unauthorized.tsx`, else the error page. A user who fails a layout loader's `RequireAuthorization(...)` gets that section's own boundary, or the nearest one above it, inside the layouts above the section. The section's loader never runs.
- **The error page fails to render too:** `app/global-error.tsx`, without any layout. If that is missing or fails as well, a plain HTML page with the status.

An `error.tsx` gets `{ error, reset }`, with the status as `error.status`. The message depends on the environment:

| | Production | Development |
|---|---|---|
| `error.message` | The status's reason phrase ("Internal Server Error"), so nothing about the exception reaches the browser | The exception's message |
| `error.withheld` | true: the page can leave the message out | false |
| `error.stack` | undefined | The JavaScript stack for a render that failed in the sidecar (`SsrRenderException.JsStack`), the .NET stack otherwise |

`NetjesOptions.IncludeErrorDetails` sets this either way.

A status rendered without an exception gets its reason phrase as the message in every environment, and the message is not withheld. An example is `Page.Forbidden()` where no `forbidden.tsx` exists.

The message and the stack are plain text, without Vite's terminal colour codes. The message can take several lines, such as the code frame Vite reports for a syntax error in a page. Show it with `white-space: pre-wrap` (`whitespace-pre-wrap` in Tailwind CSS), as the built-in error page and the template's `error.tsx` do.

Every such failure is logged: unhandled exceptions as errors, bad requests as warnings (category `Netjes.Rendering.PageErrorMiddleware`). The [routing guide](routing.md) describes where each boundary file goes.
