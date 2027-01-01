# React API

Every export of the npm package `netjes`, by entry point, with its signature. The guides show how the pieces fit: [Routing](../guides/routing.md), [Data loading](../guides/data-loading.md), [Actions and forms](../guides/actions-and-forms.md), [Images](../guides/images.md), [Metadata](../guides/metadata.md) and [Testing](../guides/testing.md). The C# side is in the [C# API](csharp-api.md).

## Entry points

| Import | What it holds |
|---|---|
| [`netjes`](#netjes) | Links, forms, server actions, images, scripts, hooks, metadata types, a page package's links below its mount, and the hashes a Content-Security-Policy lists for Netjes's inline scripts |
| [`netjes/zod`](#netjeszod) | `deferred()`, the zod schema for `Page.Defer` values |
| [`netjes/testing`](#netjestesting) | `createTestApp()`, the harness for component and page tests, and `renderDocument()` and `inlineScriptHashes()` for a page's whole document |
| [`netjes/testing/setup`](#netjestestingsetup) | A Vitest setup file that unmounts what each test rendered |
| [`netjes/testing/vitest`](#netjestestingvitest) | A Vitest setup file for fake timers and the app's query defaults |
| [`netjes/og`](#netjesog) | `ImageResponse`, a PNG `Response` from JSX for social images |
| [`netjes/vitals`](#netjesvitals) | Core Web Vitals: `useReportWebVitals()` and `<WebVitals />` |
| [`netjes/service-worker`](#netjesservice-worker) | `offlinePages()`, offline pages for the app's own service worker |
| [`netjes/vite`](#netjesvite) | The `netjes()` Vite plugin |
| [`netjes/client-entry`, `netjes/server-entry`, `netjes/sidecar`](#internal-entry-points) | Used by the plugin and the .NET app, not by app code |

The package also ships the [`netjes` command](cli.md). The app's `generated/netjes.ts` is under [The generated module](#the-generated-module).

Output-cache tags are server-only. Add them in a C# loader or service with [`WithCacheTags` or `IPageCacheTags`](csharp-api.md#ipagecachetags). They are not part of the React payload or the TanStack Query cache.

## `netjes`

### Pages and layouts

#### `definePage`

```ts
function definePage<Schema extends StandardSchemaV1>(
  schema: Schema,
  Page: ComponentType<StandardSchemaV1.InferOutput<Schema>>,
): FunctionComponent<Record<string, unknown>>;
```

Declares a page whose props, sent by its C# loader, are validated before it renders. The component gets the parsed, typed props. Props the schema rejects throw `Invalid props: <issues>` to the nearest error boundary. Any [Standard Schema](https://standardschema.dev) works (zod, valibot, arktype) if it validates synchronously. Use the generated schema:

```tsx
export default definePage(pages['/blog/[slug]'], function Post({ post }) { ... });
```

#### `defineLayout`

```ts
function defineLayout<Schema extends StandardSchemaV1>(
  schema: Schema,
  Layout: ComponentType<StandardSchemaV1.InferOutput<Schema> & LayoutProps>,
): FunctionComponent<LayoutProps & Record<string, unknown>>;
```

The same for a layout with a C# layout loader (`MapLayoutLoader`). Rejected props throw `Invalid layout props: ...`. The component also gets `children` and `params`. Use the generated schema:

```tsx
export default defineLayout(layouts['app/docs'], function DocsLayout({ toc, children }) { ... });
```

#### `LayoutProps`

```ts
type LayoutProps = { children: ReactNode; params: Params };
```

The props of every layout component. A layout with parallel routes also gets each slot as a prop named after its folder; see [Parallel routes](../guides/routing.md#parallel-routes).

#### `ErrorPageProps`

```ts
type ErrorPageProps = { error: Error & { status?: number; withheld?: boolean }; reset: () => void };
```

The props of an `error.tsx`: what was thrown, and `reset()` to try again.

- `error.status` is the HTTP status of a server answer behind the error.
- `error.withheld` is true when `error.message` is a stand-in that Netjes wrote in place of a message it does not show. Render the message only when `!error.withheld`.
- `reset()` renders the segment again after an error a segment's boundary caught. On an error page the server rendered, it loads the page again, like `router.refresh()`. On the page the router's own boundary shows, it does nothing, so offer a link or a full reload there.

What the error holds depends on where it came from:

- **The server rendered the error page** for an exception in a loader, an action without JavaScript or the render. `status` is the response's status, 500 or a `BadHttpRequestException`'s. With [`IncludeErrorDetails`](options.md#rendering-and-the-sidecar) on, as in the Development environment, `message` and `stack` are the exception's. With it off, `message` is the status's reason phrase, such as `Internal Server Error`, `withheld` is true and `stack` is undefined.
- **The server rendered the error page for a status alone**, such as `Page.Forbidden()` in a folder without a `forbidden.tsx`, or an empty 400 from binding. `message` is the status's reason phrase, such as `Forbidden`, in every environment, and it is not withheld. `stack` is undefined.
- **An error thrown in the browser**, caught by a segment's `error.tsx` or by the router's own boundary, which hands it to the root `app/error.tsx`. It arrives as thrown, with its own class, message and stack, and with no `status` unless it is a `ServerActionError`. A thrown string becomes an `Error` with that text. Any other thrown value becomes an `Error` with the message `Something went wrong` and `withheld` true.
- **A server action that failed**: a [`ServerActionError`](#serveractionerror), with the status of the server's answer, withheld when the server sent no message.
- **A `Page.Defer` value that failed**, read with `use()`. With error details on, the message is the exception's. With them off, it is `Something went wrong` with `withheld` true. An exception with an empty message reads as withheld in any environment. Netjes's own messages are not withheld: `The value did not arrive in time` (nothing came within `StreamTimeout`), `The value was cancelled` (its task was cancelled), and the message of a value whose navigation stream ended first.

`withheld` is not a development switch. It says whether this message stands in for another. In production an error thrown in the browser keeps its own message, and the reason phrase for a status alone is not withheld. In development, with error details on, the server withholds nothing. Netjes sets `withheld` only on errors it builds, as it does `status`. An app's own error class with a `withheld` property reads the same way.

### Navigation

#### `Link`

```ts
function Link(props: LinkProps): JSX.Element;

type LinkProps = Omit<ComponentPropsWithRef<'a'>, 'href'> & {
  href: Href;
  replace?: boolean;            // replace the history entry instead of adding one
  scroll?: boolean;             // default true: scroll to the top, or to the #fragment and focus it
  prefetch?: 'intent' | 'none'; // default 'intent': fetch the page on hover, focus and touch
  reloadDocument?: boolean;     // let the browser load the URL with a full page load
  exactQuery?: boolean;         // aria-current only when the page's query is the link's: same parameters, same values
  historyState?: Readonly<Record<string, unknown>>; // useHistoryState values the entry it opens starts with
};
```

An `<a>` that navigates on the client. A `ref` gets the `<a>` element. It puts its `href` under the base path and sets `aria-current="page"` when it goes to the page on screen:

- The path is the same. One trailing slash is ignored.
- The page has the link's value for every query parameter the link names, in any order. Parameters the link leaves out do not count.
- With `exactQuery`, the page's query must be the link's: same parameters, same values, any order. A list's paging and sort links need this.
- A link with a `#`, or with a scheme or host of its own, is never marked.
- An `aria-current` prop wins, `undefined` included.

Modified clicks, other mouse buttons, a `target` other than `_self`, `download` and URLs on another origin behave like a plain link.

After a navigation to another page, the router announces the page in a live region when its name differs from the previous page's. It starts the focus over at the top of the document. The element a `#fragment` names takes the focus instead, and `scroll={false}` keeps it on the link while the link has it.

`historyState` gives the entry the link opens its first [`useHistoryState`](#usehistorystate) values.

See [Links](../guides/routing.md#links) and [Focus and announcements](../guides/routing.md#focus-and-announcements).

#### `useLinkStatus`

```ts
function useLinkStatus(): { pending: boolean };
```

Inside a `Link`, `pending` is true from the click through any navigation guard until the navigation finishes or is cancelled. Two links to the same URL are independent. Outside a link it is false. A modified click that opens a new tab leaves it false. See [While a page loads](../guides/routing.md#while-a-page-loads).

#### `useRouter`

```ts
function useRouter(): Router;

type Router = {
  push(href: Href, options?: NavigateOptions): Promise<void>;
  replace(href: Href, options?: NavigateOptions): Promise<void>;
  prefetch(href: Href): void;
  refresh(): Promise<void>;
  back(): void;
  forward(): void;
};

type NavigateOptions = {
  scroll?: boolean;                                 // default true
  historyState?: Readonly<Record<string, unknown>>; // useHistoryState values the new entry starts with
};
```

- `push` and `replace` navigate, adding or replacing a history entry.
- `prefetch` loads a page ahead, as a link does on hover.
- `refresh` loads the page on screen from the server again, in place: every loader runs, in the same history entry, with the URL's fragment, without scrolling.
- `back` and `forward` go through history and show remembered pages without a request.

While a [`useNavigationGuard`](#usenavigationguard) holds, `push`, `replace`, `back` and `forward` ask it first. The promise of a push or a replace resolves once a guard keeps the page, or once one lets it go on.

The promises of `push`, `replace` and `refresh` resolve once the router has handed the new page to React, or when the navigation ended another way:

- another navigation took its place;
- a full page load started;
- the URL was refused;
- a failure kept the page, which [`useNavigation`](#usenavigation) reports.

So the old page can still be on screen then. `refresh` does not reject when it fails. Inside a transition of the app's own, such as a form action, React shows the new page once that transition has ended. Code that needs the new page runs in an effect, as [`useRouter`](../guides/routing.md#userouter) shows.

`historyState` gives the entry that `push` or `replace` adds or replaces its first [`useHistoryState`](#usehistorystate) values, over those of a page that stays on screen. The router keeps a `structuredClone` copy, and a value the browser cannot copy rejects the promise before anything happens.

Throws outside a Netjes page.

#### `useNavigation`

```ts
function useNavigation(): NavigationState;

type NavigationState =
  | { state: 'idle'; error?: NavigationError }
  | { state: 'loading' | 'submitting'; location: string };

type NavigationError = {
  kind: 'navigate' | 'refresh' | 'submit';
  status: number | null;
  location: string;
};
```

The router's state: `'loading'` during a navigation, `'submitting'` during a form post, with `location` the path and query on their way, without the base path.

After a navigation, a refresh or a form post that ended without a page, the page on screen stays and `'idle'` carries `error` until the next one starts. `kind` is what failed:

- `'navigate'`: a link, a GET form, `push`, `replace`, Back or Forward.
- `'refresh'`: `router.refresh()`, including the one a server action asks for.
- `'submit'`: a form post. Once the server answered a post with a redirect, the post went through. A failure of the page the redirect leads to is `'navigate'`, with that page's `location`.

`status` is the status of the server's answer, or `null` when the router could not read the page. A missing or interrupted response can give the same result. `location` is the path and query it went to, without the base path.

When it fails:

- A navigation or a refresh fails when no answer comes while the browser is online, or when the server answers with a server error (5xx) that is no page. During a loading preview, a broken or unreadable response also counts as a failure. Without a preview the browser loads that address as a document.
- A form post also fails on any other answer that is no page: an error, or one that is neither an HTML document nor an attachment.
- While the browser is offline, a navigation or a refresh that gets no answer loads the URL as a document instead.

`SubmitError`, the name from when only form posts reported a failure, is a deprecated alias. Its `action` is now `location`. See [When a navigation fails](../guides/routing.md#when-a-navigation-fails).

#### `useHistoryState`

```ts
function useHistoryState<T>(name: string, initial: T): [T, SetHistoryState<T>];
function useHistoryState<Schema extends StandardSchemaV1>(
  name: string,
  initial: StandardSchemaV1.InferOutput<Schema>,
  schema: Schema,
): [StandardSchemaV1.InferOutput<Schema>, SetHistoryState<StandardSchemaV1.InferOutput<Schema>>];

type SetHistoryState<T> = (next: T | ((previous: T) => T)) => void;
```

Keeps a value with the history entry on screen, by `name`, set like `useState`'s. Back, Forward and a reload bring it back.

- A new entry starts from `initial`, or from the value a navigation carried in (`historyState` on `Link`, `push` and `replace`).
- A navigation that keeps the page on screen (another query, a fragment, a refresh, a post that stays) keeps its values. A navigation to another page starts over.
- The value is `initial` on the server and in the hydrating render, so hydration matches. An entry's values show in the same commit, before the browser paints.
- With a schema, the stored value is parsed by it, and a value it rejects gives `initial`.
- Values are what `structuredClone` copies. A value it cannot copy throws in the setter.
- The setter writes into the entry on screen. Like `useState`'s, it stays the same function. It keeps working when a refresh, another query, a fragment, a post that stays or a server action that refreshes the page keeps the page and its values. So `await deleteTicked(ticked); setTicked([])` clears the ticks.
- Once its page has left (a setter called as the page unmounts), or Back or Forward has gone to another entry, the setter changes nothing.
- Like `useState`, `initial` is read on the first render only.
- The router keeps the keys an app or a library puts in `history.state` itself.

See [State per history entry](../guides/routing.md#state-per-history-entry). Throws outside a Netjes page.

#### `useHistoryRestore`

```ts
function useHistoryRestore(callback: () => void): void;
```

Calls `callback` each time Back or Forward shows the page on screen from memory: a page the router remembered and shows without a request, or the whole document the browser kept in its back-forward cache.

- A page the router loads from the server does not call it, nor does Back over a fragment link of the page on screen.
- It calls the latest render's `callback` after the page's own effects, so a page that mounts from memory hears it too.

A page that has to show what is current calls `router.refresh()` from it: see [Refreshing a page Back shows](../guides/routing.md#refreshing-a-page-back-shows). Throws outside a Netjes page.

#### `useNavigationGuard`

```ts
function useNavigationGuard(options: NavigationGuardOptions): void;

type NavigationGuardOptions = {
  when: boolean;                                // hold navigations now
  onAttempt(attempt: NavigationAttempt): void;  // asked about each navigation held
};

type NavigationAttempt = {
  to: string;                 // path, query and fragment, without the base path
  type: NavigationAttemptType;
  proceed(): void;            // let it go on: to the next guard that holds, then to the page
  stay(): void;               // keep the page on screen
};

type NavigationAttemptType = 'push' | 'replace' | 'back' | 'forward';
```

While `when` is true, holds every client navigation and calls `onAttempt` first. The navigation waits until `proceed()` or `stay()` is called.

It holds links, `<Form method="get">`, `router.push`, `router.replace`, `router.back`, `router.forward` and the browser's Back and Forward. It does not hold:

- a link to a fragment of the page on screen;
- form posts, server actions and `router.refresh()`;
- URLs on another origin;
- the page of the app that the server's redirect of a post, an action or a refresh leads to, such as the sign-in page after the session expired.

For Back and Forward, the router first puts the entry back, from the place of each entry it keeps in `history.state`, then asks. `proceed()` goes to the entry the browser went to. A fragment the browser moves to itself (a plain `<a href="#…">`) gets a place too. A step to an entry an app or a library added or replaced itself (`history.pushState`, `history.replaceState`, `location.replace`) is let through.

- `proceed()` works whenever it is called, even once `when` is false.
- A navigation that comes while one waits takes its place, even one that goes at once because no guard holds any more. The earlier attempt's answers do nothing.
- While it holds, `beforeunload` has the browser ask before the document unloads: a reload, closing the tab, a link to another site. A navigation the guards let go on is exempt.
- Several guards are asked in turn, the one that started to hold last first. The first `stay()` ends it.
- `onAttempt` is the latest render's.

See [Holding a navigation](../guides/routing.md#holding-a-navigation). Throws outside a Netjes page.

#### `usePathname`

```ts
function usePathname(): string;
```

The current path, without the base path: `/blog/hello`.

#### `useSearchParams`

```ts
function useSearchParams(): URLSearchParams;
function useSearchParams<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The query string. With a schema, it parses an object of the values: a string each, or an array of strings for a key that repeats. It drops the values the schema rejects, so its defaults and optional fields apply. Only a value that stays invalid without them throws. Define the schema at module level.

- On a page that `netjes export` wrote, it sees no query string, whatever the address bar shows. [Static export](../guides/static-export.md#in-the-browser) says what to read there instead.
- On an output-cached page with `.CacheQueryKeys(...)`, list every key read here, or requests with it are not cached. See [query strings a page does not read](../guides/caching.md#query-strings-a-page-does-not-read).

#### `useParams`

```ts
function useParams(): Params;
function useParams<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The page's route values. Catch-all values are arrays, empty for an optional catch-all. A single parameter the request has no value for is `null`, as when a page is rendered with `Page.Render` from an endpoint whose route lacks it. With a schema, it parses them. A rejected value throws `Invalid route params: ...` to the error boundary, so constrain route values in C#. Define the schema at module level.

#### `useSelectedLayoutSegment`

```ts
function useSelectedLayoutSegment(): string | null;
```

In a layout: the URL segment one level below it, decoded, such as the active tab. It is `null` at the layout's own page.

#### `useSelectedLayoutSegments`

```ts
function useSelectedLayoutSegments(): string[];
```

In a layout: every URL segment below it, decoded. Route groups do not appear, since they are not in the URL. Outside a layout, the whole path.

#### `useBasePath`

```ts
function useBasePath(): string;
```

The base path the app is mounted under with `UsePathBase`, or `''` at the root. Use it for URLs in your own markup that Netjes does not prefix, such as `<img src={`${basePath}/logo.svg`}>`.

#### `useHref`

```ts
function useHref(href: string): string;
```

`href` under the base path, for a plain `<a href>`, another attribute or a `fetch`: what `<Link>` does for its own. Root-relative paths get the base path unless they already start with it. Other URLs are returned as they are.

#### `useLocale`

```ts
function useLocale(): string | null;
```

The request culture the page was rendered in with `AddNetjesLocalization`, such as `'nl'`. It is `null` without localization. See [Locales](../guides/routing.md#locales).

#### `useAlternateLocales`

```ts
function useAlternateLocales(): { locale: string; href: string }[];
```

The current page's generated alternate locale URLs, which all route to the same page pattern. The paths start with `/` and are relative to the app root, without the base path or query string. The list includes `x-default` when available and is empty when the page has no generated alternates. Client navigation updates the list. See [A language switcher](../guides/routing.md#a-language-switcher).

### Offline pages

#### `registerServiceWorker`

```ts
function registerServiceWorker(url?: string): Promise<ServiceWorkerRegistration | undefined>;
```

Registers the worker from the [Vite build](vite-plugin.md#service-worker). Call it from browser code. It registers `basePath + '/sw.js'` with `basePath + '/'` as the scope. Pass a URL to use a script elsewhere. In development and in browsers without service worker support, it resolves to `undefined`.

In development, `keepOffline()` still uses an existing registration for the app's scope.

#### `keepOffline`

```ts
function keepOffline(href: Href | readonly Href[]): Promise<void>;
```

Asks the app's active worker to fetch and store one or more pages. Pass URLs as you would to `Link`:

```ts
await keepOffline(['/news', '/saved']);
```

The promise resolves when the worker acknowledges the request, or at once when the app has no registration. It rejects when the worker fails or does not acknowledge within 30 seconds.

#### `clearOffline`

```ts
function clearOffline(): Promise<void>;
```

Deletes the app's stored pages from the page itself, with `caches.delete` on every cache the worker named as a page cache:

```text
netjes-offline:<scope>:pages:<visitor>:<id>
```

- `<scope>` is the absolute URL of the base path with a trailing `/`, such as `https://example.com/docs/`. It is the scope `registerServiceWorker()` registers the worker under.
- `<visitor>` is the `X-Netjes-Offline-Scope` value: 1 to 64 letters, digits, `-` and `_`.
- `<id>` is 32 lowercase hexadecimal digits.

It matches the whole name, not its start: the caches of an app nested at `/docs/:pages:x` start with `netjes-offline:https://example.com/docs/:pages:` too, and it keeps them. It then lists the caches again and deletes any that appeared meanwhile, until a listing shows none, and resolves.

The worker keeps one such cache per visitor, so this deletes every visitor's pages. It keeps the fallback page and the built assets (`:shell` and `:assets`), the caches of an app under another base path on the same origin, and any other cache.

It sends the worker no message, needs no registration and no Web Locks, and works in development. Without Cache Storage it resolves at once. A listing or a delete that throws rejects the promise.

On a device people share, sign the visitor out first, then `await clearOffline()`. Once it resolves, nothing of that visitor is stored. No answer to a request that was on its way when it was called is stored afterwards, the worker's second request for such a page included.

A page is stored again after a clear in two cases:

- The server still answers it for the signed-in visitor. The page stays stored until a page for the next visitor arrives.
- The worker makes its second request for a page after the clear. This needs three conditions:
  - The first request began when its visitor had no cache, and its answer's body was received in full.
  - The second answer is a marked 200 with a complete body.
  - The visitor's cache was the only page cache when the second request began, and is still there when its answer is stored.

A sign-out by form post, where the page's code stops, calls `clearOffline()` before posting. The next page, which the server renders for the signed-out visitor, does the rest.

### Forms and server actions

#### `Form`

```ts
function Form(props: FormProps): JSX.Element;

type FormProps = Omit<ComponentPropsWithRef<'form'>, 'method' | 'action'> & {
  method?: 'get' | 'post';        // default 'get'
  action?: string | FormAction;   // default: the current URL
  replace?: boolean;              // for a GET form: replace the history entry
  reloadDocument?: boolean;       // let the browser submit it, with a full page load
};

type FormAction = (formData: FormData) => void | Promise<void>;
```

A `<form>` that submits without a full page load and treats the response like a navigation.

- A GET form navigates to its action with the fields as the query string.
- A POST form posts with `fetch` and adds the antiforgery token. It follows a redirect or shows the page the server rendered.
- Other responses stay as they are: an HTML document is shown, an attachment is downloaded, a failure is reported through `useNavigation()`.

With a function `action`, React runs it, so `useFormStatus` works. With `useAction`'s `formAction`, the server renders a real post to the action, so the form also works without JavaScript. A `ref` gets the `<form>` element. See [`<Form>` in detail](../guides/actions-and-forms.md#form-in-detail).

```tsx
<Form method="post" action={formAction}>...</Form>
```

#### `SubmitButton`

```ts
function SubmitButton(props: SubmitButtonProps): JSX.Element;

type SubmitButtonProps = Omit<ComponentPropsWithRef<'button'>, 'type'>;
```

A submit button whose `formAction` is rendered under the base path, so it posts to the right place with and without JavaScript. A `ref` gets the `<button>` element.

#### `serverAction`

```ts
function serverAction<TInput = FormData, TResult = unknown>(
  name: string,
  options?: { result?: StandardSchemaV1<unknown, TResult> },
): ServerAction<TInput, TResult>;

interface ServerAction<TInput, TResult> {
  (input: TInput | FormData): Promise<ActionState<TResult>>;
  readonly actionName: string;
  readonly url: string; // /_netjes/actions/{name}
}
```

A reference to a C# server action mapped with `app.MapAction(name, ...)`. The generated `serverActions` map holds one typed reference per action.

- Call it with a plain object to send JSON, or with `FormData` to send a form post. Pass it to `useAction` for a form.
- With `options.result`, that schema parses the result.
- A 422 resolves to `{ ok: false, ... }`. Any other failure throws a `ServerActionError`.
- A call made as the page starts waits up to 10 seconds for the router. With no router on its way, as on the server or in a test outside `createTestApp`'s `Wrapper`, it throws at once. See [calls as the page starts](../guides/actions-and-forms.md#calls-as-the-page-starts).

```ts
const state = await serverActions['home.greet']({ name: 'Ada' });
```

#### `useAction`

```ts
function useAction<TInput, TResult>(
  action: ServerAction<TInput, TResult>,
  options?: UseActionOptions<TResult>,
): [state: ActionState<TResult> | null, formAction: (formData: FormData) => void, isPending: boolean];

type UseActionOptions<TResult> = {
  initialState?: ActionState<TResult> | null; // default null
  onSubmit?: (formData: FormData) => void;    // runs inside the action's transition, before the call
};
```

React's `useActionState` for a server action. Pass `formAction` to `<Form action>`.

After a failed post without JavaScript, `state` starts as that failure, with the submitted values: status 422 after a failed validation, 429 after a rate limiter refused the post with `Page.TooManyRequests`. Put `useOptimistic` updates in `onSubmit`. React keeps them until the action and the page refresh after it have finished. See [`useAction` and `<Form>`](../guides/actions-and-forms.md#useaction-and-form).

#### `ActionState`

```ts
type ActionState<TResult> =
  | { ok: true; result: TResult }
  | { ok: false; status: number; errors: Record<string, string[]>; values?: Record<string, string | string[]> };
```

The value a server action call resolves to. On success it holds the result. On a validation failure (status 422) it holds the errors per field and, for a form, the submitted values of the fields the action declares. An action that answers `ServerAction.Redirect(...)` or `Ok()` resolves with `result` undefined, whatever its type says.

#### `usePageActionState`

```ts
function usePageActionState(): PageActionFailure | null;

type PageActionFailure = { ok: false; status: number; errors: Record<string, string[]>; values: Record<string, string | string[]> };
```

The failure of the page's action (`MapPageAction`), in the shape of `ActionState`'s failure. It is null on every other render, also after a server action's failure, which `useAction` reads.

- **Failed validation.** The input failed its DataAnnotations or `IValidatableObject` checks. The hook returns the errors per field (status 422) and the submitted values of the fields the action declares.
- **Rate limit.** A rate limiter with `Page.TooManyRequests` as its `OnRejected` refused the post. The hook returns status 429 and the limiter's message under `errors['']`. See [Rate limits](../guides/actions-and-forms.md#rate-limits).

The page is rendered again from its loader, with or without JavaScript. A field takes its value from `values`:

```tsx
const failed = usePageActionState();
<input name="name" defaultValue={String(failed?.values.name ?? '')} />
```

See [validation in page actions](../guides/actions-and-forms.md#validation-in-page-actions).

#### `ServerActionError`

```ts
class ServerActionError extends Error {
  name: 'ServerActionError';
  readonly status: number;
  readonly withheld: boolean;
}
```

Thrown by a server action call when the server could not run the action or refused it (403, 404, 413, 429, 500, a refused token). Validation errors do not throw. Uncaught in a transition or an action, it reaches the nearest error boundary. Catch it to handle a status on the form, as TaskBoard does for 429. A rate limiter whose `OnRejected` is `Page.TooManyRequests` sends its message with the 429, so `message` can be shown as it is.

- `status` is the status of the server's answer.
- `message` is the message the server sent: the exception's (always for a 4xx, for a 5xx only with error details on), or the reason phrase for a refused call, such as `Forbidden`.
- `withheld` is true when the server sent no message, as for a 5xx with error details off. `message` is then `Server action <name> failed with status <status>`. An answer that is not JSON, such as a proxy's 502 page, gets that message too but is not withheld.

### Server data

#### `useSharedProps`

```ts
function useSharedProps(): unknown;
function useSharedProps<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The props every page and layout gets from `options.UseSharedProps(...)` in C#. Pass the generated `sharedProps` schema to get them parsed and typed. When they do not match, the hook throws `Invalid shared props: ...`. Without a schema they are `unknown`.

#### `usePublicConfig`

```ts
function usePublicConfig(): unknown;
function usePublicConfig<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The `Netjes:PublicConfig` configuration section, sent with the first document. Keys are camelCased and values are strings, so parse it with a coercing schema such as `z.coerce.number()` or `z.stringbool()`. A mismatch throws `Invalid public config: ...`. See [Public configuration](../guides/data-loading.md#public-configuration).

#### `useDraftMode`

```ts
function useDraftMode(): { isEnabled: boolean };
```

Whether the page was rendered in draft mode, like Next.js's `draftMode()`. C# turns it on with `IDraftMode.Enable()`. See [Caching](../guides/caching.md).

#### `useNonce`

```ts
function useNonce(): string | undefined;
```

The page's Content-Security-Policy nonce, for inline scripts and styles of your own. It is `undefined` without a policy, or under a policy without `{nonce}`. `<Script>` uses it by itself. See [Security](../guides/security.md).

### Content-Security-Policy

#### `CSP_SCRIPT_HASHES`

```ts
const CSP_SCRIPT_HASHES: string;
```

The `script-src` sources that allow Netjes's fixed inline scripts by hash, for a policy without a nonce. It holds one quoted `'sha256-…'` per script, separated by spaces:

```ts
`script-src 'self' ${CSP_SCRIPT_HASHES}`
```

Use it in a policy that JavaScript writes, such as a static host's headers for [exported pages](../guides/static-export.md#deferred-values-and-suspense). In C# the value is [`NetjesContentSecurityPolicy.ScriptHashes`](csharp-api.md#netjescontentsecuritypolicy). See [Security](../guides/security.md#hash-based).

- A fixed script has the same text in every document. This version has one, the bootstrap that collects streamed `Page.Defer` values. A Netjes version that changes it or adds one changes the value.
- No hash covers the scripts that deliver `Page.Defer` values or React's scripts that reveal Suspense boundaries. They differ from render to render.
- React's script for form actions that are functions is left out too, because its text follows the React version.

### Components

#### `Image`

```ts
function Image(props: ImageProps | ImageAspectProps): JSX.Element;

interface ImageProps extends Omit<ComponentPropsWithRef<'img'>, 'src' | 'srcSet' | 'width' | 'height' | 'loading' | 'alt'> {
  src: string;           // a public file, registered source path or allowed remote URL
  alt: string;           // '' for a decorative image
  width: number;         // the intrinsic size in CSS pixels
  height: number;
  aspect?: string;       // e.g. '16/9'
  focus?: { x: number; y: number }; // fractions across and down the image, used for a CSS cut
  sizes?: string;        // for a responsive image: every configured width becomes a candidate
  quality?: number;      // 1-100, default 75, rounded to the nearest accepted quality
  priority?: boolean;    // load eagerly with high priority, and preload from the head
  unoptimized?: boolean; // serve src as it is
}

type ImageAspectProps = Omit<ImageProps, 'height'> & { aspect: string; height?: number };
```

An `<img>` that reserves its space, loads lazily and offers resized copies from `/_netjes/image`: a 1x and a 2x copy for a fixed size, every configured width with `sizes`. SVGs, `data:` URLs and `blob:` URLs are used as they are. A `ref` gets the `<img>` element.

With `aspect`, the optimizer cuts the image when an image transformer is registered and [`Images:Aspects`](options.md#netjesimageoptions-netjesimages) lists the aspect. Otherwise CSS crops it, positioned by `focus`.

A wrapper component that requires `height` extends `ImageProps`. `ComponentProps<typeof Image>` covers every combination, including an aspect with inferred height. See [Images](../guides/images.md).

```tsx
<Image src="/hero.jpg" alt="" width={1600} height={900} priority />
```

#### `Script`

```ts
function Script(props: ScriptProps): JSX.Element | null;

type ScriptProps = Omit<ScriptHTMLAttributes<HTMLScriptElement>, 'onLoad' | 'onError' | 'children' | 'dangerouslySetInnerHTML'> & {
  id?: string;                       // required for an inline script
  strategy?: ScriptStrategy;         // default 'afterInteractive'
  onLoad?: (event: Event) => void;
  onError?: (event: Event) => void;
  children?: string;                 // inline code, instead of src
};

type ScriptStrategy = 'beforeInteractive' | 'afterInteractive' | 'lazyOnload';
```

A script loaded by strategy, like `next/script`. Each script is added once, by `id` or `src`, except inline `beforeInteractive` code, which the server writes wherever a component renders it. The page's CSP nonce is added when there is one.

```tsx
<Script src="https://example.com/widget.js" strategy="lazyOnload" onLoad={() => console.log('ready')} />
```

- `afterInteractive` runs after hydration. `lazyOnload` runs once the page has loaded and the browser is idle. Neither blocks the page or renders anything where the component stands.
- `beforeInteractive` runs before the page's modules run and the page hydrates.

`beforeInteractive` writes into a server-rendered document, with a `<meta name="netjes-before-interactive">` in the head.

- Inline code sits where the component stands, and the parser runs it as it reaches it.
- A `src` gets a preload in the head and an inert entry where the component stands.
- An entry in the shell runs once the shell is parsed, in order with the others.
- An entry in a Suspense boundary that streams in later (a `loading.tsx`'s) runs when that part of the page hydrates. Keep these scripts in the shell.
- A script the browser will not run (`noModule`, a `text/plain` type) is neither preloaded nor waited for.
- The inline script and the entry carry `data-netjes-script`, and the entry is a `type="application/json"` script. That attribute and the meta's name are reserved.

A `beforeInteractive` component that mounts in the browser adds its script as `afterInteractive` does.

`onLoad` and `onError` are called after the component mounts. For an external script they fire once it has loaded or failed. `onLoad` fires for inline code once it has run.

See [Third-party scripts](../guides/metadata.md#third-party-scripts-script) and [Code that runs before the first paint](../guides/metadata.md#code-that-runs-before-the-first-paint).

#### `dynamic`

```ts
function dynamic<P extends object>(
  load: () => Promise<{ default: ComponentType<P> } | ComponentType<P>>,
  options?: DynamicOptions,
): ComponentType<P>;

type DynamicOptions = {
  ssr?: boolean;           // default true; false renders `loading` on the server and while hydrating
  loading?: ComponentType; // shown while the module loads
};
```

Like `next/dynamic`: a component whose module loads on demand, in its own chunk, inside a Suspense boundary. `ssr: false` renders it only in the browser, for code that needs `window`. See [Rendering and streaming](../guides/rendering-and-streaming.md).

```tsx
const Chart = dynamic(() => import('./Chart.tsx'), { loading: Spinner });
```

#### `clientOnly`

```ts
function clientOnly<P extends object>(Component: ComponentType<P>, options?: { fallback?: ReactNode }): ComponentType<P>;
```

A component that renders only in the browser, after hydration. `fallback` (default nothing) renders on the server and until then. The switch is hydration-safe.

### Metadata types

#### `Metadata`

```ts
type Metadata = {
  title?: MetadataTitle;
  description?: string;
  keywords?: string[];
  authors?: { name: string; url?: string }[];
  robots?: string | { index?: boolean; follow?: boolean };
  alternates?: { canonical?: string; languages?: Record<string, string> };
  openGraph?: {
    title?: string; description?: string; url?: string; siteName?: string; type?: string; locale?: string;
    images?: string | URL | MetadataImage | (string | URL | MetadataImage)[];
  };
  twitter?: {
    card?: 'summary' | 'summary_large_image' | 'app' | 'player';
    site?: string; creator?: string; title?: string; description?: string;
    images?: string | URL | MetadataImage | (string | URL | MetadataImage)[];
  };
  icons?: { icon?: string; apple?: string };
  themeColor?: string;                // viewport.themeColor wins over it
  metadataBase?: string | URL | null; // default: NetjesOptions.SiteUrl; null turns resolution off
  manifest?: string;                  // a manifest file at the root of app/ wins
  appleWebApp?: {
    capable?: boolean; title?: string; statusBarStyle?: 'default' | 'black' | 'black-translucent';
    startupImage?: string | (string | { url: string; media?: string })[];
  };
  other?: Record<string, string>;
};
```

The type of `export const metadata` in pages, layouts and special pages. See [Metadata](../guides/metadata.md) for how it is merged and which tags it writes.

`metadataBase` writes no tag. The canonical and alternate URLs, `og:url` and the Open Graph and Twitter images resolve against it, under the base path. See [The metadata base](../guides/metadata.md#the-metadata-base).

The route tree applies [social image files](../guides/metadata.md#social-image-files) after their folder's layout metadata. A deeper folder can replace either image independently. The page's and loader's explicit image lists override the files.

#### `Viewport`

```ts
type Viewport = {
  width?: string | number;          // default 'device-width'
  height?: string | number;
  initialScale?: number;            // default 1
  minimumScale?: number;
  maximumScale?: number;
  userScalable?: boolean;
  viewportFit?: 'auto' | 'cover' | 'contain';
  interactiveWidget?: 'resizes-visual' | 'resizes-content' | 'overlays-content';
  themeColor?: string | ThemeColorDescriptor | ThemeColorDescriptor[];
  colorScheme?: string;
};
type ThemeColorDescriptor = { color: string; media?: string };
```

The type of `export const viewport` in pages and layouts, merged from the layouts down to the page, later fields winning. Every document gets one `<meta name="viewport">` from it, a `theme-color` tag per color and a `color-scheme` tag. See [The viewport](../guides/metadata.md#the-viewport).

#### `MetadataTitle`

```ts
type MetadataTitle = string | { default?: string; template?: string; absolute?: string };
```

A string, or an object with a `template` (on a layout, such as `'%s · Site'`), a `default` and an `absolute` title that skips templates. A `default`, on a layout or a page, goes through the nearest `template` of the layouts above it, like a string title, never through the template beside it. A layout's `default` is also the title of the pages below it that set none. See [Titles](../guides/metadata.md#titles).

#### `MetadataImage`

```ts
type MetadataImage = { url: string | URL; width?: number; height?: number; alt?: string };
```

An image for `openGraph.images` or `twitter.images`. Those also take a plain URL (a string or a `URL`), alone or in an array.

`url` is written as `og:image` or `twitter:image`. When given, `width`, `height` and `alt` follow as `og:image:width`, `og:image:height` and `og:image:alt`. An empty `alt` or a zero `width` or `height` writes no tag. A Twitter image writes only `twitter:image:alt` besides its URL.

### Routes and hrefs

#### `Href`

```ts
type Href = Register extends { href: infer H extends string } ? H : string;
```

The type of the URLs `<Link href>` and the router accept: the app's routes once the generated file has registered them, any string before that. The generated file has an `Href` type and schema of its own for the same set.

#### `Register`

```ts
interface Register {}
```

The generated file fills it in through declaration merging, which types `Href`:

```ts
declare module 'netjes' { interface Register { href: Href } }
```

#### `buildHref`

```ts
function buildHref(
  pattern: string,
  params: Record<string, unknown>,
  search?: SearchParamsInput,
  options?: { hash?: string | undefined },
): string;
```

The URL of a route pattern written in file syntax (`/blog/[slug]`, `/docs/[...path]`, `/shop/[[...filters]]`). Every segment value is encoded, catch-all values are arrays, and the query comes from `search` and the fragment from `options.hash`. The generated `route()` calls it with typed parameters.

```ts
buildHref('/docs/[...path]', { path: ['guides', 'caching'] }, undefined, { hash: 'keys' });
// '/docs/guides/caching#keys'
```

- A missing or empty required value throws `netjes: route '<pattern>' needs the parameter '<name>'`.
- A value or a catch-all entry that is `.`, `..` or `''` throws `netjes: route '<pattern>' cannot take '<value>' for the parameter '<name>'`. A browser would resolve it to another path, and an empty first entry under `/[...slug]` would make `//host`, another site.
- `hash` is the id of an element on the page. One leading `#` is dropped and the rest is percent-encoded, so `'über-uns'` gives `#%C3%BCber-uns`. With nothing left, no fragment is added.

#### `buildEndpointUrl`

```ts
function buildEndpointUrl(
  template: string,
  values: Readonly<Record<string, unknown>>,
  search?: SearchParamsInput,
  endpoint?: string,
): string;
```

The URL of one of the app's endpoints, from its route template as the generated file writes it. The generated `endpointUrl()` calls it with typed values. See [Endpoint URLs](../guides/data-loading.md#endpoint-urls).

```ts
buildEndpointUrl('/api/items/{id}', { id: 'a b', v: 2 }); // '/api/items/a%20b?v=2'
```

**Template syntax.** Literals stay as they are, with `%`, `{`, `}`, `#` and `\` encoded. Parameters are `{name}`, `{name?}`, `{name=default}` (the default is encoded), `{*name}` and `{**name}`. Constraints are not supported.

**Values.** Each route value is encoded with `encodeURIComponent`, except that a `{**name}` value keeps its slashes. Values the template does not name become the query string, followed by `search`. The result is root-relative, without the base path.

**Errors.**

- A value that would leave a segment `.` or `..` throws `netjes: endpoint '<endpoint>' cannot take '<value>' for the route value '<name>'`. So does a `{**name}` value with such a piece, or with an empty piece before its end (`'/x'`, `'a//b'`). A browser and `fetch` resolve a dot segment before sending (`/api/posts/../likes` is `/api/likes`), and under `/{**path}` a leading `/` would make `//host`, another site.
- A missing, `null` or `''` required value throws `netjes: endpoint '<endpoint>' needs the route value '<name>'`. The message shows the template when `endpoint` is not given. An optional value throws the same error when its segment is followed by one that stays: `x` in `/a/{x?}/b`, or in `/a/{x?}/{y?}` with `y` given.

**Missing optional values and defaults.** A missing, `null` or `''` optional value drops its segment, or its part of the segment with the `.` before it. A missing value with a default is filled in, except a whole segment at the end, which is left out. `/openapi/{doc=v1}.json` keeps `v1`.

#### `SearchParamsInput`

```ts
type SearchParamsInput = Record<string, SearchValue | readonly SearchValue[]>;
```

The query of `buildHref`, `route()`, `buildEndpointUrl` and `endpointUrl()`. An array repeats the key. `null` and `undefined` are left out.

#### `SearchValue`

```ts
type SearchValue = string | number | boolean | null | undefined;
```

One query value.

#### `isRouteHref`

```ts
function isRouteHref(value: string, patterns: readonly string[]): boolean;
```

Whether a URL is one of the app's pages (by route pattern), a link within the page (`?…`, `#…`), or an `http(s):`, `mailto:` or `tel:` URL. The generated `isHref()` and `Href` schema call it.

- A root-relative URL has to match a pattern. A C# `Netjes.Href`, checked for its shape only, does not ask for that.
- `//host`, `/\host` and any URL that holds an ASCII control character or starts or ends with a space are not routes. Browsers drop those characters, so `/\t/evil.example` goes to `evil.example`.

#### `isHrefShape`

```ts
function isHrefShape(value: string): boolean;
```

Whether a URL has the shape of a link, by the rules of a C# `Netjes.Href`: [`isRouteHref`](#isroutehref) without the match against the app's patterns. A root-relative URL (`/…`, but not `//…` or `/\…`), a link within the page (`?…`, `#…`) and an `http(s):`, `mailto:` or `tel:` URL pass, with no ASCII control character and no space at either end. A page package's generated file does not know the app's pages, so its `Href` schema uses this function.

### Page packages

#### `mounted`

```ts
function mounted<THref extends string = string>(name: string): Mounted<THref>;

type Mounted<THref extends string> = {
  Link: (props: MountedLinkProps<THref>) => ReactNode;                 // LinkProps with href: THref
  Form: (props: MountedFormProps<THref>) => ReactNode;                 // FormProps with action?: THref | FormAction
  SubmitButton: (props: MountedSubmitButtonProps<THref>) => ReactNode; // SubmitButtonProps with formAction?: THref | ...
  useRouter: () => MountedRouter<THref>;                               // Router whose push, replace and prefetch take THref
  usePathname: () => string;
  useHref: (href: string) => string;
};
```

`mounted(name)` returns the links, forms and router hooks of the page package `name`, bound to the prefix where the app mounted it. `name` is the package's npm name. The app mounts a package with `MapPagePackage`. See the [C# API](csharp-api.md#pagepackagemount).

A package's generated file calls it once. The package's pages then link to its own pages as if it were mounted at the root:

```ts
export const { Link, Form, SubmitButton, useRouter, usePathname, useHref } = mounted<MountHref>('@netjes-examples/help-center');
```

Each component and hook reads the package's URL for the page on screen from the payload's `mounts`. It puts that URL in front of the href, then the base path, as the core components do.

| Href | Result |
|---|---|
| `/articles` | `/help/articles` at a mount `/help`; `/acme/help/articles` for the tenant `acme` under `/[tenant]/help` |
| `/` | The mount itself |
| `/people/7` | `/office/people/7` where the app put `/people` at a [second prefix](../guides/page-packages.md#some-of-the-pages-at-a-second-prefix), `/office` |
| `?page=2`, `#top` | Unchanged: a link within the page on screen |

Each render reads the mount of its own page, so two renders at once, for two tenants, each link below their own tenant's mount.

- `usePathname` returns the path below the mount: `/articles` for `/help/articles`, and `/` for the mount itself. A page outside the mount gets its whole path. At a second prefix it is the path below that one: `/people/7` for `/office/people/7`. The address a placed page would have had below the mount is not the package's, so a page of the app there gets its whole path.
- `useHref` returns an href below the mount, under the base path. Use it for a plain `<a>`, another attribute, or a `fetch` of a mount-relative `endpointUrl()`.
- `aria-current` works as on the core `<Link>`.

A mounted href must start with one `/`, `?` or `#`. These throw `netjes: '<href>' is no link below the mount of '<name>'`:

- Another host: `//host`, `/\host`.
- A scheme: `https:`, `javascript:`.
- A relative URL.
- An href with a control character, or with a space at either end.
- An href with a `.` or `..` segment in its path, also written `%2e` or after a `\`. It would climb out of the mount.

Link to another site, or to the app's own pages, with the core `Link`, as for the app-absolute hrefs a C# loader sends.

Two more errors:

- A page has no value for one of the prefix's parameters, such as a page outside a `/[tenant]/help` mount. Every component and hook except `usePathname` then throws `netjes: '<name>' is mounted at a prefix with a value, and this page has none for it`. With a second prefix, only a link to the prefix without a value throws.
- The app did not mount the package. Every one of them then throws `netjes: the page package '<name>' is not mounted`.

### Payload types

#### `Params`

```ts
type Params = Record<string, string | string[] | null>;
```

Route values: a string per single segment, an array per catch-all.

#### `PageKind`

```ts
type PageKind = 'notFound' | 'error' | 'forbidden' | 'unauthorized';
```

The reason the server rendered a boundary file instead of the route's page.

#### `SegmentRef`

```ts
type SegmentRef = {
  id: string;                  // the folder, e.g. app/blog
  layout?: string; template?: string; loading?: string; error?: string;
  props?: Record<string, unknown>;      // from the layout loader
  key?: string;                // identifies what the layout loader saw
  reused?: boolean;            // the loader was skipped; the client keeps its props and lang
  slots?: Record<string, string | null>;
  depth?: number;
  slotParams?: Record<string, Params>;
  lang?: string;               // the layout loader's PageMetadata.Lang
};
```

A folder's segment files in the page payload, outermost first.

#### `SeededQuery`

```ts
type SeededQuery = { key: readonly unknown[]; data: unknown; updatedAt: number };
```

A TanStack Query entry seeded by `.WithQuery(key, data)` in C#. `updatedAt` is in Unix milliseconds, on the server's clock.

#### `StandardSchemaV1`

```ts
interface StandardSchemaV1<Input = unknown, Output = Input> {
  readonly '~standard': {
    readonly version: 1;
    readonly vendor: string;
    readonly validate: (value: unknown) => StandardSchemaV1.Result<Output> | Promise<StandardSchemaV1.Result<Output>>;
    readonly types?: { readonly input: Input; readonly output: Output };
  };
}
```

The [Standard Schema](https://standardschema.dev) interface, which zod, valibot, arktype and others implement. Every schema-taking API here accepts it. Netjes validates synchronously, so an async schema throws.

## `netjes/zod`

The only module that imports zod. An app on another schema library does not need zod.

#### `deferred`

```ts
function deferred<Schema extends z.ZodType>(schema: Schema): z.ZodType<PromiseLike<z.output<Schema>>, Promise<unknown>>;
```

`deferred(schema)` is the schema of a `Page.Defer` prop (`Deferred<T>` in C#). It returns a thenable for React's `use()`, and `schema` validates its value when it arrives. A value that does not match rejects with `Invalid deferred value: ...`, which reaches the error boundary.

The generated schemas use it for every `Deferred<T>` property. It returns the same thenable for the same value and schema on every render, so `use()` does not suspend again.

#### `DeferredValue`

```ts
class DeferredValue<T> implements PromiseLike<T> {
  status: 'pending' | 'fulfilled' | 'rejected';
  value?: T;
  reason?: unknown;
  constructor(source: PromiseLike<unknown>, parse: (value: unknown) => T);
  then<R1 = T, R2 = never>(onFulfilled?: ..., onRejected?: ...): PromiseLike<R1 | R2>;
}
```

The value `deferred()` parses to. It is a thenable that records `status`, `value` and `reason` the way React's `use()` reads them. It is not a `Promise`, which would make zod treat the whole schema as async. A value nobody reads does not surface as an unhandled rejection.

## `netjes/testing`

The harness for testing components and pages with Vitest and Testing Library. See [Testing](../guides/testing.md). Its router is a fake: it records what the component asked for and moves to the new URL, but loads nothing.

A [`useNavigationGuard`](#usenavigationguard) that holds is asked about a push or a replace first. The navigation is recorded once the guard lets it go on. `back` and `forward` are recorded without asking.

[`renderDocument`](#renderdocument) renders a page's whole document instead.

#### `createTestApp`

```ts
function createTestApp(options?: TestAppOptions): TestApp;

type TestAppOptions = {
  url?: string;                     // the current URL, default '/'
  route?: string;                   // the page's pattern, e.g. '/blog/[slug]'
  params?: Params;                  // what useParams() returns
  shared?: unknown;                 // what useSharedProps() returns
  publicConfig?: Record<string, unknown>; // what usePublicConfig() returns
  locale?: string;                  // what useLocale() returns
  draftMode?: boolean;              // what useDraftMode() reports
  pageActionState?: { errors: Record<string, string[]>; values?: Record<string, string | string[]>; status?: number }; // what usePageActionState() returns, as after a 422 (or `status`, such as 429); the page is `route`, else the URL's path
  queries?: ReadonlyArray<{ key: readonly unknown[]; data: unknown }>; // seeded as .WithQuery seeds them
  defaultOptions?: DefaultOptions;  // like netjes({ query: { defaultOptions } }), over the app's and the harness's
  queryClient?: QueryClient;        // use this client, as it is, instead of a new one
  navigation?: NavigationState;     // what useNavigation() returns, default idle
  antiforgery?: AntiforgeryToken | false; // the token <Form method="post"> adds; false for none
  mounts?: Record<string, string | null>;  // each mounted page package's URL, as the payload's mounts: { '@acme/help-center': '/help' }
  placements?: Record<string, { url: string | null; paths: string[]; except: string[] }>; // the pages a package in mounts has at a second prefix
  historyState?: Record<string, unknown>;  // the useHistoryState values of the entry on screen, default none
  actions?: Record<string, (input: unknown) => TestActionAnswer | Promise<TestActionAnswer>>;
};

type TestApp = {
  Wrapper: (props: { children: ReactNode }) => ReactNode; // pass as Testing Library's `wrapper`
  navigations: TestNavigation[];                           // every navigation, router call and post, in order
  queryClient: QueryClient;
};

type TestNavigation =
  | { type: 'push' | 'replace'; href: string; historyState?: Readonly<Record<string, unknown>> } // historyState when it carried any
  | { type: 'refresh' | 'back' | 'forward' }
  | { type: 'submit'; action: string; data: URLSearchParams | FormData }
  | { type: 'action'; name: string; input: unknown };

type TestActionAnswer = ActionState<unknown> & {
  queries?: ReadonlyArray<{ key: readonly unknown[]; data: unknown }>; // set, as .WithQuery does
  invalidate?: ReadonlyArray<readonly unknown[]>;                      // invalidated, as .Invalidate does
  fields?: readonly string[]; // after a failure: the fields `values` keeps, as the server names them (default all)
  message?: string;           // after a failure other than a 422: the message the server would send (default none: withheld)
};
```

```tsx
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createTestApp } from 'netjes/testing';

const app = createTestApp({
  actions: { 'home.greet': () => ({ ok: false, status: 422, errors: { name: ['Tell us your name.'] } }) },
});
render(<HelloForm />, { wrapper: app.Wrapper });
await userEvent.click(screen.getByRole('button', { name: 'Say hello' }));
expect(await screen.findByText('Tell us your name.')).toBeDefined();
```

`createTestApp` behaves like this:

- Links and `router.push` move to the new URL, so hooks see it, and are recorded.
- Form posts are recorded with their fields.
- Server action calls are recorded and answered by `actions[name]`. An action without an answer succeeds with no result.
- A failure other than a 422 throws a `ServerActionError` with the answer's `message`, withheld when it has none.
- Components inside the `Wrapper` call actions from effects as they mount, layout effects included. A call outside any `Wrapper` throws at once. See [answering server actions](../guides/testing.md#answering-server-actions).
- The default antiforgery token is a test token.
- `mounts` gives each mounted page package's URL for the page, by npm name and without the base path, as the server sends it. The components and hooks of [`mounted`](#mounted) read it.
- `useHistoryRestore` never calls back, because the fake router shows no page from memory.

The `QueryClient` starts from the app's `netjes({ query })` defaults, which the plugin hands to the tests. The harness's defaults go over them:

- Failed queries and mutations retry as often as in the app, with no wait between tries (`retryDelay: 0`).
- No query's data is garbage-collected (`gcTime: Infinity`).

The test's `defaultOptions` go over both. See [queries that fail](../guides/testing.md#queries-that-fail).

`historyState` seeds the [`useHistoryState`](#usehistorystate) values of the entry on screen. A value a component sets is kept. A push or a replace works as in the router. The values stay when the path stays and start over for another path. The navigation's own values go on top. See [History state](../guides/testing.md#history-state).

#### `renderDocument`

```ts
function renderDocument(page: string, options?: RenderDocumentOptions): Promise<string>;

type RenderDocumentOptions = {
  props?: Record<string, unknown>;                   // the page's props, as its loader sends them
  params?: Params;                                   // the route values, as useParams() returns them
  url?: string;                                      // the page's URL, default '/'
  layouts?: Record<string, Record<string, unknown>>; // each layout loader's props, by the layout's file
  shared?: unknown;                                  // the shared props, default null
  status?: number;                                   // default 200, or the boundary file's
  nonce?: string;                                    // the CSP nonce on every script and stylesheet
  lang?: string;                                     // <html lang>, default 'en'
  publicConfig?: Record<string, unknown>;            // what usePublicConfig() reads
  mounts?: Record<string, string>;                   // page packages by npm name, at their prefix as MapPagePackage takes it
  placements?: Record<string, { prefix: string; paths: string[]; except?: string[] }>; // the second prefix of a package in mounts
  modules?: Record<string, () => Promise<unknown>>;  // the pages map, keyed '/app/...' and '/<package>/app/...'; default netjes()'s
  signal?: AbortSignal;                              // stops the render, which rejects with its reason
  head?: DocumentHead;                               // the links to the app's icon and manifest files, { icons, manifest }
  siteUrl?: string;                                  // NetjesOptions.SiteUrl, the base of relative metadata URLs
};
```

`renderDocument(page, options)` renders the document of `page` as the Node sidecar renders it for a crawler. `page` is a file of the pages map, named from the app's root: `'app/blog/[slug]/page.tsx'`. It resolves with the HTML, from `<!DOCTYPE html>` to `</html>`.

The page sits inside the layouts the server wraps it in, with the head, Netjes's inline scripts and the payload. The payload's route and segments come from the pages map by the server's rules. Everything else comes from `options`. No C# runs.

- It waits for every Suspense boundary.
- A Promise in the props or a layout's props is a `Page.Defer` value. It renders in place once it resolves. It stays as its Suspense fallback when it rejects. While it is pending, the render waits until `signal` aborts.
- The head has the one viewport tag every document has. The links to the metadata files appear only when `head` gives them.

The document leaves out what the server adds and `options` cannot set:

- The build's stylesheets and scripts, and development styles.
- The query entries a loader seeds with `.WithQuery`.
- Metadata from C#.
- An antiforgery token.
- The locale, draft mode, the base path and the image optimiser's settings.

It renders a page file and the `not-found`, `error`, `forbidden`, `unauthorized` and `global-error` files. Their status is the server's (404, 500, 403, 401 and 500) unless `status` sets another. Their props are as given.

A boundary file renders inside the layouts down to its own folder, with a `null` route in the payload. The server renders it the same way in place of a page in or below that folder. A section's own `forbidden` or `unauthorized` file renders inside the section's layout. The server leaves that layout out for a user who fails the section's layout loader's authorization.

`mounts` names each page package's prefix as `MapPagePackage` takes it, such as `{ '@acme/help-center': '/(marketing)/help' }`. The files of each package in the pages map then go into the app's folders under the prefix, by the server's rule:

- An app page in `app/(marketing)/help/(center)/` renders inside the package's layouts there.
- A package's page, named by its id (`'@acme/help-center/app/contact/page.tsx'`), renders inside the app's layouts above the mount.

The payload's `mounts` holds each prefix's URL for `params`, `null` where they lack a value. `url` stays `'/'` unless given. A package's pages folder is the one `netjes({ packages })` lists, or `app`.

`placements` puts some of a package's pages at a second prefix, as a C# `PagePackagePlacement` does: `{ '@acme/help-center': { prefix: '/(staff)/office', paths: ['/people'], except: ['/people/join'] } }`. A not-found or error file in a folder with pages at both prefixes renders at the one `url` is below.

It rejects:

- A file that is not in the pages map, naming the files it can render.
- Any other file.
- A page in or below a folder with a parallel route slot.
- Props for a layout the page does not have.
- A file of a package that `mounts` leaves out.
- A prefix or a placement `MapPagePackage` refuses, and a placement of a package that `mounts` leaves out.
- Segment files of two sources in one folder, as the server does.
- A DOM environment.

Run it under `// @vitest-environment node` with the `netjes()` plugin. The plugin provides the pages map, the app's folder and the query shell, also when `modules` is given. See [the document](../guides/testing.md#the-document).

#### `inlineScriptHashes`

```ts
function inlineScriptHashes(html: string): Promise<string[]>;
```

`inlineScriptHashes(html)` returns the hash-sources of the inline scripts in `html` that a browser runs and checks against a Content-Security-Policy's script sources. Each is `'sha256-…'` in its quotes, as a policy lists it and as `CSP_SCRIPT_HASHES` holds Netjes's. It runs in any environment.

- One hash per script element without `src` that has text and no type, a JavaScript type, `module`, `importmap` or `speculationrules`.
- Each is hashed as a browser hashes it, from its text with each line break as LF. Each hash is listed once, in the order of the first script with it.
- Data blocks, such as the page payload (`type="application/json"`), and classic scripts with `nomodule` are left out.

It sees only the scripts in `html`:

- A document from `renderDocument` is a crawler's. It lacks the scripts React streams to reveal a Suspense boundary for a visitor.
- The inline code of an `afterInteractive` or `lazyOnload` `<Script>` is in no document, because `<Script>` adds it in the browser. A `beforeInteractive` one's is in the document.

See [the document](../guides/testing.md#the-document).

## `netjes/testing/setup`

A Vitest setup file that runs Testing Library's `cleanup()` after each test. The `netjes()` plugin registers it when `@testing-library/react` is installed and the app's Vitest config sets no `setupFiles` of its own. Otherwise list it in `setupFiles` yourself.

The plugin also adds [`netjes/testing/vitest`](#netjestestingvitest) to the `setupFiles` of every app whose Vitest config uses `netjes()`, unless it passes `test: false`.

## `netjes/testing/vitest`

A Vitest setup file for what the test harness needs from the runner. The plugin adds it to the `setupFiles` of every app whose Vitest config uses `netjes()`, after the app's own setup files. `test: false` turns that off.

A page package's own tests run without the plugin. List the file in their `setupFiles`, so `createTestApp()` and Testing Library work with fake timers there too:

```ts
setupFiles: ['netjes/testing/vitest']
```

- It defines a `jest` global through which Testing Library moves Vitest's fake timers on. `waitFor` and `findBy…` then work under `vi.useFakeTimers()`. So does user-event, when its user is created with `userEvent.setup({ advanceTimers: vi.advanceTimersByTime })`. With real timers the global reads `undefined`, though `'jest' in globalThis` stays true. See [Fake timers](../guides/testing.md#fake-timers).
- It reads the app's query defaults from `inject('netjes:query')`, which the plugin provides, for `createTestApp()`.

Under Vitest 5, an inline project in `test.projects` that shares the Vite server of the config declaring it gets neither setup file. With `sharedViteServer: false` in the root's `test` options it gets them as any config does. See [Vitest](../guides/testing.md#vitest).

## `netjes/vitals`

Core Web Vitals, measured with the `web-vitals` package. The app installs it with `npm install web-vitals`.

#### `useReportWebVitals`

```ts
function useReportWebVitals(callback: (metric: WebVitalsMetric) => void): void;

type WebVitalsMetric = Pick<Metric, 'name' | 'value' | 'rating' | 'delta' | 'id' | 'navigationType'> & { route: string | null };
```

Calls `callback` with each Core Web Vital of the page load (CLS, FCP, INP, LCP, TTFB), like Next.js's `useReportWebVitals`. Each metric carries the route pattern of the page the document was loaded on. A component that subscribes late also gets the metrics measured before it.

#### `WebVitals`

```ts
function WebVitals(): null;
```

Sends the page load's Core Web Vitals to the server with `navigator.sendBeacon`. The server records them as `netjes.web_vitals.*` histograms when `NetjesOptions.CollectWebVitals` is on. Without it, the component sends nothing. Each measurement is sent once, even when the component unmounts and mounts again.

Render it once, in the root layout. See [Deployment](../guides/deployment.md).

## `netjes/service-worker`

Offline pages for the app's own service worker. The module has no dependencies and no framework code, for a worker type-checked with the `WebWorker` library. The main entry never imports it. [Offline pages](../guides/offline.md) explains how it works, what it stores and for whom.

#### `offlinePages`

```ts
function offlinePages(options?: OfflinePagesOptions): OfflinePages;

type OfflinePagesOptions = {
  fallback?: string;        // a page for a page load with no stored copy while offline, from the app's root: '/offline'
  networkTimeout?: number;  // milliseconds before a stored copy is shown; default 3000, 0 waits for the network
  basePath?: string;        // the app's base path, as netjes({ basePath }) sets it; default ''
};

type OfflinePages = {
  install(event: OfflineExtendableEvent): void;
  activate(event: OfflineExtendableEvent): void;
  handle(event: OfflineFetchEvent): boolean;
  message(event: OfflineMessageEvent): boolean;
  keep(urls: string | readonly string[]): Promise<void>;
  clear(): Promise<void>;
};
```

Pass the worker's events to it:

```ts
import { offlinePages } from 'netjes/service-worker';

const offline = offlinePages({ fallback: '/offline' });
self.addEventListener('install', (e) => offline.install(e));
self.addEventListener('activate', (e) => offline.activate(e));
self.addEventListener('fetch', (e) => { if (offline.handle(e)) return; });
self.addEventListener('message', (e) => offline.message(e));
```

The event types (`OfflineExtendableEvent`, `OfflineFetchEvent`, `OfflineMessageEvent`) are the parts of the browser's `ExtendableEvent`, `FetchEvent` and `ExtendableMessageEvent` that it uses, so the browser's events fit them.

- `install` stores the `fallback` page, fetched without cookies, and its assets. It fails the installation when the page does not answer a 200 without a redirect.
- `activate` drops the assets that neither a stored page nor the fallback lists.
- `handle` answers same-origin `GET`s below the base path and returns `true` for them. Anything else, event streams included, it leaves alone and returns `false`.
- `message` handles `{ type: 'netjes:keep', urls }`, the message `keepOffline()` sends. It answers on `event.ports[0]` with `{ type: 'netjes:done' }` once the pages are stored, or `{ type: 'netjes:failed' }`. It returns `false` for any other message.
- `keep(urls)` fetches and stores the document, the payload and the assets of each page. Write the paths from the app's root. It rejects when the browser has no Web Locks, a page was not marked, the network failed, or a built asset could not be stored. It also rejects when the pages did not all land in one visitor's cache. That cache must still be the only one at the end, so a change of visitor or a clear meanwhile makes it reject.
- `clear()` deletes every page cache, not the fallback and not the assets. The client's `clearOffline()` does the same from the page, by name, without the worker.

`handle` answers these requests:

- Page loads.
- The client router's payload requests.
- Files under `/assets/` named as Vite names its built files, with their content hash and without a query. The worker goes by the name alone.

A page goes network first, then the stored copy, then the fallback for a page load, then a network error. A built asset comes from the cache first, then the network, without cookies.

`handle` stores what the server marked with `X-Netjes-Offline: 1`:

- It keeps one cache per visitor, named `netjes-offline:<registration scope>:pages:<X-Netjes-Offline-Scope>:<random id>`.
- It stores a page only into the cache that existed, alone, when the request began.
- A page for another visitor deletes every page cache first.
- A page cache is known by its whole name, so a nested app's caches are never taken for its own.
- Its steps on the page caches run one at a time under a Web Lock, network requests outside it. Without Web Locks it stores and serves no pages.

A marked page whose visitor had no cache when its request began is not stored. The worker then makes one more request for it in the background, only when the answer is otherwise storable (a marked 200 not reached through a redirect) and its body arrived in full. Its visitor must also have a cache once the answer arrives: the first after a change, or one still on its way when another page opened it.

The second request is an ordinary one and is never asked for again. Its answer is stored only when it is a marked 200 with a complete body. Its visitor's cache must also have existed, alone, as the request began, and not been deleted on its way. A visitor whose cache existed as the original request began gets no second request, even when a clear deleted that cache on the way. See [Whose pages they are](../guides/offline.md#whose-pages-they-are).

What the worker promises, and what it leaves to the app, are in [Offline pages](../guides/offline.md#what-it-promises).

## `netjes/vite`

```ts
export default function netjes(options?: NetjesPluginOptions): PluginOption[];
```

The Vite plugin. It sets up React, Tailwind CSS, the page module map, the query client, Vitest defaults, and the client and server builds. Its options are in [Vite plugin](vite-plugin.md).

## Internal entry points

The plugin and the .NET app import these, not app code.

| Import | What it is |
|---|---|
| `netjes/client-entry` | The browser entry the plugin builds. |
| `netjes/server-entry` | The server entry. It exports `render` and `renderToStream`, which the sidecar calls with a page payload. |
| `netjes/sidecar` | The Node sidecar, `sidecar/server.mjs`, which the .NET app starts and supervises. |

The payload format is internal and changes between versions. To render a page's document in a test, use [`renderDocument`](#renderdocument).

The client entry runs these steps in order:

1. Turns zod's compiled parsers off; see [zod in the browser](../guides/security.md#zod-in-the-browser).
2. Reads the page payload.
3. If the page has a `beforeInteractive` [`<Script>`](#script), waits until the shell is parsed and runs that script's external files, before the page's modules.
4. Hydrates the document, or renders it when no sidecar was ready.
5. Receives streamed deferred values.
6. Starts the client router, which sets `data-netjes-hydrated` on `<html>`.

`data-netjes-hydrated` is public. The router sets it, empty, once React has hydrated or rendered the page and the router has registered as the page's action client. Suspense content can still follow. End-to-end tests wait for the mark before they click; see [testing](../guides/testing.md#wait-for-hydration).

- The server never renders it, a client navigation keeps it, and the router removes it if it unmounts.
- The name is reserved: an app does not set, change or remove it.
- A stylesheet or a browser DOM snapshot of `<html>`'s attributes sees it.

The route announcer is public too. After a client navigation to another path or query, the router writes the new page's name into a visually hidden live region:

```html
<div aria-live="polite" aria-atomic="true" data-netjes-route-announcer=""></div>
```

- The name is the page's title, else its first `h1`, else its path. It is written only when it differs from the previous page's name.
- The router renders it after the app's content, in the browser only, once the page has hydrated. The server's HTML lacks it.
- It has no role, so `getByRole('status')` does not find it. An end-to-end test finds it by its attribute; see [Focus and announcements](../guides/routing.md#focus-and-announcements).
- The attribute is reserved. A test that reads a whole container's text, such as `body`, gets the region's text too.

## The generated module

The app writes `generated/netjes.ts` from its C# types and page files when it starts in development mode (`TypesFile`). `netjes generate` writes it too; see [Generated types](../guides/data-loading.md#generated-types). Next to a zod schema and a type per C# type, it exports:

| Export | What it is |
|---|---|
| `pages` | Each page's props schema by pattern, for `definePage`. |
| `layouts` | Each layout loader's props schema by folder, for `defineLayout`. Only when the app has layout loaders. |
| `sharedProps` | The shared props schema, for `useSharedProps`; `z.unknown()` without `UseSharedProps<T>`. |
| `api` | `{ request?, response? }` schemas of each JSON minimal API, keyed `'GET /api/...'`. |
| `endpointUrl(key, params?, search?)` | The URL of one of the app's endpoints, values encoded, without the base path. Pass it through [`useHref`](#usehref). |
| `EndpointParams`, `EndpointKey` | The route and query values each endpoint binds, typed from its C# handler, and its keys as a type. |
| `forms` | The `[FromForm]` schema of each page action, by pattern. |
| `serverActions` | A typed `ServerAction` per `MapAction`, by name. Only when the app has server actions. |
| `route(pattern, params?, search?, options?)` | The URL of a page, values encoded, typed by pattern. `options` is `{ hash }`: the id of an element on the page, added as a `#fragment`. |
| `Route` | The URLs the pages serve, as template literal types. |
| `Href` | `Route` with a query or fragment (`?…`, `#…`), and `http(s):`, `mailto:` and `tel:` URLs. Also a zod schema of the same name, for `Href.parse(value)`. The schemas use it for each C# `Netjes.Href` property ([Links from C#](../guides/data-loading.md#links-from-c)). The file declares the schema, `isHref` and `routePatterns` right after its imports, ahead of the schemas that use it. |
| `isHref(value)` | Whether a string is an `Href`, by the rules of [`isRouteHref`](#isroutehref). |
| `RouteParams`, `RoutePattern`, `routePatterns` | The parameters per pattern, the patterns as a type, and the patterns as an array. |

```ts
// `undefined` as `search` gives `options` without a query
route('/docs/[...path]', { path }, undefined, { hash: 'keys' });
```

`endpointUrl()` takes the method and route as `key`, as in `api`. Keys exist for:

- Each method of a JSON endpoint of the app, except `HEAD`.
- `GET` of any other endpoint that answers it.
- `POST` of any other endpoint that accepts a posted form.

`search` adds query values the endpoint does not bind. See [Endpoint URLs](../guides/data-loading.md#endpoint-urls) and [A form that downloads](../guides/actions-and-forms.md#a-form-that-downloads):

```tsx
<Form method="post" action={endpointUrl('POST /users/{id}/export', { id })}>
```

In a page package, pass the URL through the package's `useHref` to the core `<Form>`, since the package's `Form` takes only its pages.

No key exists for pages, page actions, server actions, endpoints that name no HTTP method (`app.Map`, `MapHealthChecks`), fallbacks, static assets, MVC conventional routes and Netjes's own endpoints. `MapSitemap` and `MapRobotsTxt` have keys.

In an app that mounts page packages, the route exports are `routePatterns`, `RouteParams`, `Route`, `route()` and `Href`. They hold every page, the packages' pages included, at the URL where it is mounted, with the prefix's parameters first:

```ts
route('/[tenant]/help/articles/[slug]', { tenant, slug })
```

The map exports are `pages`, `forms`, `layouts`, `api`, `EndpointParams` and `serverActions`. They hold only what the app maps itself, its own prefixed pages included. A package adds no schema to the app's file and renames none of the app's.

One exception is an export the package adds with `AddTypeScriptExport`. Its schemas are in the app's file too, and a C# type of the app's cannot take its name. A type inside it that is named like one of the app's gets another name in the app's file; see [A page package's file](#a-page-packages-file).

A page the app replaces with `.Override()` renders with the package's loader, so its props schema is in the package's file.

TanStack Query's hooks, such as `useQuery` and `useMutation`, come straight from `@tanstack/react-query`. Netjes provides the client; see [Server state](../guides/data-loading.md#server-state-with-tanstack-query).

### A page package's file

A page package ships a generated file of its own. The app the package is developed in writes it with `.WriteTypes(path)` on the package's mount; see [C# API](csharp-api.md#pagepackagebuilder):

```csharp
app.MapHelpCenter("/help").WriteTypes("../HelpCenter/generated/netjes.ts");
```

The file is the same wherever an app mounts the package. It has the exports above, except:

| Export | In a page package's file |
|---|---|
| `pages`, `forms`, `RouteParams`, `routePatterns`, `Route`, `route()` | The package's own pages, by their URL below the mount (`/articles/[slug]`, `/` for the mount's own page), without the prefix's parameters. `route()` returns a `MountHref`. |
| `layouts` | The package's layout loaders, by their folder in the package: its pages folder, then the folder below the mount (`app/(center)`). |
| `api`, `EndpointParams`, `endpointUrl()` | The endpoints mapped through the mount, by method and route below it (`POST /feedback`), without the prefix's values. `endpointUrl()` gives a URL below the mount: pass it through the file's `useHref`. |
| `serverActions` | The server actions mapped through the mount, by name. |
| `sharedProps` | `z.unknown()`, because a package does not know the app's shared props. |
| `MountHref` | What the file's `Link`, `Form`, `SubmitButton` and `useRouter` take: the package's routes below the mount, with a query or fragment (`?…`, `#…`). |
| `Link`, `Form`, `SubmitButton`, `useRouter`, `usePathname`, `useHref` | Made by [`mounted`](#mounted)`<MountHref>(name)` for the package. Each puts the mount in front of its href. |
| `Href`, `isHref` | `Href` is the core [`Href`](#href) type, which is the app's once the app's file has registered it. `isHref` checks the shape alone, by the rules of [`isHrefShape`](#ishrefshape). A URL from the C# side is already the app's URL, with the mount in it. Pass it to the core `Link`. |

An export the package adds with `AddTypeScriptExport` on its mount, such as `blocks`, is in both files. With `appOnly: true`, it is in the app's file alone; see [C# API](csharp-api.md#pagepackagebuilder).

The file declares no `module 'netjes'`, so it and the app's file type-check in one program.

These names are taken in the package's file alone: `MountHref`, `Link`, `Form`, `SubmitButton`, `useRouter`, `usePathname`, `useHref`, `mounted` and `isHrefShape`. A C# type with one of them gets another name in the package's file only.

## netjes/og

`new ImageResponse(element, { width, height, fonts, loadAdditionalAsset })` returns a PNG `Response` from JSX in a server-side [social image generator](../guides/metadata.md#generated-social-images). Import it from `netjes/og`. Use `MetadataImageProps<T>` from `netjes` to describe the route parameters and C# loader props the generator receives. `netjes/og` does not run in the browser.
