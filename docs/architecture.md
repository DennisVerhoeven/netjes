# Architecture

This page is for people who work on Netjes itself. It follows a request, a client navigation and a server action through .NET, the Node sidecar and the browser, and names the code behind each step. Feature usage is in the [guides](README.md). The reasons for the design are in the [decisions](#decisions).

Netjes is a React page framework hosted by ASP.NET Core, in three parts:

- **.NET** owns the request. It matches the URL against routes derived from the files in `app/`, runs the page's C# loader or action, and decides the response.
- **The sidecar** is one or more Node processes next to the app. Each turns a page payload into a complete HTML document, because rendering React needs a JavaScript engine.
- **The client router** runs in the browser. It hydrates that document, then requests page payloads from .NET. Back and Forward can show a remembered page without a request.

## Containers

```mermaid
flowchart LR
  browser[Browser]
  subgraph host[ASP.NET Core process]
    routing[Endpoint routing<br/>page endpoints from app/]
    loaders[C# loaders and actions<br/>MapPageLoader / MapPageAction]
    renderer[PageRenderer]
    supervisor[SidecarPool / NodeSidecar<br/>starts, restarts, stops Node]
  end
  subgraph node[Node sidecar]
    sidecar[sidecar/server.mjs<br/>POST /render on 127.0.0.1]
    vite[Vite dev server<br/>development only]
  end
  dist[(dist/<br/>client + server build)]

  browser -- "HTML, JSON payloads, assets" --> routing
  routing --> loaders --> renderer
  renderer -- "payload JSON over loopback HTTP" --> sidecar
  supervisor -. "spawn, stdin lifeline" .-> sidecar
  browser -- "modules + HMR (dev)" --> vite
  sidecar -- "production" --> dist
  routing -- "static assets (production)" --> dist
```

- In development the sidecar also hosts the Vite dev server. The browser loads modules and receives HMR updates from it (port 5173, `NetjesOptions.ViteDevPort`). The sidecar renders with `ssrLoadModule`, so an edit shows on the next request.
- In production the sidecar imports the prebuilt `dist/server/server-entry.js`, and .NET serves `dist/client` as static files.
- `NetjesOptions.SidecarProcesses` runs several sidecars in production. `SidecarPool` sends each render to the least busy ready one and keeps a streamed render's deferred values on the process rendering it. See [ADR 0001](decisions/0001-react-renders-in-node-sidecars.md).

## The sidecar pool

`NodeSidecarHostedService` starts the pool with the host. It skips the pool when the app replaced `ISsrRenderer` or runs a command that renders nothing (`generate`, `routes`).

Each `NodeSidecar` launches `node` with its script and these environment variables: `NETJES_MODE`, `NETJES_ROOT`, `NETJES_TOKEN`, `NETJES_VITE_PORT`, `NETJES_SERVER_ENTRY`, `NETJES_RENDER_TIMEOUT_MS` and `NETJES_STREAM_TIMEOUT_MS`. `NETJES_VITE_HOST` and `NETJES_VITE_ORIGIN` pass through from the app's own environment. The sidecar waits up to `StartupTimeout` for `NETJES_READY` and the port.

In development the Vite dev server can fail to start in two ways:

- **The port is taken.** `dotnet watch` can start the app again before the previous process has let go of the port. The process says so on stdout and retries every 100 ms for up to five seconds. If something else still holds the port, it prints `NETJES_FAILED` with `vite-port-in-use` and the port. Then it exits. .NET throws a `VitePortInUseException` that names the port and the setting that moves it.
- **Vite fails to start**, for example from an error in `vite.config.ts`. The process prints `NETJES_FAILED` with `vite-failed`, Vite's message as plain text and the error's code, and exits. .NET throws a `ViteDevServerFailedException` with what Vite reported and what to do. For `ERR_MODULE_NOT_FOUND`, or `MODULE_NOT_FOUND` from a CommonJS config, that is your package manager's install command (`npm install`).

The process starts the app's own Vite, resolved from the app's `package.json` wherever `netjes` is linked from, so a workspace does not run a second copy. When the app has none, or its version is outside the supported range, it uses the Vite resolved from `netjes`, and warns about an unsupported version. The plugin resolves `@tailwindcss/vite` from the app the same way and falls back to the copy resolved from `netjes`. See [ADR 0077](decisions/0077-the-app-supplies-vite-and-tailwind.md).

The process listens on `127.0.0.1` on a port it picks itself and answers only requests that carry its token (`X-Netjes-Token`). It exits when its stdin closes, tying its life to the .NET process.

### Startup failures

These are `NetjesStartupException`s: `VitePortInUseException`, `ViteDevServerFailedException`, a `node` that cannot be launched, a missing sidecar script and a missing production build. Their message says what is wrong and what to do. The app logs it as one critical entry, without the stack, and exits with code 1. See [ADR 0018](decisions/0018-startup-failures-end-in-one-line.md).

This applies when the app is the program its process runs. `NetjesContext.IsTheProgram` tells from the host's application name, which is the entry assembly's unless set otherwise. `WebApplicationFactory` gives the app its own name in the test runner's process, so there the start fails with the exception. A host a test builds with `WebApplication.CreateBuilder` has the entry assembly's name, so it stops instead of throwing. The tests of `NodeSidecarHostedService` replace `CommandExit` to read the exit code.

`NodeSidecarHostedService` keeps the failure instead of throwing it, so the host does not log it with its stack and `Run()` does not throw it again. `PendingStartupFailure` holds it meanwhile, so the export leaves it alone. Once the host has started, the service sets exit code 1 through `CommandExit` and stops the app. Stopping during the start would cancel the server's start, which fails the same way. The service logs the message as the host stops, after the host's own messages.

A missing production build is thrown from `UseNetjes()` in the app's `Program.cs`, before the host starts. `UseNetjes()` throws it and registers a handler for the process's unhandled exceptions. For that exception only, the handler logs the message, disposes the logger providers so the console logger writes it, and exits with code 1 before the runtime prints anything.

### Restarts

A sidecar that crashes is restarted with backoff (`RestartPolicy`). The first restart comes after 1 s. The delay doubles with each crash in a row up to 30 s, and drops back to 1 s once a process has stayed up for 30 s.

Until .NET reports the exit, a crashed process still counts as ready, so a request can pick it after its port has closed. Such a request never reached the process. It found it exited, or its connection was refused or reset while connecting. .NET reports that as a `ConnectionError`, or throws the socket error bare from its connect step.

The request takes the process out of the ready ones and logs a warning. So does the exit handler as soon as .NET reports the exit, and the health check counts the process as restarting. The handler waits up to two seconds for the process's output to end, because a child it left running can hold it open. It logs the exit with the process's last lines and schedules the restart.

The failed request is sent once more, to whatever is ready next. With one process, that is the restart. In a pool:

- A render without deferred values goes to the next pick, which is another ready process if there is one. So does a render whose pick stopped counting as ready before it was sent. If that retry fails the same way, it waits for what is ready next. A render makes at most three attempts.
- A render with deferred values stays on its process, where its values are sent, and waits for the restart.

Other connect errors, such as running out of local ports, say nothing about the process: the request fails and the process stays ready.

Nothing that was written to a process is sent again. When a process dies, the connections waiting in its accept queue are reset. Their requests were already written, so they fail, as does a render the process read before it died; .NET reports both as failing while sending. With `SidecarProcesses` at 1, that is every render queued behind a synchronous render that crashes the process. They are not sent again, because the render that crashed the process can be among them and would take down the restart or another healthy process.

A render waiting for a restart waits at most its own `RenderTimeout` (15 s; `StreamTimeout` for a complete document). From the fifth crash in a row the backoff (16 s, then 30 s) is longer than that. So on a process that keeps crashing, a render with deferred values (with one process, any render) can time out before the process comes back. The error is "The Node sidecar was not ready to render within 15s: it is restarting."

A process that was taken out and is still running two seconds later counts as ready again. This is for Windows, where a full accept queue refuses connections. A process too busy to accept sits out for two seconds, counted as restarting. The health check reports Unhealthy with one process and Degraded with more. Renders on that process wait for it. A render refused again after that fails. A shorter grace costs more than it saves. A crash .NET has not noticed by then is handed back to the renders waiting for its restart, and their last attempt fails on it.

A process that stops answering without exiting is restarted too, in production, per [ADR 0031](decisions/0031-a-sidecar-that-stops-answering-is-restarted.md). Causes include a loop that never yields, a deadlock in native code and a stop signal. Development is left out: its process also hosts the Vite dev server, and a breakpoint in page code stops it. `SidecarWatchdog` works like this:

- From the moment a process reports ready, its `NodeSidecar` looks at it every five seconds.
- A process that answered a render or a deferred value in that time is left alone.
- Any other process is pinged with `GET /health` and its token. The ping is written by hand on a loopback connection of its own, not sent through the `HttpClient` that carries renders. So it records no HTTP client span or metric. The first bytes of any answer count, whatever the status.
- A process that sends nothing within `RenderTimeout`, and never less than five seconds, is taken out of the ready ones and its process tree is killed. Connecting counts, because on Linux a full accept queue keeps a connection waiting rather than refuse it. The error is `The Node sidecar {Pid} has not answered for {Seconds}s; killing it so that it restarts.`
- Its exit then restarts it with the backoff above. Renders waiting for it wait for the restart, as for a crash, and a render it had been sent fails.
- A connection that is refused, reset or closed without an answer decides nothing. The exit handler and the renders' refusals deal with it.

A process that a refusal took out is still pinged, during its two seconds out and after it is taken back. A ping waits longer than two seconds, so a process that listens again without answering is taken back first, then killed when its ping runs out. A process killed while it sits out is not taken back, because the restore finds it exited.

If the app sets a sidecar script of its own (`Netjes:SidecarScript`), a process that exits while a ping waits for its answer adds a warning. It says the script must answer `GET /health` without reading a request body. The script Netjes ships answers the ping, so it gets no such warning.

### The client-rendered fallback

With no process ready at all, a document request in production does not wait for one, per [ADR 0013](decisions/0013-client-rendered-fallback.md). .NET writes the document itself:

- `PageRenderer` finds the pool's ready set empty as it is about to render, and writes the document with `ClientRenderShell`.
- The shell holds the head `Document` renders, with the title, description and robots from C#, and a body with only the payload, marked `document.clientRender`.
- Loaders, authorization and the status run first, so not-found and error pages arrive the same way with their status, and redirects are unchanged.
- `Page.Defer` values follow as the `__netjes_d` scripts a streamed document carries, for at most `StreamTimeout`.
- The client entry calls `createRoot(document)` instead of `hydrateRoot`. React keeps the shell's scripts and stylesheets and replaces the rest. `Document` leaves the bootstrap out, as the shell ran it.

Each fallback logs a warning, counts on `netjes.sidecar.fallbacks` and is never stored by the output cache. `NoStore.Force` sends it `Cache-Control: no-store` in place of any header the page set. It does the same for draft pages and draft redirects, the page for a failed form post, action answers and antiforgery tokens. `NoStore` also removes the headers a CDN or proxy reads ahead of `Cache-Control`: every name ending in `-Cache-Control`, `Surrogate-Control`, `Edge-Control` and `X-Accel-Expires`. It applies both again when the response starts. `UseNetjes` registers that callback before routing, so it runs after the `OnStarting` callbacks of loaders, actions and later middleware. See [ADR 0019](decisions/0019-forced-no-store-removes-cdn-cache-headers.md).

The shell's head is .NET's copy of `Document`'s. Two tests keep the copies in step:

- `ClientRenderFallbackTests` pins the shell of a fixture page in `packages/netjes/test/fixtures/client-render/shell.html`. `UPDATE_GOLDEN=1` rewrites it.
- `client-render-shell.test.tsx` renders that payload with `Document`, as a sidecar would, and compares the heads element by element, nonces included.

The fallback applies only when no process is ready as the render starts. A render sent to a process that then fails keeps its error page, as it may have brought the process down. Development, whose sidecar also runs the Vite dev server, and commands such as export never fall back. `NetjesOptions.ClientRenderFallback = false` turns it off:

```csharp
builder.Services.AddNetjes(o => o.ClientRenderFallback = false);
```

The user-facing behaviour is in [rendering and streaming](guides/rendering-and-streaming.md#when-no-sidecar-is-ready).

### Shutdown

`NodeSidecarHostedService` stops the pool it started when the host stops. Each sidecar closes its process's stdin, which asks the process to exit, and kills it and its children if it still runs three seconds later. Nothing restarts once a stop has begun.

In development the process is told first that the app is stopping, so the Vite dev server lets go of its port early, per [ADR 0055](decisions/0055-a-development-app-lets-go-of-the-vite-port-as-soon-as-it-begins-to-stop.md). Without that, this happens under `dotnet watch`:

1. The host stops its hosted services one after the other: the server first, which waits for the requests in flight, then the sidecar pool.
2. `dotnet watch` waits five seconds for the app it restarts to exit. Then it kills the process it started (`dotnet run`), which leaves the app running until it is done, and starts the app again. The new app needs the port.

So `NodeSidecarHostedService.StoppingAsync`, which the host runs before it stops any hosted service, has each sidecar write `stopping` on its process's stdin. The default script then stops the Vite dev server listening and ends its connections, and goes on rendering through Vite until its stdin closes. A sidecar script of the app's own can leave the line unread. When its stdin closes, or a SIGTERM or SIGINT comes, the script lets go of the port first. It runs ahead of the handlers Vite adds for the same events, which close the dev server's HTTP server last.

A sidecar stops once, however often it is asked. A host can be stopped twice at once and disposed as soon as one of those stops returns (`WebApplicationFactory` does this to an app with minimal hosting). So later stops and the dispose wait for the stop in progress, and the dispose lets go of the process after it. The hosted service keeps the pool it started, so a stop that arrives after the container was disposed still finds it.

A sidecar launches one process, however often it is started: only the first `StartAsync` launches. A later or simultaneous call waits for that process or its restart, or fails, as the first call does. A second launch would replace the process that renders and restarts look after, leaving it running.

A sidecar does not start again once a stop has begun, the dispose's included. Every later stop waits for that one, which ends only the process it found. `StartAsync` then throws an `InvalidOperationException` ("The Netjes Node sidecar has been stopped; it cannot be started again.") and launches nothing. The pool disposes its sidecars together, as it stops them. A host disposed without a stop first waits out one grace for all its processes, not three seconds for each.

Killing a process tree can fail part way, when a process in it cannot be signalled. The stop then fails with that error, which the host reports. The dispose logs this warning instead of throwing it, and lets go of the process and the sidecar's HTTP client: `Stopping the Node sidecar {Pid} failed: {Message} It, or a process it started, may still be running.` The pool goes on to dispose its other sidecars. `app.Run()` stops the host before disposing it, so the failure is reported twice: from the stop and from the dispose.

## A first request

```mermaid
sequenceDiagram
  participant B as Browser
  participant A as ASP.NET Core
  participant S as Node sidecar
  B->>A: GET /blog/hello
  A->>A: match /blog/{slug}, run the page loader
  A->>A: build the payload (page, layouts, props, params, assets)
  A->>S: POST /render (payload JSON)
  S->>S: import page + layouts, renderToPipeableStream(<Document>)
  S-->>A: <!DOCTYPE html>… with the payload embedded
  A-->>B: 200 text/html
  B->>B: load client entry, hydrateRoot(document)
```

In development the sidecar also inlines the CSS that the page and its segment files import, as `<style data-vite-dev-id>` elements in the head. The page is styled before its scripts run.

- The sidecar finds the files in the SSR environment's module graph. It takes each file's text from the client environment's build: the JSON string on the `const __vite__css = ` line of the module the browser imports for the file, which Vite's client passes to `updateStyle`.
- Vite keeps that module in its cache and serves it to the browser. When the page's modules load, before hydration, Vite's client adopts each element with its text, and React hydrates the text the server rendered.
- A CSS Modules file's module is the exception while no browser has loaded the page. It does not accept its own updates and nothing imports it yet, so Vite would reload every open page on an edit. The sidecar drops its build and marks it as not yet analyzed, where Vite stops an update. Vite builds it again for the browser that loads the page.
- A module without that line, or with something other than a JSON string after it, comes from a Vite or a plugin that writes it otherwise. For it the sidecar uses the SSR environment's `?inline` build of the file, which can differ from the browser's, and logs a warning once. See [ADR 0035](decisions/0035-development-styles-are-inlined-from-the-client-build.md).
- `Document` renders the elements with `suppressHydrationWarning`, because Vite's client owns their text once it runs. A file edited between the render and the import differs, and React reports nothing for it.

## A client navigation

```mermaid
sequenceDiagram
  participant B as Browser (router)
  participant A as ASP.NET Core
  B->>A: GET /blog/other (X-Netjes-Data: 1)
  A->>A: same endpoint, same loader
  A-->>B: 200 application/json payload
  B->>B: import the page module, pushState, render
  B->>B: scroll, move the focus, announce the page
```

One endpoint serves both. The `X-Netjes-Data` header selects JSON over HTML, and responses carry `Vary: X-Netjes-Data, X-Netjes-Segments`.

For a likely loading state the router also sends `X-Netjes-Parts: 1`. After 100 ms it can hide the old subtree with React Activity and show the fallback under shared layouts. Before showing the fallback or an early layout it checks for active navigation guards so the reader can still answer a confirmation. On [opted-in pages](decisions/0088-a-navigations-answer-can-come-in-parts.md) the endpoint filter runs layout loaders before the page loader. The first layout commits headers including the antiforgery cookie, no-store and Vary including the parts header. Later layouts extend the branch. The final payload decides the page and status. A detected late header write requests a whole response and disables streaming for that pattern.

Redirects come back as `{ kind: "redirect" }` payloads, which the router follows. For the URL a redirect or a server action's redirect sent it to, the router sends `X-Netjes-Redirected: 1`. `RedirectTargets`, the middleware right after routing in `UseNetjes`, lets such a request go on to a page only. If routing chose another endpoint (a file, a minimal API, `Page.Render` from one), the not-found fallback or nothing, it does not run the endpoint. It answers `{ kind: "document" }`, kept out of every cache. The router then loads the URL as a document, where the endpoint runs once.

The router loads a full page when:

- the payload names a page this client build does not contain, or comes from a different build (`version`);
- an answer to a `GET` is not a Netjes payload and no server error, such as a static host's HTML file;
- a page module's import fails. The client entry's module loader rejects with a `ModuleLoadError` that names the file and says why, with the browser's error as its `cause`. The loader forgets the failure, so the next load imports the module again.

The server's loader rejects with the module's own error, a syntax error or code that needs the browser, so the sidecar logs its message and stack. The document the browser then loads handles its own first page. A module that never loads costs one full page load and no loop.

A navigation that fails keeps the page. That happens when a `GET`'s `fetch` rejects while the browser is online (`navigator.onLine` is not false), or when the `GET` is answered with a 5xx that is no Netjes payload. The page stays on screen and `useNavigation()` is idle with a `NavigationError` (`kind`, `status`, `location`), as a form post that fails always has. Once a form post is answered with a redirect, the post went through, and the `GET` of the URL it leads to fails as a navigation does. See [ADR 0071](decisions/0071-a-navigation-that-fails-keeps-the-page-and-a-redirect-to-no-page-loads-a-document.md).

`fetch` rejects the same way for a redirect it cannot follow, such as one to another origin that does not allow this one (an identity provider). So before keeping the page, the router asks once more with `redirect: 'manual'`. If that answer is a redirect, it hands the URL to the browser.

A `popstate` whose page does not come has the browser on the next entry already. The router steps back to the entry of the page on screen with `history.go`. It recognises that step as its own by the place it writes in `history.state`. Where it does not know that place, it loads the URL as a document.

The router keeps that place apart from the place of the entry the browser is on, which is the entry Back went to while its page loads. So a second Back that fails while the page of the first one still loads steps back past that entry, to the page's own. An offline browser still loads the URL as a document.

On the first page no router runs yet to fall back, so the client entry handles a failed import itself. It imports the page's modules once more after 500 ms, and the browser fetches a module again after a failed dynamic import. If that fails too, it logs one error naming the module and renders nothing. The server's HTML stays as it is, unhydrated, so links and forms are plain HTML until the next full page load.

The entry does not reload the document, as Vite suggests on its `vite:preloadError` event, because a chunk that is gone for good would reload it again and again. The client-rendered fallback has no page HTML to keep, so it stays blank, and the error says the page cannot render.

The router hands each page to React in a transition (`startTransition`) with its page key. The key is the path, or for an intercepting route the key of the page under it, which stays on screen. The page and any templates remount when the key changes. Layouts stay.

In the commit that shows the page, effects run in this order:

1. The layout effects of the page and its layouts, focusing an `autoFocus` element on the way.
2. The router's layout effects. It scrolls, then moves the focus by the rules in [Focus and announcements](guides/routing.md#focus-and-announcements).
3. The app's passive effects.
4. The route announcer's. It is a later sibling of the app's shell, so it reads the title and the headings the new page has set by then. See [ADR 0033](decisions/0033-client-navigations-announce-the-page-and-start-the-focus-over.md).

To apply the focus rules, the router compares the page key with the previous one and reads what had the focus when the navigation started. It records that before its first `await`, inside the click or keypress that started the navigation. That is before React handles the event's own state updates, such as a menu that closes. `<Link>` and `<Form>` record it before the app's own `onClick` or `onSubmit` runs, so where those move the focus counts as moving it during the navigation.

`router.push`, `replace` and `refresh` resolve when the router has handed the page to React, before React has committed it. A promise that waited for the commit would never resolve inside an async transition of the app's own, a form action included. React holds the transitions started while one is pending, the router's own among them, until it ends. `useAction`'s calls run in a `useActionState` action and await the navigation or refresh an action asks for. See [ADR 0034](decisions/0034-navigation-promises-resolve-when-react-has-the-page.md).

### What the router keeps

The router keeps the last 50 pages it showed, one per history entry. Back and Forward show them again without a request. Prefetched payloads are kept for 30 seconds and dropped after every action.

Each entry's `history.state` holds three keys:

| Key | Holds |
|---|---|
| `__netjes` | The entry's key. The router finds the page and the scroll position it kept by it. |
| `__netjesIndex` | The entry's place in the tab's history. |
| `__netjesState` | The entry's `useHistoryState` values. The browser keeps them itself, through a reload too. |

When the router replaces an entry, it writes these keys over the entry's state and keeps the rest. An app or a library can keep keys of its own there. An entry the router adds starts with none of the entry before.

An entry starts with these values:

- The values of the page that stays on screen, when the page key is the same (as for remounting). Otherwise none.
- What the navigation carries (`historyState`), on top.

Back and Forward take the entry's own values from the `popstate` event. A fragment the browser moves to itself has a `popstate` without state and keeps the page's values.

When the router is created, it reads the values of the entry the document was loaded into. The layout effect that starts it puts them in its state. So the render that hydrates the page has every value as its initial one, as the server did, and the values show before the browser paints. An entry without values causes no second render.

The values live in a context of their own, and the page's subtree stays the same React element until another page is shown. So a changed value re-renders only the components that read it.

A setter belongs to the lineage of the values on screen, not to an entry's key, which every navigation that keeps the page renews. The lineage continues through the navigations that carry the page's values into the next entry:

- a refresh;
- another query or fragment, including a fragment the browser moves to itself;
- a post that stays on the page.

A setter from before such a navigation still writes into the entry on screen, and is the same function. A new lineage starts when the values start over (another page) or Back and Forward switch the entry. A setter of an earlier lineage writes nothing.

No setter writes in these two windows:

- between a `popstate` and the page that loads for it, when the browser is already on the next entry;
- while the router steps back, after a guard held Back or Forward, or after the page Back went to did not come.

Once the step back arrives, the router compares the place of the entry with the place of the page's entry, which it keeps. A refresh meanwhile gives the page a new key, not a new place. When a guard held a second Back while the first one's page loads, the router puts the browser back on the entry that page is for. The page on screen still writes nothing. See [ADR 0069](decisions/0069-a-page-keeps-values-with-its-history-entry-and-hears-when-back-shows-it-from-memory.md).

Back or Forward can show a page from memory as it was, so `useHistoryRestore` lets the page know. The view the router commits says whether it came from memory: a remembered page whose payload is not the one on screen. The router calls the listeners from an effect after the page's own effects, which subscribe as the page mounts. A `pageshow` event with `persisted` calls them too, when the browser shows the whole document from its back-forward cache.

A server action call or form post whose response sets or deletes a cookie makes the router forget both the remembered pages and the prefetched payloads. Next.js does the same: cookies an action sets invalidate its client router's cache. See [ADR 0014](decisions/0014-signing-in-or-out-clears-what-back-shows.md). Script cannot read `Set-Cookie`, so the server marks such a response with a header:

```http
X-Netjes-Cookies: changed
```

`CookieChanges`, an endpoint filter on `MapAction` and `MapPageAction`, sets it. At the start of the call, the filter registers an `OnStarting` callback. The callback compares the response's `Set-Cookie` values with those present at the start. Callbacks run in reverse order of registration, so the action's own callbacks have written their cookies by then. Callbacks registered before the endpoint (cookie authentication's sliding renewal, the session cookie) write theirs after.

These cookies do not count:

- The antiforgery cookie, by its configured name as browsers parse it.
- The cookies `NetjesOptions.NoReloadCookies` names. It takes cookie names and prefixes that end in `*`, as in `["cart", "ui_*"]`. Names match case-sensitively. Options validation refuses any other `*`.

A cookie of a cookie authentication scheme always counts, even when `NoReloadCookies` lists it or a prefix covers it. The filter reads the schemes from `IAuthenticationSchemeProvider` and each cookie scheme's `Cookie.Name`, compared in any case. See [ADR 0066](decisions/0066-cookies-the-app-names-change-without-reloading-every-tab.md). Posts without JavaScript are not marked.

The router acts on the header before it follows a redirect or reads the body. Requests still on their way went out with the old cookies, so the router starts them over:

- The navigation on its way is aborted and started again. Its promise (`router.push`, or the refresh an action awaits) ends with the new attempt.
- Every prefetch in flight is aborted and started again. The refresh after the call, or the post that follows, keeps those prefetches. A revalidation the action asks for drops them, as after any action.

A form post is never sent twice. When another call's header arrives while the post runs, its answer is shown as it came. Until a page comes from the server again, the router remembers the page on screen for no history entry, not even one a fragment link on it adds.

After a `MapAction` call that changed cookies, the router loads one page from the server, as Next.js does. The page is the action's redirect, its revalidation, or else a refresh of the page on screen. A redirect to a fragment of that page needs the refresh too, since it loads nothing. No refresh follows a redirect to another site, which the browser loads instead, or one that ends in a download.

A refresh, `router.refresh()` included, replaces the page in its own history entry, keeps the URL's fragment and does not scroll. When the user moved on while the action ran, to a page that loaded meanwhile, that page is refreshed instead. React holds such a page until the action is done. A page still loading has started over already.

A fragment link followed before the refresh arrives supersedes it, as it supersedes any navigation. The page stays as it was until the user leaves it.

The query shell clears its `QueryClient` on the same header; see [Server state](#server-state). The pages' `Cache-Control` decides what the browser keeps itself; see [Runtime configuration, draft mode, CSP](#runtime-configuration-draft-mode-csp).

Only the tab that made the call sees the header, but the app's other tabs send the same cookies, so the router tells them. In the same layout effect that listens for back and forward, it opens a `BroadcastChannel` named `netjes:` plus the base path (`netjes:/` at the root). Whenever it sees the header, it posts `cookies-changed` on the channel. See [ADR 0021](decisions/0021-signing-in-or-out-reaches-the-other-tabs.md).

A router that gets the message:

- Forgets what the header makes the sending tab forget, its fetched antiforgery token included.
- Starts over what is on its way.
- Clears its query cache through the same `onCookiesChanged` listeners.
- Refreshes the page on screen, keeping the prefetches it started over. It skips the refresh when a navigation it started over, or a form post, is on its way. The post's answer is shown as it came, as in the tab that made the call.

A router never posts on a message, and a channel does not receive its own message, so the tabs never answer each other. A router closes its channel when it hands its tab to a document a form post answered, and when it unmounts. Without `BroadcastChannel` nothing is posted, and the other tabs keep their memory and query cache. Their layout keys still load layouts again on the next click.

### Holding a navigation

`useNavigationGuard` registers with the router's guards while its `when` is true, in an effect. It reads its `onAttempt` from the latest render.

The router's `push` and `replace`, which links and forms that navigate call, ask the guards that hold before they navigate. They skip the guards when the URL is a fragment of the page on screen or is on another origin. What had the focus and the values the navigation carries are read as the call starts, as without a guard.

The guards ask in turn, newest first, and the navigation runs once each has called `proceed()`. A waiting attempt is dropped, and its promise resolves as a stay does, in three cases:

- A newer attempt arrives.
- A push or replace goes at once because no guard holds. It still passes through the guards to drop the waiting attempt.
- Back or Forward goes to another page.

A form post, a server action and its redirect, and a refresh skip the guards and go to the navigator.

Back and Forward have happened by the time `popstate` fires. The router tracks the entry's place (`__netjesIndex`) as follows:

- An entry the router pushes has a place one more than the entry before it. An entry it replaces keeps the same place.
- At start the router reads the place from the entry the document was loaded into. For a new document it takes the end of the tab's history, since only the steps between entries matter.

On a `popstate` while a guard holds and the page would change, the router does this:

1. It computes the steps: the destination's place less the place on screen.
2. It calls `history.go(-steps)` and keeps the page as it is.
3. When the `popstate` of the entry on screen arrives, it asks the guards.
4. Their `proceed()` calls `history.go()` from the place on screen then to the destination's, and marks that place. Its `popstate` is handled as any other.

A place counted short only puts a held step back short of the entry on screen. A place counted long could send it past the end of the history.

A `popstate` to an entry without a place on the page on screen is a fragment the browser moved to itself. It adds an entry, or replaces the one on screen when its URL is that entry's. The router keeps that URL, fragment included, since the first page's payload has none. The router writes the next place into the entry, or the same one, and a key, with `replaceState`.

A `popstate` to an entry without a place on another page is not held. Entries the router pushes from there have none until a step reaches an entry with one.

While any guard holds, a `beforeunload` listener asks the browser to confirm before the document unloads. The listener is added with the first guard and removed with the last, since such a listener has kept pages out of some browsers' back-forward cache. A navigation the guards let go on carries that through to `hardNavigate`. It tells the guards to let the next `beforeunload` pass, so the reader is not asked twice. See [ADR 0070](decisions/0070-a-page-can-hold-a-navigation-and-ask-back-and-forward-included.md).

### Origins

The payload's `url` is the request's path and query. The router reads it as a path on the document's origin, also when it starts with `//` (a request for `https://app//other.example/x`). It fetches page payloads from that origin only, so a link or redirect to another origin is a full page load. It never uses a payload `url` on another origin. It loads that page as a document instead, or, for the first page, goes by the browser's location.

## Routing

The server routes by the Next.js App Router's file conventions in `app/`: `page.tsx` files, with segment files per folder. `RouteTable.Build` (C#) implements them. `renderDocument` in `netjes/testing` keeps a copy of the segment rules for tests. It matches no URL; see [The payload](#the-payload).

There is no pages router; see [ADR 0010](decisions/0010-app-router-with-csharp-layout-loaders.md). `UseNetjes` stops an app that has pages router files in a `pages/` folder (`PagesFolder`). The error names an `app/` file for each page and tells the app to map the routes in `pages/api/` as minimal API endpoints. Otherwise those files would answer 404 without a word.

Each page has a chain of segments: the folders above it with a layout, template, loading, error, not-found, forbidden or unauthorized file.

In development the route table comes from scanning `app/`, with a rescan on change (`FileSystemRouteTableProvider`). In production it comes from the keys of the Vite client manifest (`ManifestRouteTableProvider`), so routes match what was built.

Two errors stop the app:

- A `RouteConflictException` names both files in two cases. Two pages have one shape, such as `[lang]/about` and `[slug]/about`: the same pattern but for parameter names. Or one folder holds two files for one convention, such as `page.tsx` and `page.jsx`. Otherwise the file listed last would win, and the scan and the manifest list files in different orders.
- An `InvalidPageFileException` follows a file name the conventions do not allow.

The client build takes only convention files, so a route handler (`route.ts`) never reaches the manifest. The Vite plugin stops `vite build` on one itself, with the route table's message, following the same rules (tests, private folders and slots aside).

`MapPages` reads the route table, so either exception stops the app at startup in every mode. The manifest provider builds its table when it is first read, and the matcher reads the pages' endpoints on every request. Left to the first request, the exception would fail every request of the app, `/healthz` included. A rescan that finds one logs it and keeps the previous routes.

Loaders and actions are checked as they are mapped. ASP.NET Core infers how a handler binds when it first builds the endpoints, on the first request. An endpoint it cannot build would make every request of the app answer 500. A layout loader's request delegate is built on the first request of its section, so it would fail every request of the section.

So `MapPageLoader`, `MapLayoutLoader`, `MapPageAction` and `MapAction` run `RequestDelegateFactory.InferMetadata` at mapping time. They use the options the endpoint's request delegate is built with:

- the route parameters of its pattern and of the prefixes of the route groups it is mapped in, or of the layout's URL;
- no inferred body for a loader, as for a GET endpoint;
- an inferred body for an action, as for a POST endpoint.

A failure throws an `InvalidOperationException` that names the page or layout file and its URL, or the action, with minimal APIs' reason. ASP.NET Core keeps a route group's prefix to itself until it builds the endpoints, so Netjes reads it from the private fields of `RouteGroupBuilder`. When the fields are not there, the check passes no route parameter names, and minimal APIs check a `[FromRoute]` name when they build the endpoint.

`MapAction` and `MapPageAction` also refuse inputs that cannot work:

- **A `[FromForm]` input that form binding could never build**. Form binding builds a class, struct or record only through its one public constructor, never an abstract class or an interface. For a type with several constructors, a class with none or an abstract type, it binds `null` without an error. This holds for the input itself, the type of a property it fills and a list's items.
- **A DataAnnotations attribute that cannot be read**. Both read the DataAnnotations of the action's inputs, which the validation filter would otherwise read while the endpoints are built. A `[Display]` whose resource type has no such name, or an attribute whose constructor throws, stops the app and names the action, the parameter and the property. The derived types an input lists with `[JsonDerivedType]` are read too. The filter would read them on the first call that sends one.

A loader stops the app in four cases.

**A parameter minimal APIs would read from the request body**. It is a complex type that is not a registered service, has no binding attribute and does not bind itself. The message names the parameter, its type and the fixes that fit the type: `[AsParameters]`, a static `BindAsync` or, for a class, registering it as a service. An interface, an abstract type or a .NET type gets "register it as a service" first. A collection gets the array, which binds from repeated query string values.

Netjes tests each top-level parameter's type against minimal API binding on its own. For an `[AsParameters]` member it infers once more with a body allowed, which names the body's type.

**A parameter that binds but reads the request body all the same**. It is a `[FromBody]` or `[FromForm]` parameter, or a form, a file or files (`IFormCollection`, `IFormFile`, `IFormFileCollection`). It can sit at the top level or in an `[AsParameters]` type. Minimal APIs bind those on a GET endpoint too, but a navigation carries no body. The page would answer its not-found page, and a layout loader would fail every page below the layout.

Netjes reads whether a loader takes a body from the accepts metadata (`IAcceptsMetadata`) that minimal APIs add for a body or a form. Form fields and files share one entry, so the parameters are named by the attributes and types minimal APIs read from the body.

**Accepts metadata without a parameter that reads the body**. A parameter's or the result's type adds it for itself (`IEndpointParameterMetadataProvider`, `IEndpointMetadataProvider`). A layout loader is not affected, since its delegate is called while the page renders. A page loader stops the app, and the message names the parameters whose types add it, found by putting each type to minimal API binding on its own. Routing sends a request without a Content-Type to an endpoint without accepts metadata when one matches the URL. The not-found fallback matches every URL, so no navigation would reach the page.

**A .NET collection interface that binds from services**. The parameter has no binding attribute, and its type is a collection interface of values that bind from a string, such as `IEnumerable<int>`. The container supplies that interface whether or not it is registered. Minimal APIs bind it from services, as an empty collection, never from the query string. The array binds from the query string. This loader reads `?id=1&id=2`. With `IEnumerable<int> id` in its place, the app stops at startup:

```csharp
app.MapPageLoader("/notes", (int[] id, NoteStore notes) =>
    Page.Props(new NotesProps(notes.All().Where(n => id.Contains(n.Id)).ToList())));
```

Netjes asks `IServiceProviderIsService` which interfaces the container supplies unregistered, with an element type no app registers. Microsoft's container supplies `IEnumerable<T>`, and some others the list interfaces too. An interface the container does not supply on its own binds from services when it is registered (`IReadOnlyList<string>`). An `IEnumerable<T>` meant as a service needs `[FromServices]`, as the message says.

Each page becomes a `RouteEndpoint` with an ordinary ASP.NET Core template, so the matcher decides precedence:

| File segment | Template |
|---|---|
| `[slug]` | `{slug}` |
| `[...path]` | `{**path:minlength(1)}` |
| `[[...path]]` | `{**path}` |

`MapPageLoader` maps pages with a C# loader, and the file data source (`PagesEndpointDataSource`) skips them. A lowest-priority `{**path:nonfile}` endpoint renders the 404 page. Literal segments match in any case, but route values reach loaders as sent, so the output cache keys entries on the exact path. ASP.NET Core's default key upper-cases it unless `UseCaseSensitivePaths`.

The matcher also ignores one trailing slash, so each page has many URLs. `OtherSpellings`, the last middleware of `UseNetjes`, gives it one. `UseNetjes` adds it when `RedirectLiteralCase` is on or `TrailingSlash` is `Never`, and not when the app runs `netjes export`, which writes each page's file at its file's spelling. See [ADR 0039](decisions/0039-a-page-url-has-one-spelling.md).

`OtherSpellings` handles a `GET` or `HEAD` whose endpoint is a page (`PageEndpointMetadata` with a pattern) or carries `OneSpellingMetadata` (`MapSitemap`, `MapRobotsTxt`). The middleware works in these steps:

1. It walks the endpoint's `RoutePattern.PathSegments` along the decoded path and stops when nothing would change. That is most requests, and it allocates nothing. A change is a literal in another case (`RedirectLiteralCase`), or a trailing slash other than the root's under `TrailingSlash.Never`.
2. It leaves a request run again alone: Netjes's own for a failed form post, `IStatusCodeReExecuteFeature`, `IExceptionHandlerFeature`.
3. It reads the URL the client sent from `IHttpRequestFeature.RawTarget`. The target must start with `/` and, decoded as `PathString.FromUriComponent` decodes it, equal `PathBase` + `Path`, or `Path` alone under a base path from a forwarded header. That turns away rewritten and re-executed requests, normalised paths (dot segments), absolute-form targets (`http://host/path`) and TestServer, which sets no target.
4. It builds the location from the target again. The base path's segments go as sent, or as the forwarded base path, escaped. Each changed literal is replaced by its escaped content. Every other segment, a catch-all's value and the query go as sent. One trailing slash is dropped under `Never`. Built from `Path` instead, an encoded `%2541` would go out as `%41`, which the next request decodes to `A`.
5. It sends no location that a browser or a decoding client could read as another site (`//` or `/\`, as sent or decoded), or that holds a backslash, a `#`, a space, a control character or a character beyond ASCII. The request goes on instead.

A page answers through `PageRenderer.RedirectToAsync`, which gives a client navigation the redirect payload and adds no base path, since the location has it already. The other endpoints get a plain 308. The middleware runs before the output cache, authentication and the endpoint, so no redirected spelling is stored. A normalised or absolute-form target, which browsers do not send, is answered and can be stored as before.

### Missing addresses

`MapNotFoundHandler` runs in three cases:

- before a Netjes fallback renders;
- after genuine pipeline fallthrough;
- when both the page loader and its filtered result are not-found. Checking the two keeps a filter's masked denial from becoming a redirect.

For a same-origin destination, the redirect guard checks each hop:

- It compares escaped paths and queries.
- It uses `RouteProbe` to match each hop through the app's routing middleware. Each hop can match a different endpoint. Probes stop before endpoint execution, including when a short-circuit endpoint wins.
- It applies the same `LocaleRouting` and `OtherSpellings` decisions as an incoming request, or reads the redirect location from the matched root locale endpoint's metadata.
- Probes never copy the source's `Cookie` header. With locale negotiation enabled, they try each supported locale and the default, with neither a cookie nor `Accept-Language`.

If any checked chain could lead back to the source or reach eight redirects, the handler's answer is treated as a pass. See [ADR 0082](decisions/0082-not-found-handlers-run-only-after-routing-and-page-loaders.md).

### Page packages

The route table reads files from sources (`PageSource`): the app's directory and the pages folder of each page package mounted with `MapPagePackage`. See [ADR 0049](decisions/0049-page-packages-are-mounted-into-the-route-table.md).

- `RouteSources`, a singleton, holds the mounts and the overrides. Each change gives it a new version, from which both providers rebuild the table.
- `MountPrefix` parses a prefix in folder syntax and refuses what it may not hold. It gives the prefix's folder, such as `support/(desk)/help`, its URL pattern without groups, its route template and its parameters.
- `RouteTable.Build` runs `Candidates` once per source, with the prefix's folders in front of the source's. Every step keyed by folder then works on the merged tree. A segment is a merged folder such as `app/help/(center)`. Its files can come from two sources, and a page's chain mixes them.
- With a `PagePackagePlacement`, `RouteTable.Place` gives each of the source's files its folders. A page goes under the prefix whose paths hold it. Any other file goes under each prefix that has a page in or below its folder, and at the outer one alone when one prefix is inside the other and the folder is around all its pages. One layout file is then two segments with one loader registration, and `LayoutLoaderRegistry` gives both its convention lists. With one prefix inside the other, a folder of the outer one's pages can have the path of a folder of the inner one's. There a `.` in the segment's id, which no file's path has, keeps the two apart, as in `app/desk/./work`, and the app's files of that folder are in both. `RouteSegment.Folder` is the path without it, which messages and lookups use. Where both have the same files, they are one segment with the folder's own id. The browser's `routedFiles` in `segments.ts` follows the same rule for the loading guess and `renderDocument`. `PlacementComparisonTests` compares the two over generated apps. See [ADR 0089](decisions/0089-a-page-package-can-have-some-of-its-pages-at-a-second-prefix.md).
- A file keeps its id, which starts with its source's prefix: `app/`, or the npm name and the pages folder, as in `@acme/help-center/app/`. Its key in the page module map is `/` plus the id, which the client and server entries look up.

Conflicts throw while the table is built when they are within one source, between two packages' pages, or between two sources' segment files in one folder. An app page and a package page of one shape go to `PendingConflicts` instead.

- `.Override` resolves one by putting the app's file in the package's route. `PageRoute.Overrides` names the package's file.
- `MapPages()` throws what is left.
- `RequireRoute` and `MapLayoutLoader` throw the conflict of the URL they look up. So an app loader for a contested page gets the conflict, not an ownership error.

In development and in the commands, `FileSystemRouteTableProvider` finds a package by walking `node_modules` up from the app's root. It reads the package's `package.json` by the Vite plugin's rules and scans its pages folder at its real path.

In production, `ManifestRouteTableProvider` reads the app's pages from the manifest. It reads each package's pages from the build record, `dist/client/.vite/netjes.json`, which the client build writes when `netjes({ packages })` lists any package.

The record holds each package's name, version, `peerDependencies.netjes`, pages folder and NuGet name, and the manifest key of each of its files by id. A linked package's manifest key is a path relative to the app, such as `../help-center/app/page.tsx`, which names no package. Production has no `node_modules` to read a version from. So the record is the one place that says both.

- `ViteManifest` maps the ids to manifest keys for `AssetsFor`. An id without a key stops startup.
- Like the manifest, the record is never served and never exported.

`PagePackageVersions` runs the version checks before the scan. The npm half must be there. Its version must equal the C# half's, which is the assembly's informational version without the `+` suffix. The running Netjes must be in its peer range. About sixty lines of our own code read npm's range rules. They share their cases with the CLI's `satisfies` (`packages/netjes/test/fixtures/version-ranges.json`). See [ADR 0052](decisions/0052-a-page-package-whose-versions-do-not-fit-stops-the-app.md).

`PagePackageBuilder` wraps `MapGroup(mount.Template)` on the app and exposes that group's data sources. A minimal API endpoint mapped on it lands below the mount, with the mount's conventions. A placement adds a second group with the same conventions. `GroupFor(path)` picks between them, and a convention on each group refuses an endpoint whose path the other prefix has. Each endpoint's `PagePackageEndpointMetadata` names its prefix, which typegen takes off its route.

Netjes's own extensions recognise the builder:

- `MapPageLoader` and `MapPageAction` map on the app at the page's own template, which holds the mount's URL. They read the mount's conventions when the endpoint is built. On the group, the mount's own page would answer at `/help/` and not at `/help`.
- `MapLayoutLoader` resolves a folder in the package.
- `MapAction` maps on the app at `/_netjes/actions/{name}`, with the mount's conventions.
- Each refuses a page or layout of another source, as the app's own extensions refuse the package's.

`PagesEndpointDataSource` gives the builder's conventions to a package's file pages after the layout conventions and before `MapPages()`'s. `WithLayoutConventions` looks a page's route up when its convention runs, not when the page is mapped. So an app loader mapped before a mount still gets the conventions of a package's layout loader above it.

The fallback endpoint stays one, with `Order = int.MaxValue`. It carries no layout loader's authorization, no mount's conventions and none of `MapPages()`'s. A `RequireAuthorization()` on it would challenge every unknown URL.

A mount can give its not-found conventions of its own with `PagePackageBuilder.ConfigureNotFound`. Then `PagesEndpointDataSource` adds an endpoint of the same order at the mount's route template with a catch-all, `/help/{**not-found:nonfile}`. That endpoint carries those conventions alone and renders as the fallback does. Route precedence ranks it ahead of the fallback, and a mount inside another ahead of the outer one. See [ADR 0060](decisions/0060-the-not-found-below-a-mount-takes-conventions-of-its-own.md).

A 404 can have a URL below a mount that the request's page does not reach, because the fallback took the URL or an app catch-all returned `Page.NotFound()`. `PageRenderer` then renders on the chain of folders down to the deepest such mount (`RouteTable.SegmentsAt`), with the prefix's values in the route values. First it authorizes each layout loader on that chain, and each folder that holds a package's files under that package's mount's conventions.

A layout loader is judged as the pages in its folder would be, on two probes. The visitor must pass both.

1. The first carries what every page there carries, a page with a loader too: the conventions of the layout loaders down to it, and the mount's. These refuse nobody when they ask for no authorization.
2. The second adds `MapPages()`'s (`PagesEndpointDataSource.PageConventions`), as a file page carries them. It runs under the fallback policy when none of them asks for authorization.

`ConventionAuthorization` evaluates each probe as the authorization middleware would for an endpoint carrying those conventions, `AllowAnonymous()`, the fallback policy and `IAuthorizationRequirementData` requirements included. It uses the app's `IPolicyEvaluator`, which authenticates the schemes a policy names. Where the authentication middleware has not run for the request, it evaluates against the user the default scheme signs in. See [ADR 0054](decisions/0054-layout-loaders-around-404-and-error-pages-are-judged-as-the-middleware-judges-their-pages.md).

From the first layout loader the user fails, nothing loads and the nearest not-found above renders. The loaders that do load run for the user a page in the deepest folder the visitor passed would have:

- `PageRenderer.AuthorizeChainAsync` builds one policy from the conventions the visitor passed: the layout loaders', the mounts', and `MapPages()`'s once a layout loader was judged with them.
- `ConventionAuthorization.AuthenticateAsync` hands the policy to the policy evaluator. The evaluator puts the user the policy's schemes authenticate on the request for the rest of it, as the authorization middleware does for a page.
- So the segment keys and the antiforgery token name that user too. See [ADR 0059](decisions/0059-a-not-founds-layout-loaders-run-for-the-user-their-policies-sign-in.md).
- A policy that names no scheme leaves the request's user.

Outside every mount, the root chain that a boundary renders on for an endpoint that serves no page is authorized the same way. Those endpoints are the fallback's 404, the status and error pages of the fallback and of a server action, and a minimal API's `Page.NotFound()`. The chain is cut above the first segment the user fails, loads for the user its policies authenticate, and keeps the status it had. See [ADR 0053](decisions/0053-an-unknown-url-stays-a-404-and-runs-only-the-layout-loaders-the-visitor-may-see.md).

A page's chain is authorized the same way in two cases:

- for its 401 or 403 page;
- for its not-found, status and error pages, when its own endpoint, evaluated the same way, refuses the user.

`PageErrorMiddleware` runs ahead of the app's `UseAuthorization()`. So these render before or instead of the middleware's answer:

- a status or an exception from a middleware in between, such as its own 413 for a body over the limit;
- the 404 `UseNetjesLocalization` answers for an unsupported locale;
- a refusal an app answers with an empty 404.

A page whose route reaches a mount stops at the package's first folder in the same way when the mount's conventions refuse the user. A layout loader mapped through the mount carries only its own conventions, so it never runs for that user.

### Two watchers in development

In development two watchers follow `app/`, independently.

- .NET's watcher (`FileSystemRouteTableProvider`) rescans as soon as a file changes. It also watches the pages folder of each mounted page package, with a `PhysicalFileProvider` of its own on the folder's real path. A watcher on a path through a workspace link can miss changes. A change in any watched folder rescans every source.
- Vite builds the page module map again once its watcher reports a page file added or removed. The map is `virtual:netjes/pages`, which the server entry and the client entry import. It is an `import.meta.glob` of the app's convention files plus one `import()` of each page package's files by its real path. The plugin adds the folders of each package outside `node_modules`, linked by a workspace, to that watcher. It lists a package's files again whenever it builds the map.

Vite's watcher falls short in three ways:

- It reports a new file a few milliseconds after it is written, hundreds on a loaded machine.
- It can miss a file. It reads a new folder before it starts watching it, so a file created in between is not reported until something else in that folder changes, such as the file being saved again.
- It never watches some folders, such as `test-results/`.

Until Vite next builds the map, for this file or another, the server entry the sidecar evaluated holds the old map. It cannot load a page .NET already routes.

In development, a render that fails with `MissingModuleError` asks the Vite plugin to build the map again from the files on disk, for the server and the browser. It then runs once more. A file still missing after that scan, outside `app/` or deleted since, fails.

A deleted page file works the other way. .NET stops routing it when its rescan runs. Until then a request for it renders the copy Vite still holds, or fails once Vite has dropped it. That window is short with .NET's default watcher. With `DOTNET_USE_POLLING_FILE_WATCHER`, which the development Docker images set, .NET polls every four seconds. In production the routes and the module map come from one build and nothing is scanned again, so the sidecar fails at once.

### Route warnings

`RouteDiagnostics` checks the routes once the app has started, in every mode, and logs a warning for each finding. The routes command puts the warnings in its report (`warnings`) instead, and the CLI prints them after the table.

- A failing check is logged and skipped, and never stops the app.
- The checks see the routes as they are at startup. Pages added while a development server runs are checked on its next start.
- No option turns the checks off. The warnings go to the `Netjes.Routing.RouteDiagnostics` logger, whose log level hides them.

There are five checks, and three more for page packages. [ADR 0015](decisions/0015-route-warnings-name-what-is-likely-wrong.md) says why only these, and only when likely wrong. [ADR 0029](decisions/0029-an-endpoint-that-ties-with-a-page-is-a-route-warning.md) covers endpoints next to pages. The [routing guide](guides/routing.md) says what each check reports and how to silence it.

**Loader parameters.** The check reuses the binding minimal APIs inferred instead of repeating their type rules. For a page loader it reads the `IParameterBindingMetadata` on its GET endpoint. For a layout loader it calls `RequestDelegateFactory.InferMetadata` with the options of the loader's own request delegate. That delegate's route parameters are those of its segment's URL.

The check applies minimal APIs' order: binding attributes, then types that bind themselves (`BindAsync`), then strings and `TryParse` types. Those take the route value when the pattern has a parameter of that name in any case, and the query string otherwise. Arrays of them count as query parameters, because page loaders are GET endpoints and layout loaders are built without an inferred body, as those are.

A top-level query-string parameter is a warning when some route parameter is bound by neither the loader nor a layout loader of a segment above it. An `[AsParameters]` member that binds it counts, but members are never named themselves. The layout loaders above a page are those of its segments, the page's own folder included. For a layout loader, they are those of the folders above its own.

- When some query parameters have a near name of an unbound route parameter, each gets a warning naming that pair. A near name is a Levenshtein distance of two or less, ignoring case.
- Otherwise the loader gets one warning listing every query parameter and every unbound route parameter.
- A layout loader's top-level query parameter gets its own warning when its name, in any case, is a route parameter of a page below the layout but not of the layout's URL. The warning names the first such page in pattern order. The parameter is taken to be meant for that route value, so the warning about the layout's own unbound route parameters leaves it out.

A loader whose binding minimal APIs refuse never reaches this check, because mapping one stops the app (above).

**Overlapping pages.** Every pair of pages is compared on its file pattern, matched as ASP.NET Core matches templates. Literals match in any case, `[x]` matches one segment, `[...x]` one or more with `minlength(1)` and `[[...x]]` any number.

The winner of an overlapping pair is the endpoint with the lower order, then the lower `RoutePattern.InboundPrecedence`, as in the matcher.

A pair is left out when the winner matches only URLs the other matches too, and the first segment where they differ is a literal in the winner. Examples: `/blog/new` and `/blog/[slug]`, `/about` and `/[...slug]`. A static segment carving an exception out of a dynamic one is the convention.

Everything else that overlaps is a warning:

- a parameter next to a catch-all (`/[id]` and `/[...rest]`);
- a page next to an optional catch-all of its own URL (`/docs` and `/docs/[[...slug]]`);
- different parameter names at one position (`/[lang]/about` and `/[slug]/[page]`);
- literals in different places (`/en/[slug]` and `/[lang]/about`).

The literal exception holds only when both pages come from one source, the app or one page package. An override counts as the package's. Otherwise a package update that adds `settings/page.tsx` would take `/help/settings` from the app's `app/help/[section]/page.tsx` without a word, and the reverse.

**Endpoints that tie with pages.** The check compares the endpoints of each page with every endpoint that has no `PageEndpointMetadata`, Netjes's own included. It compares what the matcher ranks the endpoints of a URL by. A page's endpoints are the one that answers GET and HEAD and the page action's POST (`PageEndpointMetadata` with a pattern). The not-found fallback and the server actions carry `PageEndpointMetadata` without a pattern, so they are on neither side.

A pair is a warning when all of these hold:

- an HTTP method in common, ignoring case;
- the same `Order` and the same `RoutePattern.InboundPrecedence`;
- the same literal wherever both have one, in any case;
- a host in common, or none on either (`IHostMetadata.Hosts`), compared as written because the host policy keeps hosts that differ only in case apart;
- accepted content types listed by both or by neither (`IAcceptsMetadata.ContentTypes`).

For a request without a Content-Type, the matcher keeps every endpoint of the URL when none takes every content type. It ranks endpoints only by whether they list some, so two that both do tie for it whatever they list.

An endpoint without HTTP methods ranks after any with them, so it never ties with a page. Endpoints whose `ISuppressMatchingMetadata` suppresses matching are left out, because the matcher skips them.

One precedence means one number of segments and one kind of segment at each position. So the literals are compared position by position in the built endpoints' `PathSegments`, where a route group's prefix counts. A parameter with a required value (`RoutePattern.RequiredValues`) is the literal the matcher takes it for. Route constraints are not compared. A page's own are a catch-all's `minlength(1)` and those of a route group's prefix.

Each tie is one warning. It names the endpoint's methods and `RawText`, the page file or its action, and the page's pattern. When a route group adds to the pattern, it names the route as mapped.

**Form inputs.** The check covers each server action (`ServerActionMetadata`) and page action (a page's POST endpoint). It looks at their `[FromForm]` parameters that form binding builds from fields (`EmptyFormInputs.IsFormObject`). When the type has no parameterless constructor, it reads the constructor form binding uses: the only public one.

A constructor parameter of type `bool`, `bool?`, an array or any `IEnumerable<T>` except `string` is a field. A browser leaves it out of the post when nothing is checked or chosen. Form binding refuses a post that lacks any constructor parameter. So the type gets one warning naming those parameters. Text fields are not named, since a browser posts them even when empty.

**Metadata files.** An icon or manifest file warns when it sits in a folder below the root of `app/`. A social image warns when it sits in an `@slot` folder. Both warn in a mounted page package. The check reads the files, so it runs in development and the commands only.

**Page packages.** Three checks:

- `package-shell`: a mounted package with `DrawsItsOwnShell`, in an app whose own root layout has no route group layout directly below it, such as `app/(x)/layout.tsx`. Nothing can see what a layout draws, so the folders stand in for it.
- `package-unmounted`: in production, a package in the build record that no mount names.
- `package-nonce`: a mounted package with `RequiresNonce` under a `NetjesOptions.ContentSecurityPolicy` without `{nonce}` that `CspChecks` finds refusing inline scripts.

The loader check leaves out a package loader's parameters that the prefix's values would bind, which the package cannot know of.

### Parallel and intercepting routes

`@slot` folders belong to the segment of their parent folder (`RouteSegment.Slots`), not to the routes. For each request the server names the file each slot renders, in the segment's payload (`slots`). That file is the slot's page at the route's pattern below the segment, or its `default.tsx`. The client passes each one to the layout as a prop. Unlike Next.js, a slot without a match renders its default (or nothing) on client navigations as well.

Intercepting routes are `(.)`, `(..)` and `(...)` folders inside a slot. The route table records the URL pattern each intercepts (`RouteTable.InterceptsFor`), and a data payload lists them (`intercepts`). On a soft navigation whose current page sits inside the intercept's segment, the client router keeps that page, with the same key so its state survives. It renders the intercepting page in the slot, with the real page's props. Documents never intercept, so a reload shows the real page.

### Layout loaders and segment keys

Layout loaders (`MapLayoutLoader`, `LayoutLoaderRegistry`) run in the page's request, outermost first, before the page renders. Their conventions apply to every page endpoint below them. On client navigations the router sends the keys of the segments it holds (`X-Netjes-Segments`), and the server skips loaders whose key is unchanged. The server ignores a header over 2 KB, far more than a page's keys.

A key is a truncated HMAC, signed with `SegmentKeySecret`, of:

- the segment's folder;
- the build;
- the user: authentication type, name, identifier and roles;
- the route values of the segment's own URL.

Each field is written with its length, or as none, so no value can pass for the next:

- A route value with a line break (a `%0A` in the path decodes to one) cannot pass for two route values.
- A name cannot pass for a name and an identifier.
- A role with a comma cannot pass for two roles.

A layout loader binds only those route values. Its request delegate gets the segment's parameters as its route parameter names, and no inferred body, as the page's GET endpoint has none. So arrays and other simple parameters bind from the query string. A complex type binds only as a service, with `[AsParameters]`, or by itself (`BindAsync`).

`MapLayoutLoader` refuses a loader whose `[FromRoute]` names a route parameter outside the segment's URL, on a parameter or an `[AsParameters]` member. Minimal APIs would refuse it on every request. So every route value a loader can bind is in its key.

A loader that reads another route value through `HttpContext` or a self-binding type, the query string or a cookie depends on something its key does not hold. It keeps what it loaded first while the client navigates within the section. An access check it makes on that value is skipped there, so such checks belong in the page's loader. See [ADR 0010](decisions/0010-app-router-with-csharp-layout-loaders.md).

The output cache keys a payload by which of the page's layout loaders the client sent a valid key for, one character per loader (`CachedSegments`). It keys a document by its being one. It never keys by the raw header values, because anyone can make those up and the output cache's `SizeLimit` counts response bodies, not key text.

- A payload that reuses a segment is also keyed by a fingerprint of `SegmentKeySecret`: a truncated HMAC of a fixed label, never the secret. Its keys mean nothing to an instance with another secret. On a store several instances share, only those with the same secret serve it.
- Documents and full payloads reuse nothing and are shared by all instances.
- A render that reused other segments than its key says is not stored. Examples are an endpoint rendering another route's page, and a user set after the output cache ran.
- That includes a page loader's redirect for a client that holds segments. The redirect reuses none, so each such request renders.
- The key still holds the host and the query string, so production apps pin `AllowedHosts` and size the cache.

These rules hold however a page is output-cached. See [Output caching](#output-caching). A loader that returns `NotFound`/`Forbidden`/`Unauthorized`, or throws, renders the nearest boundary file above the failing segment.

The client [guesses only a loading state](decisions/0087-the-browser-guesses-a-loading-state.md) from module names. The server supplies the page module path in the payload. A prefetched or remembered page needs no new request. See [ADR 0002](decisions/0002-server-owns-routing.md).

## The payload

One JSON shape travels everywhere (`src/Netjes/Rendering/PagePayload.cs` ↔ `packages/netjes/src/payload.ts`). The server serializes it with the app's JSON options (camelCase) and escapes it to sit inside a `<script>` tag (`HtmlSafeJson`). It embeds the result in the HTML for hydration. The client parses it and does not cast it.

Every payload carries `route`, `page`, `segments`, `props`, `params`, `shared`, `status`, `url`, `version` and `renderedAt`. Optional fields include:

- `antiforgery`.
- `queries`: the TanStack Query entries seeded by `.WithQuery`.
- `localeAlternates`: the current page's URL in each supported culture, the current one included, by language tag, as paths below the base path. It adds `x-default` where the default URL is one page. A translation whose URL resolves to another page is left out. It feeds `useAlternateLocales()` and the `hreflang` tags, and exists only on a localized page that answers 200. See [ADR 0079](decisions/0079-locale-alternates-sitemaps-and-exports-follow-the-prefix-mode.md).
- `mounts`: each mounted page package's URL for the request, by npm name, each prefix value encoded as one segment, `null` where the request has none. It is left out when nothing is mounted.
- `placements`: for each package with pages at a second prefix, that prefix's URL by the same rule, and the `paths` and `except` of its `PagePackagePlacement`. Navigations, documents and the lines of a layout sent early carry it. It is left out when no package has one.

A document request also carries a `document` section with:

- `localeParameter` when the configured locale route parameter differs from `lang`. With `PrefixDefaultLocale = false`, `unprefixedLocales` lists the supported language prefixes, default first, so the browser can recognize an omitted prefix.
- `mountFolders` for instant loading with page packages. It maps npm names to folders below the app directory when a prefix contains groups or parameters. An empty map means all mount URLs give their folders directly. Without the map, the browser skips the guess for a document with mounts. `placementFolders` is the same map for the second prefixes in `placements`.
- the assets;
- the error page;
- the image optimiser's path and widths;
- `head`, the links to the app's metadata files;
- `siteUrl`, which is `NetjesOptions.SiteUrl`, the metadata base.

The head's links to the app's metadata files come from `MetadataFiles` (`src/Netjes/Rendering/MetadataFiles.cs`). See [ADR 0072](decisions/0072-metadata-files-are-served-and-linked-by-the-server.md). The files are `favicon.ico`, `icon*`, `apple-icon*` and the web app manifest, all at the root of `app/`.

- In development `MetadataFiles` reads them from `app/`. It keeps each file's content hash and its sizes (from `ImageHeader`) until the file changes.
- In production it reads them from `dist/client`, and only those named in the list the plugin writes next to the Vite manifest (`.vite/metadata-files.json`).

The server sends the links as `document.head`, under the base path, so `Document` and the client-render shell write the same links. In development `UseNetjes` serves exactly those names from `app/`, through a file provider that has nothing else. In production the build has copied them into `dist/client`.

The route tree writes the rest of the head, as [ADR 0073](decisions/0073-siteurl-is-the-metadata-base-and-every-document-has-one-viewport-tag.md) decides:

1. One viewport tag for every document, from the layouts' and the page's `export const viewport`, the theme colors and the color scheme.
2. The merged metadata, whose relative URLs resolve against `metadataBase` or `document.siteUrl` under the base path.

`Document` writes no viewport tag. The client-render shell writes the default one, which React replaces when it renders the document.

Social images use the same build inventory but travel in the route's `fileMetadata`, one entry per contributing folder, in document and navigation payloads.

- `SocialImageFiles` derives folders from the app's page routes and keeps the storage path separate from its public URL.
- The URL uses the folder's route values, a folder suffix for groups or parameterized folders, and a hash query for changed bytes.
- `UseNetjes` matches the exact public spelling before static files and keeps the build's backing files out of static serving.
- The router merges each entry after its folder's layout metadata and before the next folder, then applies the page's and loader's metadata.
- The server output cache keys pages on a fingerprint of the static images and their alt text, alongside the client build.
- Static export requests and writes the concrete image paths without copying the backing files.

See [ADR 0085](decisions/0085-social-image-ownership-follows-routing.md).

Generated social images use a separate, server-only inventory of app generator modules. Each image is an endpoint at its own URL with the owning page endpoint's authorization metadata.

- Before authorization, the cache lookup or the image loader, a routing probe checks that the concrete page URL still selects the endpoint that supplied that metadata. The probe applies the default-locale rewrite, as a page request does.
- When several generated endpoints match one PNG URL, a matcher policy keeps the candidates of the concrete page owner. App endpoints keep their routing precedence.
- Static export probes the PNG URL during preflight. A routing tie fails the preflight before any existing output is replaced. When no included endpoint is scheduled to write the card, the export fetches it.
- The app's middleware evaluates the actual image request once.
- For public output-cached images, the output cache policy runs the image loader before lookup. For uncached images, the endpoint runs it directly.
- The optional image loader supplies its own props. When it returns not found, the image answers 404 without rendering or serving cached bytes. No page or layout loader runs for the image.
- The authenticated loopback protocol describes a module via `/image-info` and rasterizes its JSX via `/image`.
- Navigation payloads reuse build-scoped descriptions.
- A failed description keeps a document or payload out of the server output cache while preserving its normal offline eligibility. The client-render fallback does not wait for missing descriptions.
- A bounded image queue keeps bursts from flooding the pool. A sidecar that cannot finish an image by the deadline exits for the supervisor to restart.
- Cached public images use the render-time tag collector and vary on the server build as well as the client build.

See [ADR 0084](decisions/0084-social-images-live-on-the-route.md).

`<html lang>` is put together from three parts, as [ADR 0068](decisions/0068-a-loader-sets-the-documents-lang.md) decides:

- the page loader's `PageMetadata.Lang` is the payload's `lang`;
- a layout loader's is its segment's `lang`;
- the root's is the `document` section's `lang`, which is the locale or `NetjesOptions.Lang`.

`documentLang` (`packages/netjes/src/lang.ts`) takes the page's, else the innermost segment's, else the payload's `locale`, else the root's. `PageRenderer.DocumentLang` does the same for the shell of the client-rendered fallback.

`Document` writes the value for the first page and keeps it. After a client navigation the router sets the attribute in a layout effect, only when the value differs from the previous page's. So an app's own value stays until the router's changes: a page whose loader gives a lang, or another locale. A page that gives none after that has the root's.

A segment the server marks reused carries no `lang`, and the router fills in the one it holds, as it fills in the props. C# checks the value against a language tag's shape when it is set, and the client checks it again when it parses the payload.

Only the server builds payloads for the app. `renderDocument` in `netjes/testing` builds one for a test's document (`packages/netjes/src/render-document.tsx`). The props come from the test. The route, page kind, status and segments come from the pages map, by the rules of `RouteTable` and `PageRenderer`:

- a segment for each folder with a segment file, route groups included;
- for a layout, the URL segments its folder covers;
- a boundary file renders inside the segments down to its own folder;
- `global-error` renders without any segments and with no route.

The rules exist in C# and in TypeScript. `packages/netjes/test/fixtures/segments/cases.json` holds cases of what the server sends. `SegmentFixtureTests` checks them against the server, and `render-document.test.tsx` against the TypeScript copy. A change to the rules on either side fails a suite until the fixture says what both send. A new kind of segment file needs a case there. See [ADR 0038](decisions/0038-netjes-testing-renders-a-pages-document.md).

An output-cached payload is served to every visitor, `shared` included. So `CachePaths` swaps in a request-cookies feature on renders the cache means to store (`CachedRenderCookies`). The first read through `Request.Cookies` (other than draft mode's) while the output cache still holds the request logs a warning once per page. The warning says the render was stored and will be served to every visitor.

In the Development environment nothing is stored, as [Output caching](#output-caching) says, and the warning says instead that outside Development the render is. Outside Development the render is stored regardless. Refusing would turn caching off for every page behind a middleware that reads a cookie on each request: cookie authentication, `UseSession()` and a cookie culture provider.

Reads of the raw `Cookie` header are not seen, so the guard is a warning, not a reason to read cookies on cached pages. `SharedProps` and loaders of cached pages must not depend on cookies. Per-visitor values belong on the client, or the page uncached.

`UseAuthentication()` placed after `UseOutputCache()` triggers the warning too, and the default policy then cannot see the user.

## Streaming

```mermaid
sequenceDiagram
  participant B as Browser
  participant A as ASP.NET Core
  participant S as Node sidecar
  B->>A: GET /blog/hello
  A->>A: loaders run, Page.Defer values keep running
  A->>S: POST /render (payload with placeholders, render id)
  S-->>A: shell (loading fallbacks) at onShellReady
  A-->>B: shell, flushed
  A->>S: POST /resolve (render id, d0, value)
  S-->>A: boundary content + <script>__netjes_d("d0", …)</script>
  A-->>B: the rest of the stream
```

`Deferred<T>` serializes as a placeholder, `{ "$netjes": "deferred", "id": "d0" }`, while `DeferredCollector` records the work. After the payload is written, `PageRenderer` waits on each value's task. The `Page.Defer(services => ...)` overload starts its work in a DI scope of its own. Each value goes to the sidecar with `POST /resolve` as it completes, for at most `StreamTimeout`.

Client navigations with deferred values get NDJSON instead: the payload line, then one line per value. See [ADR 0012](decisions/0012-streamed-documents-and-deferred-values.md).

The client entry is an `async` module. It reads the payload, the body's first element, as soon as it runs. It hydrates once the parser has passed the end of the shell, while the rest still streams. `Document` marks that point with an empty `<template id="__NETJES_SHELL_END__">` last in the body. A cached entry runs early, and hydrating half a document makes React give up and render the page a second time. See [ADR 0022](decisions/0022-hydrate-once-the-shell-is-parsed.md). React hydrates each Suspense boundary as its content arrives.

A document with a `beforeInteractive` `<Script>` has `<meta name="netjes-before-interactive">` in its head. There the entry waits for the end of the shell before it imports the page's modules. By then the parser has run the inline scripts where it met them. The entry turns the inert JSON entry of each external script, in document order, into a non-async script at the end of the head, with the nonce. Under a nonce, only an entry that carries it is turned. The entry waits until each script the browser runs has loaded or failed. See [ADR 0044](decisions/0044-before-interactive-scripts-run-before-the-pages-code.md).

A failed value travels as an error string on every path. It is:

- the third argument of its `__netjes_d` script,
- the `error` of its NDJSON line,
- the `error` that `ISsrRenderer.ResolveAsync` and `POST /resolve` carry.

With error details off, `PageRenderer` sends an empty string instead of the exception's message. The sidecar gives the render a stand-in, which the render writes into the document as an empty string again. The client rejects the value with its own stand-in: "Something went wrong", with `withheld` true. Netjes's own messages for a value that did not arrive in time or was cancelled go as they are. See [ADR 0043](decisions/0043-netjes-marks-the-errors-whose-message-it-withheld.md).

When `PageRenderer` replaced an exception's message, an error page's props carry `withheld: true`, and the client marks the error it builds from them (`serverError` in `route-tree.tsx`). An error no segment's boundary caught reaches the root error page as thrown, through the router's `ErrorFallback`.

A Suspense boundary that is ready when the shell goes out is written in place, so a browser without JavaScript shows it too. The sidecar renders with `progressiveChunkSize: Infinity` for this (`packages/netjes/src/server-render.tsx`).

React's default limit, `progressiveChunkSize`, is 12.8 kB. The shell carries the payload and, in development, the page's CSS. When the shell plus the next ready boundary pass the limit, React sends the boundary after the shell in a hidden element. An inline script reveals it. Without JavaScript, a large page then shows only its fallback, and in development so does nearly every page under a loading boundary. With no limit, a document has no fallback for a ready boundary and no reveal script.

The first byte goes out no later. A ready boundary has rendered by the time the shell is ready. The limit only decides where its bytes go in the same flush. In the sidecar's process, the first chunk of a 20 kB and a 200 kB document left at the same moment either way (medians 0.81 ms and 8.8 ms). Without the limit the document was about 1 kB smaller: no fallback, hidden element or reveal script. The benchmark app's list page (18 kB) with a `loading.tsx` had the same TTFB either way, within measurement noise.

Anything still pending when the shell goes out, such as a `Page.Defer` value or lazy code, streams after it. React's inline script reveals it, and without JavaScript the fallback stays. Crawlers (`CrawlerUserAgents`), `StreamDocuments = false` and the static export render with `waitForAll`, so every boundary is in place for them. React also holds back a boundary inside a `<ViewTransition>` that has an image until the image has loaded.

Three parts keep proxies in front of the app from holding a streamed response back. See [ADR 0080](decisions/0080-streamed-responses-tell-proxies-not-to-buffer-them-and-an-event-stream-is-never-output-cached.md).

- `StreamedResponses.Unbuffered` turns the response's buffering off and adds `X-Accel-Buffering: no`, unless the app set its own value. It covers a streamed document, an NDJSON payload with deferred values and the client-render shell with deferred values.
- A middleware at the start of `UseNetjes` registers a response-start callback for every `text/event-stream` response, whoever writes it. The callback adds the same header and `no-transform` to `Cache-Control` (`no-cache, no-transform` when it has none).
- `StreamedResponseCachePolicy` is an output-cache base policy added after the app's own. It turns lookup, storage and locking off, before the endpoint runs, for a request whose endpoint declares `text/event-stream` or whose `Accept` asks for it.

A bootstrap script in the head collects the values streamed into a document until the client entry takes over. It creates `self.__netjes_v` up front as a window property, so page markup with that id cannot stand in for it. The client entry reads only a plain object there. Each value travels as JSON text read with `JSON.parse`, like the payload and NDJSON lines, so a `"__proto__"` key stays a key on every path.

The bootstrap is inline, so a hash-based policy runs it only if `script-src` lists its hash. In this version the hash is `'sha256-FSjVV+FzmXP8KKrLKLdvst/5N/bEWSkde01XzpGKRgs='`. Apps take it from `NetjesContentSecurityPolicy.ScriptHashes` in C# or `CSP_SCRIPT_HASHES` from `netjes`. Both list the inline scripts Netjes writes with the same text into every document. The bootstrap is the only one. The [security guide](guides/security.md#hash-based) shows the policy.

The bootstrap's text is `DEFERRED_BOOTSTRAP` in `packages/netjes/src/deferred.ts`, copied character for character into `ClientRenderShell`. `CSP_SCRIPT_HASHES` is defined next to it. Changing the bootstrap, or adding an inline script of that kind, changes the hashes. Then both constants, this paragraph and the security guide change too. Tests hash the inline scripts of a rendered document (`packages/netjes/test/csp.test.ts`, `server-render.test.tsx`) and of the client-render shell (`CspTests`), and fail until they do.

No hash covers what streams after the shell. Each `__netjes_d` script carries its value, and React's Suspense reveal scripts name the boundaries of that render, so a hash-based policy blocks both.

## Server actions

`MapAction(name, ...)` maps `POST /_netjes/actions/{name}`, guarded by antiforgery and an origin check (`RejectCrossSiteCalls`). Before the delegate runs:

- **Empty inputs.** When a post has none of a `[FromForm]` class or record's fields, form binding leaves `null`. `EmptyFormInputs` replaces it with an empty one, made with the type's parameterless constructor or its only constructor with default arguments. A parameter declared nullable stays `null`. Page actions get this too.
- **Failed binding.** A value form binding cannot read, or a positional record missing one of its fields, also leaves `null`. Outside Development, binding then sets 400 and runs the filters before it skips the delegate. A response already at 400 keeps its `null` and its status.
- **Validation.** `ActionInputValidation` checks the DataAnnotations of the inputs, on properties and on record constructor parameters, then `IValidatableObject`. It answers `ServerAction.Invalid` with the errors. It works without `AddValidation()`, whose generator does not see the inputs of actions mapped this way. `ActionValidationProblems` turns that validation's problems into the same answer.

A client call refused for its token answers 400 with `X-Netjes-Antiforgery: invalid`. A post without JavaScript gets the 400 error page. `ServerActionResponses` sets the header from the request's antiforgery verdict, where every action failure is written. So the filter's rejection and form binding's own check carry it in Development and Production. The client router sends only such a call again, once, with a fresh token, because no other 400 proves the action did not run. A call whose action set or deleted a cookie answers with `X-Netjes-Cookies: changed`, described in [A client navigation](#a-client-navigation).

The client calls an action with `serverAction(name)` or `useAction`. The response carries the result or errors, an optional redirect, revalidation (output-cache tags and paths, then a page refresh) and TanStack Query updates.

Without JavaScript the form posts to the same URL. A validation failure re-executes the return page's GET pipeline in the same request. The page gets the errors and what was typed into the fields the action declares (`ActionFormFields`), sent `no-store`. See [ADR 0011](decisions/0011-server-actions-as-csharp-endpoints.md).

The echo is at most 64 KB, names included. Declared fields follow form binding's paths through the input types, such as `address.street` and `lines[0].product`. A dictionary takes any key the post chooses, which is why names count. A failed form call names the same fields, up to 64 KB of names, so the client hands back no more.

`NetjesOptions.ActionBodySizeLimit` applies after routing (`PageErrorMiddleware`) to every server action without a request size limit of its own, and only lowers the server's limit. Page actions keep the server's.

In the browser the router is the page's action client. `serverAction` calls go through it for the token, the return URL and what follows the answer. The router registers in an effect, and calls can come earlier. React commits a hydrated page in one task and runs its effects (`useEffect`) in a later one. The browser dispatches clicks that came in between, so a form submitted as the page hydrates reaches its action before the router's effect has run. A page's own effects also run before its router's.

So the router marks itself as on its way when it first renders in the browser, and calls wait for it until it registers. Two cases fail.

- A call with no router on its way fails at once with "called before the page was ready". A test that renders no `createTestApp` `Wrapper` hits this. The `Wrapper` registers its stand-in in a layout effect, ahead of any effect of the components inside it.
- A call whose router has not registered within 10 seconds fails then. That happens when React threw its render away.

The router keys the page's history entry and starts listening for back, forward and scrolling in a layout effect, in the commit itself. So a fragment link followed in that gap gets an entry to return to. Links, `router.push`, `router.refresh` and page action forms reach the router directly, with no wait.

Once it has registered, the router puts `data-netjes-hydrated` on `<html>`, in a passive effect declared after the registration's, and takes it off if it unmounts. It is the public sign that the client router runs in the document. End-to-end tests wait for it before they click:

```ts
await page.locator('html[data-netjes-hydrated]').waitFor({ state: 'attached' });
```

React runs a commit's layout effects before its passive effects, and one component's effects in declaration order. So the mark never shows while calls still wait for the router. In an app with a `loading.tsx`, React hydrates each layout and the page in a pass of its own, after the router's effects. Each of them (`Branch` in `route-tree.tsx`) tells the router that it is still to hydrate, and then that it has, or that an error page took its place. The mark waits until none is left. The history entry's key is no such sign. The browser keeps an entry's state across a reload, so the key is there before any script of the page has run. See [ADR 0025](decisions/0025-a-mark-on-html-says-the-client-router-runs.md). The mark does not wait for Suspense boundaries, which React hydrates in later passes of their own, and at once when a click lands on one first.

A no-JavaScript re-execution (`ReExecute`) starts at `UseNetjes`'s routing, so static files and middleware registered before `UseNetjes` do not run for it. It goes on only to a page endpoint. `/` renders instead in two cases: the return path routes to something other than a page, or a short-circuit endpoint may answer it, which routing would run itself. When `/` is no page either, the error page answers with 422.

`MapPageAction` posts go to a page's own URL. They pass the same antiforgery, origin, cookie, empty-input and validation filters, and the same `AddValidation()` conversion (`ActionValidationProblems`). A failure is the same `ServerAction.Invalid` result.

On a page action's endpoint (`PageActionMetadata`), that result re-executes the GET pipeline of the post's own path and query string, as the server read them. This holds for every post, the client router's too, because the router shows a page action's answer as a page. It gets the page payload from the page's loader, with the failure in `actionState`. A server action's `actionState` names the action, and a page action's names the page's pattern. `usePageActionState()` reads it there. See [ADR 0020](decisions/0020-page-actions-check-their-inputs-like-server-actions.md). Otherwise the delegate returns `Page.Props` with its own errors, or a redirect.

`actionState` carries its status, 422 after a failed validation.

A rate limiter refuses a post before the endpoint's filters run. Use `Page.TooManyRequests` as the limiter's `OnRejected`. It works in three steps:

1. It makes the origin and token checks the filters would (`IsCrossSite`, `HasValidAntiforgeryTokenAsync`).
2. A post that passes takes the path of a failed validation (`ServerActionResult.RefuseAsync`), with status 429 and the limiter's message under `""`.
3. Before it re-executes, it sets the status back to 200. The limiter has set its rejection status, and the page's loader, a minimal API handler, does not run under an error status.

A script's call to a server action gets a failure with the message instead. Every other request gets an empty 429. See [ADR 0063](decisions/0063-a-sign-in-redirect-and-a-rate-limit-answer-as-netjes-pages-do.md).

`Page.RedirectToSignIn`, for an authentication event such as `OnRedirectToLogin`, runs a `PageResult` redirect: a 307 or 303 for a document, a redirect payload for a data request. The return URL is the request's path and query, without the base path, which the redirect adds back. A request below `/_netjes` gets an empty 401, which `PageErrorMiddleware` turns into an action failure or the 401 page.

## Server state

The router wraps every page in a shell, by default the TanStack Query shell (`packages/netjes/src/query.tsx`, provided through the plugin's `virtual:netjes/query` module). `netjes({ query: false })` drops it. The shell owns the `QueryClient`. The server makes one per render, with `gcTime` set to infinity so a long-lived sidecar keeps no timers. The browser makes one per page load. It hydrates each payload's `queries` with `HydrationBoundary`.

Component tests get their `QueryClient` from `createTestApp` (`packages/netjes/src/testing.tsx`), with the same defaults. Under Vitest the plugin:

- sets `provide['netjes:query']` to the `query` option's `defaultOptions`: `{}` when there are none, nothing with `query: false`.
- adds a setup file of its own (`src/testing-vitest.ts`) after the app's setup files. The setup file reads the value with `inject()` and keeps it under a global symbol, which the harness reads. A global is needed because the setup file and the tests' imports of `netjes/testing` need not share module instances.

The harness merges its own `retryDelay: 0` and, for queries, `gcTime: Infinity` over the app's defaults, and the test's `defaultOptions` over those. Failed queries retry as often as in the browser, without the waits. See [ADR 0028](decisions/0028-test-harness-starts-from-the-apps-query-defaults.md). The same setup file defines a `jest` global while Vitest's timers are fake, through which Testing Library moves them on. See [ADR 0027](decisions/0027-testing-library-advances-vitest-fake-timers.md).

A server action call or form post that sets or deletes a cookie sends `X-Netjes-Cookies: changed`, described in [A client navigation](#a-client-navigation). The browser then clears its client through `onCookiesChanged` on the internal router, which the app's other tabs call too, on the router's message. It clears every query and mutation, seeded ones too, since a seed came from a page rendered for the previous user. See [ADR 0014](decisions/0014-signing-in-or-out-clears-what-back-shows.md).

The page loads again right after and seeds its own. The action's own `.WithQuery` entries apply after the clear. A mounted `useQuery` moves to the emptied cache when its component renders again, which the reloaded page triggers. A memoized component whose props did not change keeps its last result until it renders or refetches.

Seeded entries carry server timestamps. The client moves them onto the browser's clock before hydrating:

- For the first document, by the offset from the payload's `renderedAt`. The browser then judges the data as fresh as the server did, so hydration matches.
- For navigations, by the offset from the `X-Netjes-Now` header. `UseNetjes` adds it outside output caching, so it is current even for a cached payload.

So an older payload, such as an output-cached page or a back navigation, does not replace data the browser fetched or set since. The exception is the first document of an output-cached page, whose data counts as fresh from when it arrives. See [ADR 0005](decisions/0005-a-small-default-stack.md).

## Generated types

```mermaid
flowchart LR
  endpoints[Endpoint metadata<br/>PageResult&lt;T&gt;, Produces, Accepts, FromForm,<br/>route patterns, parameter binding] --> generator[TypeScriptGenerator]
  shared[UseSharedProps&lt;T&gt;] --> generator
  table[RouteTable] --> generator
  json[App JsonOptions<br/>JsonTypeInfo contracts] --> zod[ZodSchemas] --> generator
  generator --> file[(generated/netjes.ts)]
```

Once the host has started, `TypeGenHostedService` asks `TypeScriptGenerator` for the file, because endpoint data sources exist only after the request pipeline is built. In development mode it rewrites `NetjesOptions.TypesFile` when the content changed. It also runs a CLI command (`NETJES_COMMAND=generate|routes`). For a command the Node sidecar does not start, and routes come from the page files rather than a build manifest.

`ZodSchemas` walks each type's System.Text.Json contract:

- Named types become `export const` declarations in dependency order.
- Recursive references become zod getters.
- `[JsonDerivedType]` hierarchies become (discriminated) unions. A concrete base, or a derived type that is polymorphic itself, is written inline as its own object plus the discriminator.
- Number handling, set on the property, the class or the options, decides where numbers are coerced from strings. `WriteAsString` covers collection items too, and `AllowNamedFloatingPointLiterals` the `"NaN"` and `"Infinity"` strings.
- A C# type's schema never takes a name the generated file declares, imports or takes from the global scope (`Record`, `FormData`, `Number`).

`Netjes.Href`, whose converter writes it as a string, becomes the file's own `Href` schema, which checks a root-relative URL against `routePatterns`. The file declares `routePatterns`, `isHref` and `Href` right after its imports, because a schema that uses `Href` reads it while the module loads. The route types and `route()` come at the end. See [ADR 0040](decisions/0040-links-from-csharp-are-a-href-type.md).

Server action inputs are typed by what System.Text.Json reads: computed properties are left out, and nullable and defaulted ones are optional. Where that differs from what the type writes, a module-local `actionInputs` map holds the type. Anonymous results use `actionResults`. Actions without a result or an input are `void`. See [ADR 0006](decisions/0006-types-and-zod-from-csharp-contracts.md).

`EndpointUrls` writes `EndpointParams` and `endpointUrl()` for the endpoints `AppEndpoints` counts as the app's own. Such an endpoint names an HTTP method. It is not a page, page action, server action, fallback, static asset, MVC conventional route or endpoint Netjes marks as its own.

Each entry holds the route parameters from the `RoutePattern`, typed from the `IParameterBindingMetadata` that binds them, then the query keys `LoaderBinding.UrlSource` finds. They are TypeScript types of what binding accepts, not zod, because the browser writes these values. Each template is normalized from the pattern's segments, and `buildEndpointUrl` fills it in the browser. See [ADR 0045](decisions/0045-typed-urls-for-the-apps-endpoints.md).

A `POST` endpoint that is not a JSON endpoint has a key when its accepts metadata lists a form content type (`[FromForm]`, `IFormFile`, `IFormCollection`), so a `<Form>` can post to a download by its typed URL. See [ADR 0062](decisions/0062-endpointurl-has-a-key-for-a-post-endpoint-that-reads-a-form.md).

A page package adds exports of its own through `AddTypeScriptExport` on its mount. `TypeGenRegistry` holds them with the package as owner and checks each as it is added:

- the identifier is no reserved word and no name of the file;
- there is one owner per export;
- there is one entry per key;
- slot types have values.

Each export is written in the app's file and in the package's, with its keys and slot names quoted and in ordinal order. Its name is taken in both files, so a C# type of that name gets another. In the app's file its types yield (`ZodSchemas.AddYielding`). The app's own types are named first, as they are without the package. A type of the export's named like one of them gets another name.

With page packages mounted, `TypeScriptGenerator` writes two kinds of file. See [ADR 0051](decisions/0051-a-page-package-has-a-generated-file-of-its-own.md). The app's file routes every page, the packages' at their merged patterns with the prefix's parameters first. Its maps hold only the endpoints that are the app's own. The marker a mount puts on the endpoints mapped through it (`PagePackageEndpointMetadata`) tells them apart from a package's. With nothing mounted, the file is the same text as before, which the golden files and `TemplateTypesTests` hold it to.

For each mount with `.WriteTypes(path)`, `TypeGenHostedService` writes a package's file in package mode, or compares it with `--check`. The text is independent of where the package is mounted:

- The endpoints are those mapped through that mount, keyed by the pattern below the mount (`MountPrefix.Below`).
- Layouts are keyed by the folder in the package.
- Endpoint routes come without the group's prefix.
- Routes come below the mount, without the prefix's parameters.

Package mode writes no `declare module 'netjes'`. Its `isHref` calls `isHrefShape`, and `sharedProps` is `z.unknown()`. It also writes the components of `mounted<MountHref>(name)`, whose names it reserves in that mode only. Each set of schemas gets the names its file reserves, so a package never renames anything in the app's file.

In the browser and the sidecar, `mounted(name)` (`packages/netjes/src/mounted.tsx`) reads `mounts[name]` from the payload of the view being rendered, through the router's context. Concurrent server renders of two tenants stay apart that way. It puts the mount in front of each href below it and hands the result to the core `Link`, `Form` and router, which add the base path. On the server:

- `PagePackageMount.Url` builds the same URL from the request's route values.
- `PagePackageMount.Render` renders a page of the package from any endpoint by its pattern below the mount, which it puts in front of the mounted prefix for `Page.Render`.
- `PagePackageMount.ForTests` and `PagePackageMounts.ForTests` make a mount and the list of mounts without an app, for a package's own tests.

The CLI asks the app for these instead of reading the C# sources. `NetjesContext` reads `NETJES_COMMAND`, `NETJES_OUTPUT` and `NETJES_CHECK` from the process environment only, so configuration cannot put an app in command mode. See [ADR 0007](decisions/0007-a-node-cli-that-asks-the-app.md).

## Static export

`NETJES_COMMAND=export` runs the production build with the sidecar and writes the app as static files. Once the host has started, `StaticExportService` plans and checks the files. User-facing rules: [static export](guides/static-export.md).

**The plan.** It plans pages from the route table and endpoint metadata: `StaticParamsMetadata`, `ExcludeFromExportMetadata`, page actions and authorization. It also plans every endpoint that is no page, carries `IncludeInExportMetadata` and has no `ExcludeFromExportMetadata`. `.IncludeInExport()` sets the first, and `MapSitemap` and `MapRobotsTxt` add it. Such an endpoint is written at the URL that the literal segments of its route pattern make.

**Refusals.** The export stops before it writes anything when:

- a page needs a server;
- two files would collide, or one would need a directory where another is a file. The files are the `.netjes-export` marker, `404.html`, each page's `index.html` and the endpoint files. Output paths are compared case-insensitively, NFC-normalised and without trailing dots and spaces, so the result is the same on every file system;
- a path segment of any of those files is a Windows device name;
- the output folder is not inside `NetjesContext.Root` (`Netjes:Root`), overlaps a folder the app needs, or is neither empty nor a previous export (`OutputProblems`);
- an included endpoint answers no `GET`, has route parameters, has a segment that is no safe file name or no file extension, or requires authorization;
- an included endpoint has a path that a file of `dist/client` has too, because `UseNetjes` serves the client build ahead of routing.

The app decides on the output folder, because only it knows its root and the folders it needs. The CLI repeats the first folder check against the folder it builds in (its real path on macOS and Linux, which is the app's working directory there). A folder outside the app then fails before the build, not after it. With `--no-build` the CLI leaves the check to the app.

**Warnings.** When nothing is refused, the export logs these:

- In `Netjes.Export.QueryString`: one warning for each page loader of a page it writes, each layout loader above one, and each included endpoint that reads the query string. The export requests every URL without one, and a static host serves the file for any. The page is still written. See [ADR 0041](decisions/0041-the-export-warns-about-loaders-that-read-the-query-string.md).
- A loader that requires a value (`LoaderBinding.RequiresAValue`: no default value, a type that is not nullable, no array) does not run without one. The warning names those keys and says that the export fails on the page.
- In `Netjes.Export.StaticExportService`: a loopback site URL on `MapSitemap` or `MapRobotsTxt` (`SiteUrlMetadata`).

Whether a parameter reads the query string follows the binding that minimal APIs inferred (`LoaderBinding.QueryKeyOf`, over the page endpoint's `IParameterBindingMetadata` and the binding inferred for the layout loader).

**Requests.** The service sets `ExportPlan.Pages` before its first request. In an export, `MapSitemap` lists those pages instead of the route table's public pages, so the sitemap names only pages with a file. See [ADR 0046](decisions/0046-the-export-writes-the-get-endpoints-marked-includeinexport.md). Then the service requests each URL over HTTP from the app's own address. That is the pipeline a visitor hits, under the base path the client was built for. The plugin writes that path to `dist/client/.vite/base-path.json`, so `UsePathBase` sees it and every URL the app writes carries it, as when served.

The export writes the HTML of each page, the 404 page and a copy of `dist/client`. After them it writes the body of each included endpoint's 200 answer to a `GET`, as bytes. Any other answer fails the export.

A redirect becomes a meta-refresh page only when the response carries the renderer's `X-Netjes-Export-Redirect` marker. Only a loader's `Page.Redirect` or `Page.LocalRedirect` sets it. The renderer leaves the antiforgery token out of the payload in this mode.

**Streaming.** The export renders every document complete, as for a crawler (`waitForAll`), because a file gains nothing from streaming. A streamed file would keep the fallback of each `Page.Defer` value that arrived after the shell went out, and hide the content until React's inline script reveals it. A browser without JavaScript never runs that script, and a static host's hash-based policy blocks it.

The values still follow as `__netjes_d` scripts, as for a crawler, so the client can hydrate what they rendered. In an exported file those scripts are fixed text, so a static host's policy can list their hashes. A policy that blocks them leaves the content showing on load, but the boundary never hydrates. The value never reaches the client. The first render that reaches the boundary (a state change above it) replaces the server HTML with the fallback, and the fallback stays.

A value that fails or misses `StreamTimeout` is written as React writes any boundary that failed on the server: its fallback is marked for the client to render. Once JavaScript runs, the nearest error boundary takes over. The export logs a warning and does not fail.

**Page packages.** A mounted page package's pages are planned like the app's, with the mount's conventions on their endpoints. `.ExcludeFromExport()` on the mount puts `ExcludeFromExportMetadata` on them. The build record, like the manifest, is not copied.

## Images

`<Image>` builds its `srcset` from the widths in `document.images`, which the server sends with the first document. Every candidate points at `/_netjes/image?url&w&q&ar`, a minimal API endpoint that `MapPages()` adds for `GET` and `HEAD` (`src/Netjes/Images/ImageEndpoint.cs`).

The endpoint accepts one spelling of a request:

- Only configured widths, qualities and aspects, in canonical form.
- No other spelling of a local path (`.`, `..`, empty segments, backslashes) or of its own path.
- A remote URL is keyed as it is fetched: host lower-cased, no default port, no dot segments or fragment.

So the only duplicate entries for one image are a `GET` and a `HEAD`. The output cache keys by method too, so the first `HEAD` processes the image once more, within the same widths, qualities and slots.

**Local files.** Once a local file is found, `LocalImageFiles` compares each segment ordinally with the name its directory stores, hidden entries included. A spelling that only a case-insensitive file system resolves is refused too: `/img/HERO.png` on Windows and macOS, and on Windows an 8.3 short name or a segment with a trailing dot or space.

`LocalImageFiles` lists those directories the first time a path is asked for, then remembers the path, up to 4096 paths before it starts over. A refused spelling is never remembered, so every entry is a real file. A file renamed while the app runs is still served under its old spelling, where the file system still opens it that way. That lasts until the set starts over or the app restarts.

**Cache policy.** The endpoint's output-cache policy validates transforms before it looks up any image. It replaces ASP.NET Core's default policy, so an `Authorization` header or a signed-in user does not skip the cache. Entries do not vary by the request host.

- The endpoint reads local files from `public/` (the client build in production) through a `PhysicalFileProvider`, so no path escapes.
- It fetches remote images only from `Netjes:Images:RemoteHosts`, over https on the default port unless configured. Redirects are not followed. A size cap and one deadline cover the headers and the body.

**Registered sources.** A registered `IImageSource` owns its canonical, case-sensitive prefix; the longest segment match wins. See [ADR 0083](decisions/0083-image-sources-are-public-and-private-endpoints-transform-their-own-files.md).

- The source resolves public metadata under a bounded slot and deadline, before the output-cache lookup.
- The server cache key and ETag include the source namespace, resolved store partition, path, revision and processing policy, as well as the variant. Request hosts and ports do not split a store's cache entries.
- On a miss, the opener must read the exact public revision or report it missing.
- A separate pool and deadline cover stream I/O, including stream disposal, before the stream enters the processing pool. The stream slot also bounds buffered images through processing.
- The source has a dedicated service scope for lookup and read. The handler hands off the scope, the active slot and the token before it writes any body, or on a cache hit in the response-start callback. Background cleanup keeps them until outstanding I/O and disposal finish. It does not hold up request completion or the output-cache lock.
- The source's tags go through the same collection and eviction-overlap check as render-time tags.
- The processor cuts after EXIF orientation.
- The first document carries the aspect allow-list and the processor's capability, so `<Image>` can use CSS when no server cut is available.
- App endpoints for private files use the raster-only `IImageTransformer`, without the optimizer's shared cache.

**Remote fetches.** The remote fetcher's `HttpClient` connects through a `ConnectCallback`. It resolves the host and refuses non-public addresses, so an allow-listed name pointed (or rebound) at `169.254.169.254` or an internal service is never reached.

- It judges an IPv6 form that carries an IPv4 address by that address: NAT64 (`64:ff9b::/96`, or a /96 inside `64:ff9b:1::/48`), 6to4, IPv4-mapped, -compatible and -translated.
- It refuses Teredo.
- It does not recognise a network-specific NAT64 prefix or another RFC 6052 layout. That needs egress rules.
- It uses no proxy. Through one, the callback would see only the proxy's address, so an app whose egress must use a proxy cannot fetch remote images.

**Formats.** The endpoint sniffs every source (`ImageFormats`). Only PNG, JPEG, GIF, WebP and AVIF bytes, or SVG when allowed, go on, typed as what they are whatever the extension or upstream `Content-Type` said. A decoder picks its codec from the bytes.

`SkiaImageProcessor` decodes PNG, JPEG and WebP only. It refuses bytes that do not start with the declared format's signature before SkiaSharp picks a codec, and a codec that does not match the type afterwards. It refuses what it cannot decode instead of passing it through. A processor's `ImageRejectedException` answers 400 for a local or registered image and 502 for a remote one.

**Processing.** The endpoint negotiates the output format from `Accept`, and the output cache varies on that format, not the header. It hands the bytes to the registered `IImageProcessor` (pass-through by default, SkiaSharp in `src/Netjes.Images.SkiaSharp`) under `ImageSlots`.

- `MaxConcurrency` images are processed at once. Each pool lets `MaxQueue` requests wait, then answers 503.
- Local reads take a processing slot, after a matching `If-None-Match` has been answered.
- Remote fetches take slots of their own (`MaxRemoteFetches`) and keep them until the image is processed. A slow host cannot starve local images, and buffered sources stay bounded.
- The output cache shares work on a miss. If the client that started it disconnects during image preparation, the handler ends that request with an uncacheable 499. Waiting requests can then fetch the image under their own cancellation tokens and the usual slot limits.
- The response has an `ETag`, `Vary: Accept` and a sandboxing CSP. Only local files and remote images get a long-lived `Cache-Control`.

See [ADR 0008](decisions/0008-pluggable-image-processing.md).

## Output caching

`PageCachePolicy` holds Netjes's rules for output-cached pages. `AddNetjes` registers it as an output-cache base policy. It runs on every request the output cache sees and applies to every page endpoint. It also applies to the endpoints `CachePage` caches, which may be minimal APIs that return `Page.Render`. Any policy may cache the page: `CachePage`, `CacheOutput()` plain, named or built, an `[OutputCache]` attribute, conventions on `MapPages()`, or a base policy of the app. See [ADR 0016](decisions/0016-page-cache-rules-under-any-output-caching.md).

ASP.NET Core keys an entry by method, scheme, host, path and query alone. Without the rules, a stored payload would answer a document request at its URL, and a payload that reuses a layout would reach clients without it. The rules key an entry on:

- The path and query string as sent (`CachePaths`). The default key upper-cases the path and query names, sorts repeated query values and covers only the query names a policy lists. Loaders get values as sent, and the payload repeats its URL, which the client shows in the address bar.
- Whether it is a document or a payload. For a payload the key also holds which layouts the client has, and the secret's fingerprint when the payload reuses one. That is `CachedSegments`; see [Routing](#layout-loaders-and-segment-keys).
- The client build (`IAssetResolver.Version`, a hash of the Vite manifest). Instances on two builds that share a store during a rolling deploy each serve their own entries. A document names its build's assets, which the other build's instances may lack. A payload from another build makes the client load the page again.

`CachePaths` also tags each entry with its path for `RevalidatePath`: lower-cased, without the query or a trailing slash.

A base policy runs before the endpoint's own, which may set `AllowCacheLookup` and `AllowCacheStorage` again (ASP.NET Core's default policy does). So the rules only add to the key and refuse storage once the response is known.

A page rendered for a failed form post without JavaScript gets a key of its own, and nothing is stored under it. So no lookup finds the stored page in its place. The output cache holds back requests for a key while one of them renders. The separate key keeps visitors whose posts fail at once from waiting for each other. Draft requests get the same from draft mode's base policy; see [Runtime configuration, draft mode, CSP](#runtime-configuration-draft-mode-csp).

**Query keys.** `CacheQueryKeys` decides which requests of a page the rules key, not what they key on. See [ADR 0047](decisions/0047-cached-pages-name-the-query-keys-they-read.md). With its internal `CacheQueryKeysMetadata` on the endpoint, `CachePaths` reads the raw query string, because `Request.Query` drops the empty segments that make another query string.

A request with a segment that names no listed key gets:

- a key value of its own (`CacheBypass`, under `netjes-unread-query`),
- an `HttpContext.Items` flag (`CachePaths.LeavesQueryUncached`).

It gets none of the path tag, the `netjes-path` and `netjes-query` keys or the watch on cookies. A bypass reason never reuses a key of the page rules, and `CacheBypass` says so of every reason. `netjes-query` is on every keyed page request, so a value under it would be replaced by whichever rule set it last, and a check for it would match every page.

Storage is refused on the flag, never on the presence of a key. The renderer refuses it before it builds the payload, and `ServeResponseAsync` refuses it for a response no renderer wrote. The payload's URL stays as sent, and an entry is keyed on the query string as sent. So it only answers the query string it was stored for.

**Refused storage.** The renderer refuses storage itself for draft mode, a failed form post, a query string outside `CacheQueryKeys` and a client-rendered shell, before it builds the payload. It refuses storage for a document with a CSP nonce while it builds the document.

The renderer then decides on the antiforgery token. A response the output cache may still store carries none, under any policy; `CachePage` pages never do. A stored copy would hand the visitor's request token to everyone it is served to. The client fetches one from `/_netjes/antiforgery` before a post.

A page rendered by an endpoint the rules did not key is not stored, because nothing would keep its documents and payloads apart. That is an endpoint that is no page or is cached other than by `CachePage`. When the response is a 200, the one status the default policy stores, the renderer logs a warning once per endpoint.

With `UseOutputCache()` before `UseNetjes()`, the output cache runs before routing, so only base policies apply and the rules see no endpoint. Under an app's base policy no page is stored, and the warning names the order instead of `CachePage`. See [caching](guides/caching.md).

**Aborted requests.** The output cache hands a render's result, a failure included, to identical requests that waited. A request whose visitor left must not end in an exception. `PageResult.ExecuteAsync` (around the layout loaders, the render and the deferred values) and an endpoint filter on page loaders catch the `OperationCanceledException` of an aborted request. They refuse storage, because the response is cut off, and log at Debug (`PageRenderer.EndAborted`). Each waiting request then renders the page itself.

**Development.** In the Development environment no page is served from the cache or stored in it. The test is `IHostEnvironment.IsDevelopment()`, not `Netjes:Mode`. The client build in the key is the constant `development` while code is live. A stored page would outlive every edit and no longer match the modules the browser loads.

- `PageCachePolicy` still keys each page request by the rules above, and gives it a key value of its own (`CacheBypass`, under `netjes-development`, as draft mode and a failed form post get theirs). No lookup finds an entry, and the output cache's lock holds no request back.
- It refuses storage in `ServeResponseAsync` and logs once at Information, the first time.
- Storage stays allowed while the page renders. The renderer decides the antiforgery token and logs its warnings as in production. `DefaultCacheControl` sends the page `no-store, private` unless it set its own header (`RendersEachTimeInDevelopment`).
- Endpoints the rules do not key, those that are no page and that `CachePage` does not mark, are cached as anywhere. ASP.NET Core's keys and rules decide what caching does for them: see [caching](guides/caching.md#endpoints-that-are-not-pages) and [ADR 0023](decisions/0023-pages-are-not-output-cached-in-development.md).

**Cache tags.** Loaders, deferred tasks, image sources, generated social image loaders and other output-cached endpoints add tags while a response renders. They use the scoped `IPageCacheTags` service or `Page.Props(...).WithCacheTags(...)`. See [ADR 0081](decisions/0081-output-cache-tags-can-be-added-during-a-render.md). `Page.Defer(services => ...)` forwards tags from its own DI scope to the request's collector.

`UseNetjes` adapts the output-cache store from the middleware builder without replacing the app's registered store. The adapter:

- merges collected tags on the buffered write that ASP.NET Core's formatter makes for the current cache key, after every response policy has run;
- leaves direct `IOutputCacheStore` writes untouched;
- flushes buffered reads on a cache hit, even when a custom store implements `IOutputCacheStore` alone.

Render-time tags are case-sensitive, non-blank, free of control characters and at most 256 characters long. `netjes-` is reserved in any case. At most 64 distinct tags are stored per entry, without removing policy tags.

An internal per-instance overlap tracker records the current eviction version when a render starts. If any final tag was evicted before the store write begins, or the history has rolled past that render, the adapter skips storage. It releases the cache middleware's pending response, so waiting requests render anew. Eviction waits for any matching write already admitted before it evicts from the store.

### Pages kept offline

`AvailableOffline()` puts `OfflinePageMetadata` on an endpoint. Two headers tell the app's service worker what it may store and whose it is. See [ADR 0075](decisions/0075-pages-opt-in-to-offline-storage-and-the-server-marks-what-may-be-stored-and-whose-it-is.md). `Cache-Control` stays as it is, because the Cache API ignores `no-store`. It applies `Vary` only against the headers of the request a response was stored with, which a worker that stores by URL does not keep. So the worker keys documents and payloads apart itself.

- `PageRenderer.RenderAsync` sets `X-Netjes-Offline: 1` before the body for a `GET` or `HEAD` of an opted-in endpoint rendered with 200. It sets none for a draft, a boundary (`pageKind`) or a client-rendered shell. A failed form post's page has its 422 or 429 by then, and a page action's response is a `POST`. The output cache stores the header, so a cached page carries it on every hit.
- `ReusableKeys` returns no keys for an opted-in endpoint. Its layout loaders all run, its payload marks no segment `reused`, and `CachedSegments` keys every payload of it with the same mask: one entry, which works after any page.
- `OfflinePages` is a middleware that `UseNetjes` adds ahead of the static files and the output cache. While any endpoint carries the metadata (read from `EndpointDataSource` again when its change token fires), it registers a `Response.OnStarting` callback. Registered early, the callback runs after the callbacks of the endpoint and of later middleware, and after the output cache wrote a stored entry's headers.
- `CspChecks` judges the list that governs workers (`worker-src`, `child-src`, `script-src`, `default-src`) when any endpoint is opted in.

For each response the callback:

1. While the callback is registered, `RenderAsync` writes `X-Netjes-Page-Response` on every page it renders: a page or a boundary, a document or a payload. The output cache stores the header with the entry, so a hit is known as a rendered page whatever endpoint it came from, such as a `Page.Render` of a minimal API.
2. That header alone decides. The callback takes it off, so it never goes out. Without it the callback does nothing. These carry no scope: a redirect (`RedirectToAsync`, a challenge's), the client router's hand-off (`RedirectTargets`), the redirect to a URL's own spelling (`OtherSpellings`), static files and other endpoints. A worker cannot read a navigation's redirect, and a payload's redirect ends on a rendered page.
3. On a rendered page the callback removes any `X-Netjes-Offline-Scope` a stored entry may hold.
4. If the app registered authentication and `IAuthenticationFeature` is missing, the callback removes `X-Netjes-Offline` too and says nothing. The authentication middleware sets that feature first thing, so it has not run: an app's middleware ahead of it failed, or the output cache ahead of it answered.
5. Otherwise the callback sets `X-Netjes-Offline-Scope` from `HttpContext.User`, as authentication and authorization left it. It sets the header, never appends, and touches no other header: `Cache-Control` is the page's own.

The scope is:

| Visitor | Scope |
|---|---|
| No authenticated identity | `anon` |
| Authenticated | The base64url of SHA-256 over `IHostEnvironment.ApplicationName` and the identifier, cut to 22 characters |
| No identifier, or identities (or one identity's claims of that type) that disagree | `unknown`, and the callback removes `X-Netjes-Offline` |

The identifier is each authenticated identity's `ClaimTypes.NameIdentifier`, else its `sub`.

The worker itself is built by the Vite plugin, not by the .NET app. With `netjes({ serviceWorker: 'sw.ts' })`, the plugin builds that entry once more after the client build. The result is one classic script (IIFE), `dist/client/sw.js`. It is unhashed, so browsers check one URL for updates, and `__NETJES_BUILD__` holds the same build id the .NET app derives from the Vite manifest. See [ADR 0076](decisions/0076-build-service-workers-as-a-classic-script.md). The dev server builds no worker.

`registerServiceWorker()` registers the worker at `basePath + '/sw.js'`. `keepOffline()` in the page asks the worker to store pages by message. `clearOffline()` deletes the page caches by name, without the worker. The [offline guide](guides/offline.md) has the worker's rules and promises.

## Runtime configuration, draft mode, CSP

- **Payload.** The first document's payload carries what does not change between navigations: the image config, `Netjes:PublicConfig`, the CSP nonce and the web vitals endpoint. The root provides each through a context. `Netjes:PublicConfig` is a configuration section, so environments differ without a client rebuild. See [ADR 0009](decisions/0009-public-config-at-runtime.md).
- **CSP nonce.** When `NetjesOptions.ContentSecurityPolicy` contains `{nonce}`, `PageRenderer` creates a nonce per document and sets the header unless the app did.

  ```csharp
  options.ContentSecurityPolicy = "script-src 'nonce-{nonce}' 'strict-dynamic'";
  ```

  - The `Document` puts the nonce on module scripts, preloads, stylesheets, dev styles, the payload script and Vite's `csp-nonce` meta. React gets it for its inline scripts.
  - The output cache never stores a document with a nonce, whether for that policy or for one the app writes itself with `GetCspNonce()`. A stored copy would give every visitor the same readable nonce. The renderer refuses storage and warns once per output-cached page.
  - A policy without `{nonce}` gets no nonce, so its pages can be stored. Under that hash-based policy, pages must not stream. See [Streaming](#streaming).
- **CSP checks.** `ContentSecurityPolicyFor` has `CspChecks` compare the policy that goes out with what the document needs. The policy is each enforced policy in the header: the app's own, or else the option's. The checks cover:
  - the bootstrap's hashes, a nonce or inline scripts, and a nonce next to `'strict-dynamic'`;
  - a source for the module scripts;
  - in Development, where `IAssetResolver.DevServerOrigin` names the Vite dev server:
    - that origin for the scripts;
    - its HMR socket (`ws://` or `wss://` on the same host and port) in `connect-src` or `default-src`;
    - the document's nonce or `'unsafe-inline'` for the inlined styles.

  A list that holds the document's nonce is not judged, because Netjes puts that nonce on every script it writes and on the dev styles. Any other nonce, one an app makes without `GetCspNonce()`, is on none of them and turns `'unsafe-inline'` off. Such a list is judged by its other sources, and what they refuse is reported as one finding about the nonce.

  Sources are matched as browsers match them. A source that may allow what the document needs counts. For example, a host source may name the app's own host, which behind a proxy is not the request's. The renderer logs each finding once per policy text, for at most about 100 texts, and not under a command such as export. In that text each nonce counts as one value (`CspChecks.WithoutNonces`). The policy goes out as written in every mode. See [ADR 0037](decisions/0037-csp-kept-as-written-in-development-with-warnings.md).
- **zod without compiled parsers.** The client entry's first import, `zod-jitless.ts`, sets `jitless` on zod's global settings object `globalThis.__zod_globalConfig`, and creates it when no zod has loaded yet. So zod 4.4.0 and newer make no function from a string in the browser. See [ADR 0036](decisions/0036-zod-runs-without-compiled-parsers-in-the-browser.md).
  - Without it, zod tests once per document whether it may. A policy whose `script-src` (or `default-src` without one) leaves out `'unsafe-eval'` reports that test as a `script-src` violation, though zod catches the error.
  - zod reads the object whenever it makes an object schema. The page modules make their generated schemas as they load, and run only after the entry's own code.
  - In a production build, the modules the entry shares with page modules, such as React and the router, run before the entry's code. None of them makes a zod schema.
  - The module imports nothing, so the entry loads no zod. The server entry does not import it, so the sidecar keeps the compiled parsers.
- **Page packages.** A page package's pages render under the app's policy. The package adds no inline script. Its documents carry only what `ScriptHashes` covers. A package that marks itself `RequiresNonce` because its pages stream is a route warning when the option's policy has no `{nonce}` and refuses inline scripts. See [Route warnings](#route-warnings).
- **`nosniff` on every response.** `UseNetjes` starts with a middleware ahead of the static files. It registers a response-start callback that adds `X-Content-Type-Options: nosniff` unless the response has it by then.
  - Callbacks run in reverse order, so this one runs last and sees what the endpoint and later middleware set.
  - An output-cache answer gets the header once. A response that middleware ahead of `UseNetjes` writes itself does not get it.
  - With `SecurityHeaders.Enabled` false the middleware is not added. The image endpoint sets its own `nosniff` and sandboxing policy either way. See [ADR 0030](decisions/0030-security-headers-beyond-documents.md).
- **Security headers on documents.** `PageRenderer.SecurityHeaders` sets `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin` and `X-Frame-Options` on documents, each unless the app set it. Data responses get only the middleware's `nosniff`. Framing follows this table:

  | Situation | `X-Frame-Options` | `frame-ancestors` |
  |---|---|---|
  | The app sent `X-Frame-Options` | The app's | None from Netjes |
  | A policy that goes out has `frame-ancestors`, and some list has none of `'self'`, `*`, `http:`, `https:` (the scheme sources an http(s) page can match) | `DENY` | None from Netjes |
  | A policy that goes out has `frame-ancestors`, and every list has one of those | `SAMEORIGIN` | None from Netjes |
  | No policy that goes out has `frame-ancestors` | `SAMEORIGIN` | Netjes's own policy gets `'self'` |

  - Netjes adds no `frame-ancestors` next to the app's `X-Frame-Options`, because browsers obey `frame-ancestors` over `X-Frame-Options`, and a `'self'` would undo the app's `DENY`.
  - The policies that count are the app's own header, or else `NetjesOptions.ContentSecurityPolicy`. `CspDirectives` splits each value on commas into policies. Report-only policies do not count.
  - This runs before the payload is built, so before `AntiforgeryFor`. Antiforgery adds `X-Frame-Options: SAMEORIGIN` only when none is set yet, so a visitor's first document gets the same header as the rest.
  - App code that stores a token before the render (a loader, a middleware) has antiforgery add its `SAMEORIGIN` first. Netjes keeps it as the app's own.
  - In draft mode with `SecurityHeaders.DraftFrameAncestors`, `frame-ancestors` names those sites as well, and `X-Frame-Options: SAMEORIGIN` stays. Browsers obey `frame-ancestors` over it, so the CMS may frame the draft. The header keeps the draft same-origin if a middleware rewrites the policy without `frame-ancestors`.
  - The plain error page sends `SAMEORIGIN` without the sites, or the `X-Frame-Options` that the option's `frame-ancestors` implies.
  - An app's own `X-Frame-Options` or policy stays on every document but one: the error page after an exception. `PageErrorMiddleware` renders it after `Response.Clear()`, so it follows `NetjesOptions.ContentSecurityPolicy` alone.
- **Draft mode** is a Data Protection-signed cookie with an expiry (`src/Netjes/DraftMode.cs`). While it is valid, the base output-cache policy `DraftModeCachePolicy` turns lookup and storage off and gives each draft request a cache key of its own. It refuses storage again once the response is known.
  - A policy after it, ASP.NET Core's default one, turns lookup and storage back on. It finds nothing under that key and stores nothing, whatever answered. So no published page reaches an editor and no draft reaches anyone else.
  - The key is one per request, not one for all drafts: the output cache holds back requests for a key while one renders, so editors would wait for each other.
  - The image endpoint is the exception. An image is the same for editors and visitors, so editors share its cache.
  - The renderer refuses storage too. Draft pages, and the redirects loaders return for a draft request, are sent `no-store, private` without the headers a CDN reads. This is `NoStore`; see [the client-rendered fallback](#the-client-rendered-fallback).
- **Default `Cache-Control`.** Page responses, documents and client payloads alike, default to `Cache-Control: no-store, private`, as Next.js sends its dynamic pages. A response the output cache stores, or where the page set the header, keeps its own.
  - Browsers do not revalidate a kept page on Back and Forward, so Back after signing out would show it. A visitor's document stays when the client router signs the visitor in, so a kept copy would return from the back/forward cache with the user's pages after a later sign-out. See [ADR 0014](decisions/0014-signing-in-or-out-clears-what-back-shows.md).
  - An output-cached page's render that is not stored is one visitor's page and gets the default as well. That covers a signed-in user, an `Authorization` header, a nonce, a query string outside the page's `CacheQueryKeys`, a non-200 status and a `Set-Cookie`. So does every output-cached page in Development, where none is stored.
  - On a visitor's first page, `AntiforgeryFor` runs first and stores the antiforgery cookie, and ASP.NET Core antiforgery then sets `Cache-Control: no-cache, no-store` and `Pragma: no-cache`. `DefaultCacheControl` leaves a header that is already there.
  - `DefaultCacheControl` judges storage when the response starts, from `IOutputCacheFeature.Context.AllowCacheStorage`. A refusal made later, such as a body over `MaximumBodySize` or a policy's `ServeResponseAsync`, comes after the headers and leaves the response without `Cache-Control`.

## Base path and locales

Under `app.UsePathBase(...)` the payload carries `basePath`, and its `url` includes it. `PageRenderer` prefixes document assets, the image and vitals endpoints and local redirects with `Request.PathBase` (`UnderBasePath`), except URLs already under the base.

The client router adds the base to root-relative hrefs in `navigate` and `prefetch`. `Link` and `Form` render prefixed `href` and `action` attributes, and `usePathname()` strips the base, so app code is written as if mounted at the root. `netjes({ basePath })` gives Vite the same base for built chunks.

`AddNetjesLocalization` makes a `RouteDataRequestCultureProvider` for the `[lang]` route value the only request culture provider. A cookie, query or `Accept-Language` provider would make an output-cached page serve one visitor's language to all. Parent-culture fallback is off, so no culture is created for a name the app did not configure.

`UseNetjesLocalization` runs after routing. It checks the route value on every endpoint that has it, before request localization sees it:

- An unsupported locale gets the 404 page in the default culture on a page endpoint, and a bare 404 elsewhere.
- A supported one is replaced by its configured name, so loaders and `params` see `en` for `/EN/about`.

The renderer sends the current UI culture as the payload's `locale` and the document's `lang`.

When localization is on, `UseNetjes` runs `LocaleRouting` right after routing. It acts on a path without a supported locale that routing gave to no endpoint of the app's own. That is nothing, the not-found fallback, a 405, or a localized page with an unsupported locale value.

1. `LocaleRouting` asks routing about the path with a locale in front. It runs routing for that path inside the request (`ReExecute.Next`, which it ends right after routing and then puts the request back). So order, precedence, constraints, methods and hosts decide as for any request. A path a short-circuit endpoint may answer is not asked about (`ShortCircuitRoutes`).
2. The visitor's locale is the culture a `LocaleCookie` names, when the app sets one and the cookie holds a supported culture. Otherwise it is the best match for `Accept-Language`. So the answers vary on `Accept-Language`, and on `Cookie` when a cookie is named.
3. Where routing gives the path to a localized page, the answer depends on the mode:
   - **Prefix mode** with `MapLocaleRedirect`: a 307 to the visitor's locale.
   - **`PrefixDefaultLocale = false`**: `LocaleRouting` puts that endpoint and its route values on the request, which keeps the visitor's path. `UnprefixedLocaleFeature` keeps the routed path for Netjes's own pattern matching: intercepts, slots, mounts and `OtherSpellings`. A 307 to another culture's URL (with `MapLocaleRedirect`) needs routing to give that URL to the same page.
   - An endpoint mapped through a page package's mount below the locale answers the same way.
4. With `PrefixDefaultLocale = false`, the default culture's prefix as sent gets a permanent redirect to the URL without it. That needs routing to give the unprefixed URL to no endpoint of the app's own. It also needs routing to give the path with the default locale in front to the same page: the same `PageEndpointMetadata` pattern.

The short-circuit check takes the path as routing gets it, decoded once, and compares methods in any case. A CORS preflight (`OPTIONS` with `Origin` and a non-empty `Access-Control-Request-Method`) counts like this:

- An endpoint that takes preflights matches by the method the preflight asks about, not by an `OPTIONS` it lists.
- An endpoint that takes none matches by the `OPTIONS` it lists. Routing treats a preflight as a plain `OPTIONS` where nothing for the path takes preflights.

Routing's own tie for a path counts as no answer, and any other error goes on. Every location goes through `SafeLocation`, as the spelling redirects do. See [ADR 0074](decisions/0074-paths-without-a-locale-redirect-to-the-visitors-locale-and-the-default-locale-can-go-without-a-prefix.md).

The page payload, sitemap and static export share locale URL expansion in `LocaleRouteValues`. See [ADR 0079](decisions/0079-locale-alternates-sitemaps-and-exports-follow-the-prefix-mode.md). Each generated locale path is matched as a query-free GET. `LocaleRouting` keeps it when the selected endpoint has the intended page's `PageEndpointMetadata` pattern. The sitemap and export probes send `Accept: text/html` and stop after routing. The exported head and sitemap take their alternates from the export plan.

## Telemetry

`NetjesTelemetry` owns the `Netjes` ActivitySource and Meter:

- **Loader and action spans.** Page loader, page action and server action delegates get an endpoint filter that wraps them in `netjes.loader`, `netjes.action` and `netjes.server_action` spans. A layout loader's own minimal API pipeline has the same filter outermost (`netjes.layout_loader`).
- **Render.** `PageRenderer` wraps each response in `netjes.render` and records `netjes.render.duration`.
- **Sidecar.** `NodeSidecar` wraps the loopback call in a client span, so HttpClient sends `traceparent` and the sidecar logs it with render errors. `netjes.sidecar.fallbacks` counts the documents sent for the browser to render because no sidecar was ready.
- **Web vitals.** Browsers report Core Web Vitals to `/_netjes/vitals` (opt-in, `WebVitalsEndpoint`). It validates them and records `netjes.web_vitals.*` histograms tagged with known route patterns only.

Tags use route patterns (`netjes.route`, `/blog/[slug]`) and the same routes as templates (`http.route`, `/blog/{slug}`), never raw URLs. The duration and web vitals histograms advise their bucket boundaries.

A mounted page package's spans carry `netjes.package`, its npm name, with one value per mount. `netjes.page` names the page's file by id. The histograms leave the package out, so mounting a package adds no series. The full list is in [deployment](guides/deployment.md#telemetry).

## Code layout

| Path | Responsibility |
|---|---|
| `src/Netjes/Routing/` | The `app/` file conventions (`RouteTable`), the sources it merges and the mounts (`PageSource`, `MountPrefix`, `RouteSources`), route table providers, the page endpoint data source, layout loaders and segment keys, route warnings, the startup check for a leftover `pages/`, the public page endpoint metadata (`PageRouteMetadata`, `CachedPageMetadata`), the redirect of other spellings of a page's URL (`OtherSpellings`), the answer to a redirect target no page answers (`RedirectTargets`), the app's own endpoints (`AppEndpoints`), the locale redirects and the unprefixed default locale (`LocaleRouting`, `ShortCircuitRoutes`) |
| `src/Netjes/Rendering/` | Payload building, segment loading and boundaries, streaming and deferred values, data and document responses, the client-render shell, asset resolution, metadata files, static and generated social images (`MetadataFiles`, `SocialImageFiles`), error page middleware, re-execution for no-JS actions, action input validation, the output-cache rules, the render-time tag store adapter and overlap tracker (`PageCachePolicy`, `CachePaths`, `CachedSegments`, `CacheBypass`), the Content-Security-Policy checks (`CspChecks`) |
| `src/Netjes/ServerAction.cs`, `Deferred.cs`, `Page.cs`, `PageMetadata.cs`, `Href.cs`, `TrailingSlash.cs` | Server action results and their filters, `Page.Defer`, page results, metadata from C#, links from C# (`Href`, `HrefJsonConverter`), the trailing-slash setting |
| `src/Netjes/Sidecar/` | Spawning and supervising Node: ready handshake, token, restart with backoff, the watchdog for a process that stops answering, the pool, shutdown, the health check |
| `src/Netjes/*Extensions.cs` | The public API: `AddNetjes`, `AddNetjesImageSource`, `UseNetjes`, `MapPages`, `MapPageLoader`, `MapLayoutLoader`, `MapPageAction`, `MapAction`, `MapPagePackage`, `MapNotFoundHandler`, `MapMetadataImageLoader`, `CachePage`, `CacheQueryKeys`, `GetNetjesCommand`, `GetCspNonce`. The mount-scoped forms of the Map calls are in `NetjesEndpointRouteBuilderExtensions.Mounts.cs` |
| `src/Netjes/PagePackage*.cs` | Page packages: the descriptor (`PagePackage`), the mount and the list of mounts (`PagePackageMount`, `PagePackageMounts`), the builder a package maps through (`PagePackageBuilder`), the version checks (`PagePackageVersions`) |
| `src/Netjes/DraftMode.cs`, `NetjesLocalization.cs`, `Sitemap.cs`, `WebVitalsEndpoint.cs`, `NetjesTelemetry.cs`, `NetjesContentSecurityPolicy.cs` | Draft mode and its cache policy, locale routing, `sitemap.xml` and `robots.txt`, the vitals endpoint, traces and metrics, the script hashes for a Content-Security-Policy without a nonce |
| `src/Netjes/TypeGen/` | zod schemas from System.Text.Json contracts, the URLs of the app's endpoints (`EndpointUrls`), the generated file, the generate and routes commands |
| `src/Netjes/Export/` | The export command, the pages and files it writes, and its `StaticParams`, `ExcludeFromExport` and `IncludeInExport` conventions |
| `src/Netjes/Images/` | The image optimiser endpoint, its slots and local file checks, registered public image sources (`IImageSource`), private raster transformation (`IImageTransformer`), the `IImageProcessor` contract |
| `src/Netjes/build/Netjes.targets` | What a referencing project imports: `using Netjes`, the folders kept out of the build (`node_modules/`, `dist/`, Playwright's output), the files kept out of its output (`package.json`, `package-lock.json`, `tsconfig*.json`), and `dotnet publish` running the client build and shipping `dist/` |
| `src/Netjes.Images.SkiaSharp/` | Optional processor: resizing, aspect cuts around crop and focal point, WebP, and `IImageTransformer`, with SkiaSharp |
| `packages/netjes/src/` | Client router, route announcer and focus after a navigation, `Link`, `Form`, `definePage`, schema-aware hooks, the query shell, the document shell, client and server entries, zod's jitless switch (`zod-jitless.ts`), a page package's links below its mount (`mounted.tsx`), `ImageResponse` for generated social images (`og/`, the `netjes/og` entry point), the page's side of offline pages (`offline.ts`: `registerServiceWorker`, `keepOffline`, `clearOffline`), the worker's own module (`service-worker.ts`, the `netjes/service-worker` entry point, which imports nothing of the rest), the `netjes/testing` harness and `renderDocument`. `npm run build` compiles it into `dist/` (`tsconfig.build.json`: ES modules, declarations and their maps). The package exports `dist/`, the plugin points Vite at it, and `src/` ships for the maps |
| `packages/netjes/vite/` | The Vite plugin: React, Tailwind, the page module map, the query shell module, Vitest defaults, client and SSR build settings, and the page packages it builds (`packages.mjs`: finding and checking them, their files, the `@source` and `@import` lines, the build record) |
| `packages/netjes/sidecar/` | The sidecar HTTP server (development: Vite; production: the built server entry) |
| `packages/netjes/cli/`, `bin/` | The `netjes` command: scaffolding, dev, build, start, and the commands that run the app in command mode. Each command is one entry in `cli/commands.mjs` (summary, options with defaults, examples, run). The parser and the help are built from that table. Reference: [reference/cli.md](reference/cli.md) |
| `packages/netjes/template/` | What `netjes new` copies: a minimal app with the default stack, its C# test project, its Playwright suite and its Docker setup, and the guide for coding agents. The guide is `_AGENTS.md` and `_CLAUDE.md`, renamed in the app so agents working on Netjes skip them. `keepSections` in `cli/scaffold.mjs` keeps only the parts of `_AGENTS.md` about the app's test suites ([ADR 0048](decisions/0048-a-new-app-has-a-csharp-test-project-and-a-playwright-suite.md)) |
| `packages/netjes/skills/` | The `netjes` skill for coding agents, copied into an app's `.claude/skills/` by `netjes new` and `netjes agents` |
| `examples/Blog/Features/` | The Blog's slices: posts, docs, guestbook, streaming |
| `examples/TaskBoard/Features/` | TaskBoard's slices: auth, shell, projects, board, tasks, members. EF Core is in `Data/`, tenancy checks in `Infrastructure/` |
| `examples/HelpCenter/` | A page package that both examples mount: its npm half (`app/`, `src/`, `styles/`, its generated file) and its C# half (`HelpCenterEndpoints.cs`) |
| `tests/Netjes.Tests/` | xUnit tests of the library: endpoints, rendering, typegen golden files, the public API listing, sidecar lifecycle, packaging |
| `bench/netjes/` | The benchmark: a load generator and a small app to run it against ([benchmarks](benchmarks.md)) |
| `assets/` | The Netjes mark, the wordmark and the lockups of the two (for light and dark grounds) as SVG. `node assets/render.mjs` makes the PNGs (the NuGet packages' icon and the repository's social preview). It also copies the mark to the template's `app/icon.svg` and renders the Blog example's `apple-icon.png` |

## Decisions

The [decision records](decisions/README.md) give the reasons and the alternatives considered. The sections above link the ones they rest on.
