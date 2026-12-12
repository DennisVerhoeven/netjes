# React API

Every export of the npm package `netjes`, by entry point, with its signature and what it does. The guides show how the pieces fit: [Routing](../guides/routing.md), [Data loading](../guides/data-loading.md), [Actions and forms](../guides/actions-and-forms.md), [Images](../guides/images.md), [Metadata](../guides/metadata.md) and [Testing](../guides/testing.md). The C# side is in the [C# API](csharp-api.md).

## Entry points

| Import | What it holds |
|---|---|
| [`netjes`](#netjes) | Components, hooks and functions for pages: links, forms, server actions, images, scripts, metadata types, a page package's links below its mount, and the hashes a Content-Security-Policy lists for Netjes's inline scripts |
| [`netjes/zod`](#netjeszod) | `deferred()`, the zod schema for `Page.Defer` values |
| [`netjes/testing`](#netjestesting) | `createTestApp()`, the harness for component and page tests, and `renderDocument()` and `inlineScriptHashes()` for a page's whole document |
| [`netjes/testing/setup`](#netjestestingsetup) | A Vitest setup file that unmounts what each test rendered |
| [`netjes/testing/vitest`](#netjestestingvitest) | A Vitest setup file for fake timers and the app's query defaults |
| [`netjes/og`](#netjesog) | `ImageResponse`, a PNG `Response` from JSX for social images |
| [`netjes/vitals`](#netjesvitals) | Core Web Vitals: `useReportWebVitals()` and `<WebVitals />` |
| [`netjes/service-worker`](#netjesservice-worker) | `offlinePages()`, offline pages for the app's own service worker |
| [`netjes/vite`](#netjesvite) | The `netjes()` Vite plugin |
| [`netjes/client-entry`, `netjes/server-entry`, `netjes/sidecar`](#internal-entry-points) | Used by the plugin and the .NET app, not by app code |

The package also has the `netjes` command ([the netjes command](cli.md)). The app's own `generated/netjes.ts` is described under [The generated module](#the-generated-module).

Output-cache tags are server-only. Add them in a C# loader or service with [`WithCacheTags` or `IPageCacheTags`](csharp-api.md#ipagecachetags). They aren't part of the React payload or the TanStack Query cache.

## `netjes`

### Pages and layouts

#### `definePage`

```ts
function definePage<Schema extends StandardSchemaV1>(
  schema: Schema,
  Page: ComponentType<StandardSchemaV1.InferOutput<Schema>>,
): FunctionComponent<Record<string, unknown>>;
```

Declares a page whose props, sent by its C# loader, are validated before it renders. The component gets the parsed, typed props. Props the schema rejects throw `Invalid props: <issues>` to the nearest error boundary. Use the generated schema: `export default definePage(pages['/blog/[slug]'], function Post({ post }) { ... })`. Any [Standard Schema](https://standardschema.dev) works (zod, valibot, arktype), as long as it validates synchronously.

#### `defineLayout`

```ts
function defineLayout<Schema extends StandardSchemaV1>(
  schema: Schema,
  Layout: ComponentType<StandardSchemaV1.InferOutput<Schema> & LayoutProps>,
): FunctionComponent<LayoutProps & Record<string, unknown>>;
```

The same for a layout with a C# layout loader (`MapLayoutLoader`): its props are validated (`Invalid layout props: ...`) and the component gets them next to `children` and `params`. Use the generated schema: `defineLayout(layouts['app/docs'], function DocsLayout({ toc, children }) { ... })`.

#### `LayoutProps`

```ts
type LayoutProps = { children: ReactNode; params: Params };
```

The props of every layout component. A layout with parallel routes also gets each slot as a prop named after its folder ([Parallel routes](../guides/routing.md#parallel-routes)).

#### `ErrorPageProps`

```ts
type ErrorPageProps = { error: Error & { status?: number; withheld?: boolean }; reset: () => void };
```

The props of an `error.tsx`: what was thrown, and `reset()` to try again. `error.status` is the HTTP status of a server answer behind the error. `error.withheld` is true when `error.message` is a stand-in that Netjes wrote in place of a message it does not show, so an error page renders the message only when `!error.withheld`. `reset()` renders the segment again after an error a segment's boundary caught; on an error page the server rendered it loads the page from the server again (`router.refresh()`); on the page the router's own boundary shows it does nothing, so offer a link or a full reload there. What the error holds depends on where it came from:

- **The server rendered the error page** for an exception in a loader, an action without JavaScript or the render: `status` is the response's status, 500 or a `BadHttpRequestException`'s. With error details on ([`IncludeErrorDetails`](options.md#rendering-and-the-sidecar), on in the Development environment), `message` and `stack` are the exception's. With them off, `message` is the status's reason phrase, such as `Internal Server Error`, `withheld` is true and `stack` is undefined.
- **The server rendered the error page for a status alone**, such as `Page.Forbidden()` in a folder without a `forbidden.tsx`, or an empty 400 from binding: `message` is the status's reason phrase, such as `Forbidden`, in every environment, and it is not withheld. `stack` is undefined.
- **An error thrown in the browser**, caught by a segment's `error.tsx`, or by the router's own boundary, which hands it to the root `app/error.tsx`: the error as it was thrown, with its own class, message and stack, and no `status` unless it is a `ServerActionError`. A thrown string becomes an `Error` with that text. Any other thrown value becomes an `Error` with the message `Something went wrong`, and `withheld` true.
- **A server action that failed**: a [`ServerActionError`](#serveractionerror), with the status of the server's answer, withheld when the server sent no message.
- **A `Page.Defer` value that failed**, read with `use()`: with error details on, the exception's message; with them off, `Something went wrong`, and `withheld` true. An exception whose message is empty reads as withheld in any environment. A value that did not arrive within `StreamTimeout` (`The value did not arrive in time`), one whose task was cancelled (`The value was cancelled`) and one whose navigation stream ended first carry Netjes's own message, which is not withheld.

`withheld` is not a development switch. It says whether this message stands in for another, so in production an error thrown in the browser keeps its own message, and the reason phrase for a status alone is not withheld; in development, with error details on, the server withholds nothing. Netjes sets it only on the errors it builds, as it does `status`, but an error class of the app's own with a `withheld` property of its own reads the same way.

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

An `<a>` that navigates on the client; a `ref` gets the `<a>` element. It puts its `href` under the base path, and sets `aria-current="page"` when it goes to the page on screen: the same path, with one trailing slash ignored, and the page's values for every query parameter the link names, in any order. Parameters the link leaves out do not count, unless `exactQuery` is set: then the page's query has to be the link's, the same parameters with the same values in any order, as a list's paging and sort links need. A link with a `#` or with a scheme or host of its own is never marked. An `aria-current` prop wins, `undefined` included. Modified clicks, other mouse buttons, a `target` other than `_self`, `download` and URLs on another origin behave like a plain link. After a navigation to another page, the router announces the page in a live region, when its name differs from the previous page's, and starts the focus over at the top of the document; the element a `#fragment` names takes the focus instead, and `scroll={false}` keeps it on the link while the link has it. `historyState` gives the entry the link opens its first [`useHistoryState`](#usehistorystate) values. See [Links](../guides/routing.md#links) and [Focus and announcements](../guides/routing.md#focus-and-announcements).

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

The client router. `push` and `replace` navigate, adding or replacing a history entry. `prefetch` loads a page ahead, as a link does on hover. `refresh` loads the page on screen from the server again in place: every loader runs, in the same history entry, with the URL's fragment, without scrolling. `back` and `forward` go through history, showing remembered pages without a request. While a [`useNavigationGuard`](#usenavigationguard) holds, `push`, `replace`, `back` and `forward` ask it first; the promise of a push or a replace resolves once a guard keeps the page, or as without a guard once one lets it go on. The promises of `push`, `replace` and `refresh` resolve once the router has handed the new page to React, or once the navigation has ended another way (another navigation took its place, a full page load, a refused URL, a failure that kept the page, which [`useNavigation`](#usenavigation) reports), so the old page can still be on screen then; `refresh` does not reject when it fails; inside a transition of the app's own, such as a form action, React shows the new page once that transition has ended. Code that needs the new page runs in an effect ([`useRouter`](../guides/routing.md#userouter)). `historyState` gives the entry `push` or `replace` adds or replaces its first [`useHistoryState`](#usehistorystate) values, over those of a page that stays on screen; the router keeps a copy (`structuredClone`), and a value the browser cannot copy rejects the promise before anything happens. Throws outside a Netjes page.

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

The router's state: `'loading'` during a navigation and `'submitting'` during a form post, with the path and query on their way (without the base path). After a navigation, a refresh or a form post that ended without a page, while the page on screen stayed, `'idle'` carries `error` until the next navigation, refresh or form post starts. `kind` is what failed: `'navigate'` (a link, a GET form, `push`, `replace`, Back or Forward), `'refresh'` (`router.refresh()`, the one a server action asks for included) or `'submit'` (a form post; once the server answered it with a redirect, the post went through, and a failure of the page the redirect leads to is `'navigate'`, with that page's `location`). `status` is the status of the server's answer, or `null` when no answer came, and `location` is the path and query it went to, without the base path. A navigation or a refresh fails this way when no answer comes while the browser is online, or the server answers with a server error (5xx) that is no page; a form post also on any other answer that is no page: an error, or one that is neither an HTML document nor an attachment. While the browser is offline, a navigation or a refresh that gets no answer loads the URL as a document instead. `SubmitError`, its name while only form posts reported a failure, is kept as a deprecated alias; its `action` is now `location`. See [When a navigation fails](../guides/routing.md#when-a-navigation-fails).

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

A value kept with the history entry on screen, by `name`, set like `useState`'s: Back, Forward and a reload bring the entry's value back. A new entry starts from `initial`, or from the value a navigation carried into it (`historyState` on `Link`, `push` and `replace`). A navigation that keeps the page on screen (another query, a fragment, a refresh, a post that stays) keeps its values; one to another page starts over. The value is `initial` on the server and in the render that hydrates the page, so hydration matches; an entry's values show in the same commit, before the browser paints. With a schema, the stored value is parsed by it, and a value it rejects gives `initial`. Values are what `structuredClone` copies, and a value it cannot copy throws in the setter. The setter writes into the entry on screen, and like `useState`'s it keeps working, and stays the same function, through a navigation that keeps the page and its values (a refresh, another query, a fragment, a post that stays, a server action that refreshes the page): `await deleteTicked(ticked); setTicked([])` clears the ticks. Once its page has left (a setter called as the page unmounts), or Back or Forward has gone to another entry, it changes nothing. Like `useState`, `initial` is read on the first render only. The router keeps the keys an app or a library puts in `history.state` itself. See [State per history entry](../guides/routing.md#state-per-history-entry). Throws outside a Netjes page.

#### `useHistoryRestore`

```ts
function useHistoryRestore(callback: () => void): void;
```

Calls `callback` each time the page on screen was shown from memory after Back or Forward: a page the router remembered, which it shows without a request, or the whole document the browser kept in its back-forward cache. A page the router loads from the server does not call it, nor does Back over a fragment link of the page on screen. It calls the `callback` of the latest render, after the page's own effects, so a page that mounts from memory hears it too. A page that has to show what is current calls `router.refresh()` from it ([Refreshing a page Back shows](../guides/routing.md#refreshing-a-page-back-shows)). Throws outside a Netjes page.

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

While `when` is true, holds every client navigation and calls `onAttempt` first: links, `<Form method="get">`, `router.push`, `router.replace`, `router.back`, `router.forward` and the browser's Back and Forward. The navigation waits until `proceed()` or `stay()` is called. For Back and Forward the router first puts the entry back, from the place of each entry it keeps in `history.state`, then asks; `proceed()` goes to the entry the browser went to. A fragment the browser moves to itself (a plain `<a href="#…">`) gets a place too, and a step to an entry an app or a library added or replaced itself (`history.pushState`, `history.replaceState`, `location.replace`) is let through. `proceed()` works whenever it is called, also once `when` is false; a navigation that comes while one waits takes its place, also one that goes at once because no guard holds any more, and the earlier attempt's answers do nothing. A link to a fragment of the page on screen, form posts, server actions, `router.refresh()` and URLs on another origin are not held, nor the page of the app that the server's redirect of a post, an action or a refresh leads to, such as the sign-in page after the session expired. While it holds, `beforeunload` has the browser ask before the document unloads (a reload, closing the tab, a link to another site), except for a navigation the guards let go on. Several guards are asked in turn, the one that started to hold last first, and the first `stay()` ends it. `onAttempt` is the latest render's. See [Holding a navigation](../guides/routing.md#holding-a-navigation). Throws outside a Netjes page.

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

The query string. With a schema, it parses an object of the values (a string each, or an array of strings for a key that repeats) and drops the values the schema rejects, so its defaults and optional fields apply; only a value that stays invalid without them throws. Define the schema at module level. On a page that `netjes export` wrote, it sees no query string, whatever the address bar shows; [static export](../guides/static-export.md#in-the-browser) says what to read there instead. On an output-cached page with `.CacheQueryKeys(...)`, list every key read here, or requests with it are not cached ([query strings a page does not read](../guides/caching.md#query-strings-a-page-does-not-read)).

#### `useParams`

```ts
function useParams(): Params;
function useParams<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The page's route values, catch-all values as arrays (empty for an optional catch-all). A single parameter the request has no value for is `null`, as when a page is rendered with `Page.Render` from an endpoint whose route lacks it. With a schema, parsed by it; a rejected value throws `Invalid route params: ...` to the error boundary, so constrain route values in C#. Define the schema at module level.

#### `useSelectedLayoutSegment`

```ts
function useSelectedLayoutSegment(): string | null;
```

In a layout: the URL segment one level below it, decoded, such as the active tab; `null` at the layout's own page.

#### `useSelectedLayoutSegments`

```ts
function useSelectedLayoutSegments(): string[];
```

In a layout: every URL segment below it, decoded. Route groups do not appear, since they are not in the URL. Outside a layout, the whole path.

#### `useBasePath`

```ts
function useBasePath(): string;
```

The base path the app is mounted under with `UsePathBase`, or `''` at the root. For URLs in your own markup that Netjes does not prefix, such as `<img src={`${basePath}/logo.svg`}>`.

#### `useHref`

```ts
function useHref(href: string): string;
```

`href` under the base path, for a plain `<a href>`, another attribute or a `fetch`: what `<Link>` does for its own. Root-relative paths get the base path unless they already start with it; other URLs are returned as they are.

#### `useLocale`

```ts
function useLocale(): string | null;
```

The request culture the page was rendered in with `AddNetjesLocalization`, such as `'nl'`; `null` without localization. See [Locales](../guides/routing.md#locales).

#### `useAlternateLocales`

```ts
function useAlternateLocales(): { locale: string; href: string }[];
```

The current page's generated alternate locale URLs. Each locale URL routes to the same page pattern. The paths start with `/` and are relative to the app root, without the base path or query string. The list includes `x-default` when available and is empty when the page has no generated alternates. Client navigation updates the list. See [A language switcher](../guides/routing.md#a-language-switcher).

### Offline pages

#### `registerServiceWorker`

```ts
function registerServiceWorker(url?: string): Promise<ServiceWorkerRegistration | undefined>;
```

Call from browser code to register the worker from the [Vite build](vite-plugin.md#service-worker). It defaults to `basePath + '/sw.js'` and uses `basePath + '/'` as the scope. Pass a URL to use a script elsewhere. In development and in browsers without service worker support, it resolves to `undefined`.

`keepOffline()` still uses an existing registration for the app's scope in development.

#### `keepOffline`

```ts
function keepOffline(href: Href | readonly Href[]): Promise<void>;
```

Ask the app's active worker to fetch and store one or more pages. Pass URLs as you would to `Link`, for example `await keepOffline(['/news', '/saved'])`. The promise resolves once the worker acknowledges the request, or immediately when the app has no registration. It rejects if the worker fails or its acknowledgement times out.

#### `clearOffline`

```ts
function clearOffline(): Promise<void>;
```

Deletes the app's stored pages from the page itself. It deletes, with `caches.delete`, every cache the worker named as a page cache: `netjes-offline:<scope>:pages:<visitor>:<id>`, where `<scope>` is the absolute URL of the base path with a trailing `/` (`https://example.com/docs/`), the scope `registerServiceWorker()` registers the worker under, `<visitor>` is the `X-Netjes-Offline-Scope` value (1 to 64 letters, digits, `-` and `_`) and `<id>` is 32 lowercase hexadecimal digits. It goes by the whole name, not its start: the caches of an app nested at `/docs/:pages:x` start with `netjes-offline:https://example.com/docs/:pages:` too, and it keeps them. Then it lists the caches again and deletes any that appeared meanwhile, until a listing shows none, and resolves. The worker keeps one such cache per visitor, so this deletes every visitor's pages. It keeps the fallback page and the built assets (`:shell` and `:assets`), the caches of an app under another base path on the same origin, and any other cache.

It sends the worker no message, needs no registration and no Web Locks, and works in development too. Without Cache Storage it resolves at once. A listing or a delete that throws rejects the promise.

On a device people share, sign the visitor out first, then `await clearOffline()`: once it resolves, nothing of that visitor is stored, and no answer to a request that was on its way when it was called is stored afterwards, the worker's second request for such a page included. A page the server still answers for the signed-in visitor after a clear is stored again, until a page for the next visitor arrives; so is the worker's second request for a page whose visitor had no cache as it began, when that request begins after the clear, but only if the original answer's body was received in full, and only if the second answer itself qualifies for storage: a marked 200 with a complete body, and its visitor's cache there, alone, as the request began and still there when its answer is stored. A sign-out by a form post, where the page's code stops, calls `clearOffline()` before posting, and leaves the rest to the next page, which the server renders for the signed-out visitor.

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

A `<form>` that submits without a full page load and treats the answer like a navigation. A GET form navigates to its action with the fields as the query string. A POST form posts with `fetch`, adds the antiforgery token, follows a redirect or shows the page the server rendered, and leaves a response that is not a page as it is (an HTML document is shown, an attachment downloaded, a failure reported through `useNavigation()`). With a function `action`, React runs it, so `useFormStatus` works; for `useAction`'s `formAction` the server renders a real post to the action, so the form works without JavaScript too. A `ref` gets the `<form>` element. See [`<Form>` in detail](../guides/actions-and-forms.md#form-in-detail).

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

A reference to a C# server action (`app.MapAction(name, ...)`). Call it with a plain object, sent as JSON, or with `FormData`, sent as a form post; pass it to `useAction` for a form. With `options.result`, the result is parsed by that schema. A 422 resolves to `{ ok: false, ... }`; any other failure throws a `ServerActionError`. A call made as the page starts waits up to 10 seconds for the router; with no router on its way, as on the server or in a test outside `createTestApp`'s `Wrapper`, it throws at once ([calls as the page starts](../guides/actions-and-forms.md#calls-as-the-page-starts)). The generated `serverActions` map holds a typed reference, made with this function, for every action.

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

React's `useActionState` for a server action. Pass `formAction` to `<Form action>`. After a failed post without JavaScript, `state` starts as that failure, with the submitted values: status 422 after a failed validation, 429 after a rate limiter refused it with `Page.TooManyRequests`. `onSubmit` is where `useOptimistic` updates go: React keeps them until the action and the page refresh after it have finished. See [`useAction` and `<Form>`](../guides/actions-and-forms.md#useaction-and-form).

#### `ActionState`

```ts
type ActionState<TResult> =
  | { ok: true; result: TResult }
  | { ok: false; status: number; errors: Record<string, string[]>; values?: Record<string, string | string[]> };
```

The value a server action call resolves to: its result, or the validation errors per field (status 422) and, for a form, the submitted values of the fields the action declares. An action that answers `ServerAction.Redirect(...)` or `Ok()` resolves with `result` undefined, whatever its type says.

#### `usePageActionState`

```ts
function usePageActionState(): PageActionFailure | null;

type PageActionFailure = { ok: false; status: number; errors: Record<string, string[]>; values: Record<string, string | string[]> };
```

After the input of the page's action (`MapPageAction`) failed its DataAnnotations or `IValidatableObject` checks: the errors per field (status 422) and the submitted values of the fields the action declares, in the shape of `ActionState`'s failure. The page has been rendered again from its loader, with or without JavaScript, so a field takes its value with `defaultValue={String(failed?.values.name ?? '')}`. After the rate limiter refused the post, with `Page.TooManyRequests` as its `OnRejected`, the same with status 429 and the limiter's message under `errors['']` ([Rate limits](../guides/actions-and-forms.md#rate-limits)). Null on every other render, also after a server action's failure, which `useAction` reads. See [validation in page actions](../guides/actions-and-forms.md#validation-in-page-actions).

#### `ServerActionError`

```ts
class ServerActionError extends Error {
  name: 'ServerActionError';
  readonly status: number;
  readonly withheld: boolean;
}
```

Thrown by a server action call when the server could not run the action or refused it (403, 404, 413, 429, 500, a refused token), as opposed to validation errors. Uncaught in a transition or an action, it reaches the nearest error boundary. Catch it to handle a status on the form, as TaskBoard does for 429. A rate limiter whose `OnRejected` is `Page.TooManyRequests` sends its message with the 429, so `message` can be shown as it is.

`status` is the status of the server's answer. `message` is the message the server sent: the exception's (for a 4xx always, for a 5xx only with error details on), or the reason phrase for a call the server refused, such as `Forbidden`. `withheld` is true when the server sent no message, as for a 5xx with error details off; `message` is then `Server action <name> failed with status <status>`. An answer that is not JSON, such as a proxy's 502 page, gets that message too, but is not withheld.

### Server data

#### `useSharedProps`

```ts
function useSharedProps(): unknown;
function useSharedProps<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The props every page and layout gets from `options.UseSharedProps(...)` in C#. Pass the generated `sharedProps` schema to get them parsed and typed (`Invalid shared props: ...` when they do not match); without a schema they are `unknown`.

#### `usePublicConfig`

```ts
function usePublicConfig(): unknown;
function usePublicConfig<Schema extends StandardSchemaV1>(schema: Schema): StandardSchemaV1.InferOutput<Schema>;
```

The `Netjes:PublicConfig` configuration section, sent with the first document: keys camelCased, values strings. Parse it with a coercing schema (`z.coerce.number()`, `z.stringbool()`); a mismatch throws `Invalid public config: ...`. See [Public configuration](../guides/data-loading.md#public-configuration).

#### `useDraftMode`

```ts
function useDraftMode(): { isEnabled: boolean };
```

Whether the page was rendered in draft mode (`IDraftMode.Enable()` in C#), like Next.js's `draftMode()`. See [Caching](../guides/caching.md).

#### `useNonce`

```ts
function useNonce(): string | undefined;
```

The page's Content-Security-Policy nonce, for inline scripts and styles of your own; `undefined` without a policy, or under one without `{nonce}`. `<Script>` uses it by itself. See [Security](../guides/security.md).

### Content-Security-Policy

#### `CSP_SCRIPT_HASHES`

```ts
const CSP_SCRIPT_HASHES: string;
```

The `script-src` sources that allow Netjes's fixed inline scripts by their hashes, for a policy without a nonce: one `'sha256-…'` per script, in its quotes and separated by spaces, as in `` `script-src 'self' ${CSP_SCRIPT_HASHES}` ``. It is for a policy that JavaScript writes, such as a static host's headers for [exported pages](../guides/static-export.md#deferred-values-and-suspense); in C#, the same value is [`NetjesContentSecurityPolicy.ScriptHashes`](csharp-api.md#netjescontentsecuritypolicy). A fixed script has the same text in every document. In this version there is one, the bootstrap that collects streamed `Page.Defer` values; a Netjes version that changes it or adds such a script changes the value. The scripts that deliver `Page.Defer` values, and React's scripts that reveal Suspense boundaries, differ from render to render, so no hash covers them. React's script for form actions that are functions is left out too, since its text follows the React version. See [Security](../guides/security.md#hash-based).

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

An `<img>` that reserves its space, loads lazily and offers resized copies from `/_netjes/image`: a 1x and a 2x copy for a fixed size, every configured width with `sizes`. SVGs, `data:` and `blob:` URLs are used as they are. A `ref` gets the `<img>` element. With `aspect`, the optimizer cuts the image when an image transformer is registered and [`Images:Aspects`](options.md#netjesimageoptions-netjesimages) lists the aspect. Otherwise CSS crops it, positioned by `focus`. A wrapper component that requires `height` extends `ImageProps`; `ComponentProps<typeof Image>` covers every combination, including an aspect with inferred height. See [Images](../guides/images.md).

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

A script loaded by strategy, like `next/script`: `afterInteractive` and `lazyOnload` do not block the page. Each is added to the document once, by `id` or `src`, except inline `beforeInteractive` code, which the server writes wherever a component renders it. `afterInteractive` adds it after hydration, and `lazyOnload` once the page has loaded and the browser is idle; neither renders anything where it stands. `beforeInteractive` writes it into a server-rendered document, with a `<meta name="netjes-before-interactive">` in the head: inline code where the component stands, which the parser runs as it reaches it, and for a `src` a preload in the head and an inert entry where the component stands. An entry in the shell runs once the shell is parsed, in order with the others, before the page's modules run and the page hydrates; one in a Suspense boundary that streams in later (a `loading.tsx`'s) runs when that part of the page hydrates, so keep these scripts in the shell. A script the browser will not run (`noModule`, a `text/plain` type) is neither preloaded nor waited for. Both the inline script and the entry carry `data-netjes-script`, and the entry is a `type="application/json"` script; the attribute and the meta's name are reserved. A `beforeInteractive` component that mounts in the browser adds its script as `afterInteractive` does. `onLoad` and `onError` are called after the component mounts, once an external script has loaded or failed, and `onLoad` once inline code has run. The page's CSP nonce is added when there is one. See [Third-party scripts](../guides/metadata.md#third-party-scripts-script) and [Code that runs before the first paint](../guides/metadata.md#code-that-runs-before-the-first-paint).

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

Like `next/dynamic`: a component whose module loads on demand, in its own chunk, inside a Suspense boundary. `dynamic(() => import('./Chart.tsx'), { loading: Spinner })`. With `ssr: false` it renders only in the browser, for code that needs `window`. See [Rendering and streaming](../guides/rendering-and-streaming.md).

#### `clientOnly`

```ts
function clientOnly<P extends object>(Component: ComponentType<P>, options?: { fallback?: ReactNode }): ComponentType<P>;
```

A component that renders only in the browser, after hydration; `fallback` (default nothing) on the server and until then. The switch is hydration-safe.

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

The type of `export const metadata` in pages, layouts and special pages. See [Metadata](../guides/metadata.md) for how it is merged and which tags it writes. `metadataBase` writes no tag: the canonical and alternate URLs, `og:url` and the Open Graph and Twitter images resolve against it, under the base path ([The metadata base](../guides/metadata.md#the-metadata-base)).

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

The type of `export const viewport` in pages and layouts, merged from the layouts down to the page, later fields winning. Every document has exactly one `<meta name="viewport">` from it, a `theme-color` tag per color and a `color-scheme` tag. See [The viewport](../guides/metadata.md#the-viewport).

#### `MetadataTitle`

```ts
type MetadataTitle = string | { default?: string; template?: string; absolute?: string };
```

A title, a layout's `template` (`'%s · Site'`) and `default`, or an `absolute` title that skips templates. A `default`, on a layout or a page, goes through the nearest `template` of the layouts above it like a string title, never through the one beside it; a layout's `default` is also the title of the pages below it that set none. See [Titles](../guides/metadata.md#titles).

#### `MetadataImage`

```ts
type MetadataImage = { url: string | URL; width?: number; height?: number; alt?: string };
```

An image for `openGraph.images` or `twitter.images`, which also take a plain URL (a string or a `URL`), and one image or an array of them. `url` is written as `og:image` or `twitter:image`; `width`, `height` and `alt` follow it as `og:image:width`, `og:image:height` and `og:image:alt`, when given; an empty `alt` or a zero `width` or `height` writes no tag. A Twitter image writes only `twitter:image:alt` besides its URL.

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

Filled in by the generated file through declaration merging, which types `Href`: `declare module 'netjes' { interface Register { href: Href } }`.

#### `buildHref`

```ts
function buildHref(
  pattern: string,
  params: Record<string, unknown>,
  search?: SearchParamsInput,
  options?: { hash?: string | undefined },
): string;
```

The URL of a route pattern written in file syntax (`/blog/[slug]`, `/docs/[...path]`, `/shop/[[...filters]]`), with every segment value encoded and catch-all values taken as arrays, followed by the query from `search` and the fragment from `options.hash`. A missing or empty required value throws `netjes: route '<pattern>' needs the parameter '<name>'`. A value or a catch-all entry that is `.`, `..` or `''` throws `netjes: route '<pattern>' cannot take '<value>' for the parameter '<name>'`: a browser would resolve it to another path, and an empty first entry under `/[...slug]` would make `//host`, another site. `hash` is the id of an element on the page: one leading `#` is dropped and the rest is percent-encoded (`'über-uns'` gives `#%C3%BCber-uns`); with nothing left, no fragment is added. For example, `buildHref('/docs/[...path]', { path: ['guides', 'caching'] }, undefined, { hash: 'keys' })` is `/docs/guides/caching#keys`. The generated `route()` calls it with typed parameters.

#### `buildEndpointUrl`

```ts
function buildEndpointUrl(
  template: string,
  values: Readonly<Record<string, unknown>>,
  search?: SearchParamsInput,
  endpoint?: string,
): string;
```

The URL of one of the app's endpoints from its route template as the generated file writes it: literals as they are, with `%`, `{`, `}`, `#` and `\` encoded, and `{name}`, `{name?}`, `{name=default}` (the default encoded), `{*name}` and `{**name}`, without constraints. Each route value is encoded with `encodeURIComponent`; a `{**name}` value keeps its slashes. A value that would leave a segment `.` or `..`, or a `{**name}` value with such a piece or an empty piece before its end (`'/x'`, `'a//b'`), throws `netjes: endpoint '<endpoint>' cannot take '<value>' for the route value '<name>'`: a browser and `fetch` resolve a dot segment before sending (`/api/posts/../likes` is `/api/likes`), and under `/{**path}` a leading `/` would make `//host`, another site. A missing, `null` or `''` optional value drops its segment, or its part with the `.` before it; a missing value with a default is filled in, unless it is a whole segment at the end, which is left out (`/openapi/{doc=v1}.json` keeps `v1`); a missing, `null` or `''` required value, or an optional one whose segment is followed by one that stays (`x` in `/a/{x?}/b`, or in `/a/{x?}/{y?}` with `y` given), throws `netjes: endpoint '<endpoint>' needs the route value '<name>'` (the template when `endpoint` is not given). The values the template does not name are the query string, followed by `search`. The result is root-relative, without the base path: `buildEndpointUrl('/api/items/{id}', { id: 'a b', v: 2 })` is `/api/items/a%20b?v=2`. The generated `endpointUrl()` calls it with typed values ([Endpoint URLs](../guides/data-loading.md#endpoint-urls)).

#### `SearchParamsInput`

```ts
type SearchParamsInput = Record<string, SearchValue | readonly SearchValue[]>;
```

The query of `buildHref`, `route()`, `buildEndpointUrl` and `endpointUrl()`. An array repeats the key; `null` and `undefined` are left out.

#### `SearchValue`

```ts
type SearchValue = string | number | boolean | null | undefined;
```

One query value.

#### `isRouteHref`

```ts
function isRouteHref(value: string, patterns: readonly string[]): boolean;
```

Whether a URL is one of the app's pages (by route pattern), a link within the page (`?…`, `#…`), or an `http(s):`, `mailto:` or `tel:` URL. `//host` and `/\host` are not, and neither is any URL that holds an ASCII control character or starts or ends with a space: browsers drop those characters, so `/\t/evil.example` goes to `evil.example`. The generated `isHref()` and `Href` schema call it. A root-relative URL has to match a pattern, which a C# `Netjes.Href`, checked for its shape only, does not ask.

#### `isHrefShape`

```ts
function isHrefShape(value: string): boolean;
```

Whether a URL has the shape of a link, by the rules of a C# `Netjes.Href`: [`isRouteHref`](#isroutehref) without the match against the app's patterns. A root-relative URL (`/…`, but not `//…` or `/\…`), a link within the page (`?…`, `#…`) and an `http(s):`, `mailto:` or `tel:` URL pass, with no ASCII control character and no space at either end. A page package's generated file, which cannot know the app's pages, checks its `Href` schema with it.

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

The links, forms and router hooks of the page package `name`, its npm name, bound to where the app mounted it with `MapPagePackage` ([C# API](csharp-api.md#pagepackagemount)). A package's generated file calls it once, `export const { Link, Form, SubmitButton, useRouter, usePathname, useHref } = mounted<MountHref>('@netjes-examples/help-center')`, and the package's pages link to its own pages as if it were mounted at the root. Each reads the package's URL for the page on screen from the payload's `mounts` and puts it in front of the href, then the base path as the core components do: `/articles` goes to `/help/articles`, or `/acme/help/articles` under `/[tenant]/help` for the tenant `acme`, and `/` to the mount itself. A link within the page on screen, `?page=2` or `#top`, passes through as it is. It reads the mount from the page being rendered, so two renders at once, of two tenants, each link below their own. `usePathname` gives the path below the mount, `/articles` for `/help/articles` and `/` for the mount itself (a page outside the mount gets its whole path), and `useHref` gives an href below the mount, under the base path, for a plain `<a>`, another attribute or a `fetch` of a mount-relative `endpointUrl()`. `aria-current` works as on the core `<Link>`.

A mounted href that does not start with one `/`, `?` or `#` throws `netjes: '<href>' is no link below the mount of '<name>'`: another host (`//host`, `/\host`), a scheme (`https:`, `javascript:`), a relative URL, and an href with a control character, a space at either end, or a `.` or `..` segment in its path, also written `%2e` or after a `\`, which would climb out of the mount. Link to another site, or to the app's own pages, with the core `Link`, as for the app-absolute hrefs a C# loader sends. On a page that has no value for one of the prefix's parameters, a page outside a `/[tenant]/help` mount for instance, the components and hooks other than `usePathname` throw `netjes: '<name>' is mounted at a prefix with a value, and this page has none for it`, and in an app that did not mount the package, `netjes: the page package '<name>' is not mounted`.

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

A folder's segment files in the page payload, outermost first. Useful when inspecting payloads in tests.

#### `SeededQuery`

```ts
type SeededQuery = { key: readonly unknown[]; data: unknown; updatedAt: number };
```

A TanStack Query entry seeded by `.WithQuery(key, data)` in C#; `updatedAt` is in Unix milliseconds, on the server's clock.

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

The [Standard Schema](https://standardschema.dev) interface that zod, valibot, arktype and others implement, which every schema-taking API here accepts. Netjes validates synchronously: an async schema throws.

## `netjes/zod`

The only module that imports zod, so an app on another schema library does not need it.

#### `deferred`

```ts
function deferred<Schema extends z.ZodType>(schema: Schema): z.ZodType<PromiseLike<z.output<Schema>>, Promise<unknown>>;
```

The schema of a `Page.Defer` prop (`Deferred<T>` in C#): a thenable for React's `use()` whose value is validated by `schema` when it arrives. A value that does not match rejects with `Invalid deferred value: ...`, which reaches the error boundary. The generated schemas use it for every `Deferred<T>` property. It returns the same thenable for the same value and schema on every render, so `use()` does not suspend again.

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

The value `deferred()` parses to: a thenable that records `status`, `value` and `reason` the way React's `use()` reads them. It is not a `Promise`, which would make zod treat the whole schema as async. A value nobody reads does not surface as an unhandled rejection.

## `netjes/testing`

The harness for testing components and pages with Vitest and Testing Library ([Testing](../guides/testing.md)). The router in it is a fake: it records what the component asked for and moves to the new URL, but loads nothing. A [`useNavigationGuard`](#usenavigationguard) that holds is asked about a push or a replace first, which is recorded once the guard lets it go on; `back` and `forward` are recorded without asking. `renderDocument` renders a page's whole document instead, as the server sends it to a crawler.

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

Links and `router.push` move to the new URL, so hooks see it, and are recorded. Form posts are recorded with their fields. Server action calls are recorded and answered by `actions[name]`; an action without an answer succeeds with no result, and a failure other than a 422 throws a `ServerActionError` with the answer's `message`, withheld when it has none. Components inside the `Wrapper` call actions from effects as they mount, layout effects included; a call outside any `Wrapper` throws at once ([answering server actions](../guides/testing.md#answering-server-actions)). The default antiforgery token is a test token. The `QueryClient` starts from the app's `netjes({ query })` defaults, which the plugin hands to the tests, with the harness's over them: failed queries and mutations are tried as often as in the app, with no wait between the tries (`retryDelay: 0`), and no query's data is garbage-collected (`gcTime: Infinity`). The test's `defaultOptions` go over both ([queries that fail](../guides/testing.md#queries-that-fail)). `mounts` gives each mounted page package's URL for the page, by npm name and without the base path, as the server sends it, for the components and hooks of [`mounted`](#mounted). `historyState` seeds the [`useHistoryState`](#usehistorystate) values of the entry on screen; a value a component sets is kept, and a push or a replace keeps the values of a page that stays (the same path), starts another page over, and sets what it carries on top, as the router does ([History state](../guides/testing.md#history-state)). `useHistoryRestore` never calls back: the fake router shows no page from memory.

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
  modules?: Record<string, () => Promise<unknown>>;  // the pages map, keyed '/app/...' and '/<package>/app/...'; default netjes()'s
  signal?: AbortSignal;                              // stops the render, which rejects with its reason
  head?: DocumentHead;                               // the links to the app's icon and manifest files, { icons, manifest }
  siteUrl?: string;                                  // NetjesOptions.SiteUrl, the base of relative metadata URLs
};
```

Renders the document of `page`, a file of the pages map named from the app's root (`'app/blog/[slug]/page.tsx'`), as the Node sidecar renders it for a crawler, and resolves with its HTML, from `<!DOCTYPE html>` to `</html>`: the page inside the layouts the server wraps it in, with the head, Netjes's inline scripts and the payload. It builds the payload's route and segments from the pages map by the server's rules, and takes everything else from `options`; no C# runs. It waits for every Suspense boundary, and a Promise in the props or a layout's props is a `Page.Defer` value: rendered in place once it resolves, left as its Suspense fallback when it rejects, and waited for while it is pending, until `signal` aborts. The head has the one viewport tag every document has, and the links to the metadata files only when `head` gives them. What the server adds and `options` cannot set is left out: the build's stylesheets and scripts, development styles, the query entries a loader seeds with `.WithQuery`, metadata from C#, an antiforgery token, the locale, draft mode, the base path and the image optimiser's settings.

It renders a page file and the `not-found`, `error`, `forbidden`, `unauthorized` and `global-error` files, with the status the server gives them (404, 500, 403, 401 and 500) unless `status` sets another, and their props as given. A boundary file renders inside the layouts down to its own folder, as the server renders it in place of a page in or below that folder, but with a `null` route in the payload, and a section's own `forbidden` or `unauthorized` file inside the section's layout, which the server leaves out for a user who fails the section's layout loader's authorization. With `mounts`, such as `{ '@acme/help-center': '/(marketing)/help' }`, the files of each page package in the pages map go into the app's folders under the prefix, by the server's rule: an app page in `app/(marketing)/help/(center)/` renders inside the package's layouts there, and a package's page, named by its id (`'@acme/help-center/app/contact/page.tsx'`), inside the app's layouts above the mount. The payload's `mounts` holds each prefix's URL for `params`, `null` where they lack a value; `url` stays `'/'` unless it is given. A package's pages folder is the one `netjes({ packages })` lists, or `app`. It rejects a file of a package that `mounts` leaves out, a prefix `MapPagePackage` refuses, and segment files of two sources in one folder, as the server does.

It rejects a file that is not in the pages map (naming the files it can render), any other file, a page in or below a folder with a parallel route slot, props for a layout the page does not have, and a DOM environment: run it under `// @vitest-environment node`, with the `netjes()` plugin, which provides the pages map, the app's folder and the query shell, also when `modules` is given ([the document](../guides/testing.md#the-document)).

#### `inlineScriptHashes`

```ts
function inlineScriptHashes(html: string): Promise<string[]>;
```

The hash-sources of the inline scripts in `html` that a browser runs and checks against a Content-Security-Policy's script sources, each `'sha256-…'` in its quotes, as a policy lists them and as `CSP_SCRIPT_HASHES` holds Netjes's: one per script element without `src` that has text and no type, a JavaScript type, `module`, `importmap` or `speculationrules`, hashed as a browser hashes it, from its text with each line break as LF. Each hash is listed once, in the order of the first script with it. Data blocks, such as the page payload (`type="application/json"`), and classic scripts with `nomodule` are left out. It runs in any environment. It sees only the scripts in `html`: a document from `renderDocument` is a crawler's, without the scripts React streams to reveal a Suspense boundary for a visitor, and the inline code of an `afterInteractive` or `lazyOnload` `<Script>`, which `<Script>` adds in the browser, is in no document; a `beforeInteractive` one's is ([the document](../guides/testing.md#the-document)).

## `netjes/testing/setup`

A Vitest setup file that runs Testing Library's `cleanup()` after each test. The `netjes()` plugin registers it when `@testing-library/react` is installed and the app's Vitest config sets no `setupFiles` of its own; list it in `setupFiles` yourself when it does.

The plugin also adds [`netjes/testing/vitest`](#netjestestingvitest) to the `setupFiles` of every app whose Vitest config uses `netjes()`, unless it passes `test: false`.

## `netjes/testing/vitest`

A Vitest setup file for what the test harness needs from the runner. The plugin adds it to the `setupFiles` of every app whose Vitest config uses `netjes()`, unless it passes `test: false`, after the app's own setup files, whatever they are. A page package's own tests, which run without the plugin, list it in `setupFiles` themselves (`setupFiles: ['netjes/testing/vitest']`), so `createTestApp()` and Testing Library work with fake timers there too. It defines a `jest` global through which Testing Library moves Vitest's fake timers on, so `waitFor` and `findBy…` work under `vi.useFakeTimers()`, and so does user-event when its user is created with `userEvent.setup({ advanceTimers: vi.advanceTimersByTime })`. With real timers the global reads `undefined`, though `'jest' in globalThis` stays true ([Fake timers](../guides/testing.md#fake-timers)). It also reads the app's query defaults from `inject('netjes:query')`, which the plugin provides, for `createTestApp()`. Under Vitest 5, an inline project in `test.projects` that shares the Vite server of the config declaring it gets neither setup file; with `sharedViteServer: false` in the root's `test` options it gets them as any config does ([Vitest](../guides/testing.md#vitest)).

## `netjes/vitals`

Core Web Vitals, measured with the `web-vitals` package, which the app installs (`npm install web-vitals`).

#### `useReportWebVitals`

```ts
function useReportWebVitals(callback: (metric: WebVitalsMetric) => void): void;

type WebVitalsMetric = Pick<Metric, 'name' | 'value' | 'rating' | 'delta' | 'id' | 'navigationType'> & { route: string | null };
```

Calls back with each Core Web Vital of the page load (CLS, FCP, INP, LCP, TTFB), with the route pattern of the page the document was loaded on, like Next.js's `useReportWebVitals`. A component that subscribes late also gets the metrics measured before it.

#### `WebVitals`

```ts
function WebVitals(): null;
```

Sends the page load's Core Web Vitals to the server with `navigator.sendBeacon`, which records them as `netjes.web_vitals.*` histograms when `NetjesOptions.CollectWebVitals` is on; without it, it sends nothing. Each measurement is sent once, even when the component unmounts and mounts again. Render it once, in the root layout. See [Deployment](../guides/deployment.md).

## `netjes/service-worker`

Offline pages for the app's own service worker: a module with no dependencies and no framework code, for a worker type-checked with the `WebWorker` library. The main entry never imports it. How it works, what it stores and for whom are in [Offline pages](../guides/offline.md).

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

Pass it the worker's events: `self.addEventListener('fetch', (e) => { if (offline.handle(e)) return; ... })`, and the same for `install`, `activate` and `message`. The event types (`OfflineExtendableEvent`, `OfflineFetchEvent`, `OfflineMessageEvent`) are the parts of the browser's `ExtendableEvent`, `FetchEvent` and `ExtendableMessageEvent` it uses, so the browser's events fit them.

- `install` stores the `fallback` page, fetched without cookies, and its assets; it fails the installation when the page does not answer a 200 without a redirect.
- `activate` drops the assets no stored page and not the fallback lists.
- `handle` answers page loads, the client router's payload requests and the files under `/assets/` named as Vite names its built files (with their content hash, without a query; the worker goes by the name alone), same-origin `GET`s below the base path, and returns `true`. A page goes network first, then the stored copy, then the fallback for a page load, then a network error; a built asset comes from the cache first, then the network, without cookies. It stores what the server marked with `X-Netjes-Offline: 1` in one cache per visitor, named `netjes-offline:<registration scope>:pages:<X-Netjes-Offline-Scope>:<random id>`, only into the cache that existed, alone, when the request began; a page for another visitor deletes every page cache first. A marked page whose visitor had no cache as its request began is not stored; when that answer is otherwise storable (a marked 200, not reached through a redirect) and its body was received in full, and its visitor has a cache once it arrives (the first after a change, or one still on its way when another page opened the cache), the worker makes one more request for the page in the background; an answer whose body failed, or that is not storable, gets none. That request is an ordinary one: its answer is stored only when it is a marked 200 with a complete body and its visitor's cache existed, alone, as the request began and was not deleted on its way, and it is never asked for again. A visitor whose cache existed as the original request began (even one deleted on the way by a clear) gets no second request. Its steps on the page caches run one at a time under a Web Lock, network requests outside it. A page cache is known by its whole name, so a nested app's caches are never taken for its own. Without Web Locks it stores and serves no pages. Anything else, event streams included, it leaves alone and returns `false`.
- `message` handles `{ type: 'netjes:keep', urls }`, the message `keepOffline()` sends, and answers on `event.ports[0]` with `{ type: 'netjes:done' }` once the pages are stored or `{ type: 'netjes:failed' }`. It returns `false` for any other message.
- `keep(urls)` fetches and stores the document, the payload and the assets of each page, paths written from the app's root. It rejects when the browser has no Web Locks, a page was not marked, the network failed, a built asset could not be stored, or the pages did not all land in one visitor's cache that is still the only one at the end (the visitor changed or the pages were cleared meanwhile).
- `clear()` deletes every page cache, not the fallback and not the assets. The client's `clearOffline()` does the same from the page, by name, without the worker.

What the worker promises, and what it leaves to the app, are in [Offline pages](../guides/offline.md#what-it-promises).

## `netjes/vite`

```ts
export default function netjes(options?: NetjesPluginOptions): PluginOption[];
```

The Vite plugin: React, Tailwind CSS, the page module map, the query client, Vitest defaults, and the client and server builds. Its options are in [Vite plugin](vite-plugin.md).

## Internal entry points

These are exported for the plugin and the .NET app; app code does not import them.

| Import | What it is |
|---|---|
| `netjes/client-entry` | The browser entry the plugin builds: before anything else it turns zod's compiled parsers off ([zod in the browser](../guides/security.md#zod-in-the-browser)), then it reads the page payload, runs the external scripts of a page with a `beforeInteractive` [`<Script>`](#script) (once the shell is parsed, before the page's modules), hydrates the document (or renders it, when no sidecar was ready to render it on the server), receives streamed deferred values, and starts the client router, which marks `<html>` with `data-netjes-hydrated` (below). |
| `netjes/server-entry` | The server entry: `render` and `renderToStream`, which the sidecar calls with a page payload. The payload's format is internal and changes between versions; a test renders a page's document with [`renderDocument`](#renderdocument) instead. |
| `netjes/sidecar` | The Node sidecar, `sidecar/server.mjs`, which the .NET app starts and supervises. |

The entry is internal, but the mark is public. The client router puts `data-netjes-hydrated`, with an empty value, on `<html>` once it runs in the document: after React has hydrated the page (the content of its Suspense boundaries can follow), or rendered it when no sidecar was ready, and after the router has registered as the page's action client. It is the sign end-to-end tests wait for before they click ([testing](../guides/testing.md#wait-for-hydration)). The server never renders it, a client navigation keeps it, and the router takes it off if it unmounts. The name is reserved: an app does not set, change or remove it, and a stylesheet or a DOM snapshot that reads `<html>`'s attributes in the browser sees it.

The route announcer is public in the same way. After a client navigation to another path or query, the router puts the new page's name (its title, else its first `h1`, else its path), when that name differs from the previous page's, in a visually hidden live region, `<div aria-live="polite" aria-atomic="true" data-netjes-route-announcer="">`, which it renders after the app's content, in the browser only, once the page has hydrated, so the server's HTML does not contain it. It has no role, so `getByRole('status')` does not find it; an end-to-end test finds it by its attribute ([Focus and announcements](../guides/routing.md#focus-and-announcements)). The attribute is reserved, and a test that reads the text of a whole container, such as `body`, gets the region's text too.

## The generated module

`generated/netjes.ts` is written from the app's C# types and page files by the app when it starts in development mode (`TypesFile`) and by `netjes generate` ([Generated types](../guides/data-loading.md#generated-types)). Next to a zod schema and a type per C# type, it exports:

| Export | What it is |
|---|---|
| `pages` | Each page's props schema by pattern, for `definePage`. |
| `layouts` | Each layout loader's props schema by folder, for `defineLayout`. Only when the app has layout loaders. |
| `sharedProps` | The shared props schema, for `useSharedProps`; `z.unknown()` without `UseSharedProps<T>`. |
| `api` | `{ request?, response? }` schemas of each JSON minimal API, keyed `'GET /api/...'`. |
| `endpointUrl(key, params?, search?)` | The URL of one of the app's endpoints, values encoded, without the base path (pass it through [`useHref`](#usehref)). `key` is the method and route as in `api`: a JSON endpoint of the app has one for each of its methods except `HEAD`, any other endpoint one for `GET`, if it answers `GET`, and one for `POST`, if it accepts a posted form, as `<Form method="post" action={endpointUrl('POST /users/{id}/export', { id })}>` does for a download (a page package's page passes the URL through the package's `useHref` to the core `<Form>`, as its own `Form` takes only the package's pages) ([Endpoint URLs](../guides/data-loading.md#endpoint-urls), [A form that downloads](../guides/actions-and-forms.md#a-form-that-downloads)). Pages, page actions, server actions, endpoints that name no HTTP method (`app.Map`, `MapHealthChecks`), fallbacks, static assets, MVC conventional routes and Netjes's own endpoints have none; `MapSitemap` and `MapRobotsTxt` have keys. `search` adds query values the endpoint does not bind. |
| `EndpointParams`, `EndpointKey` | The route values and the query values each endpoint binds, typed from its C# handler, and its keys as a type. |
| `forms` | The `[FromForm]` schema of each page action, by pattern. |
| `serverActions` | A typed `ServerAction` per `MapAction`, by name. Only when the app has server actions. |
| `route(pattern, params?, search?, options?)` | The URL of a page, values encoded, typed by pattern. `options` is `{ hash }`, where `hash` is the id of an element on the page, added as a `#fragment`; pass `undefined` as `search` to give `options` without a query. |
| `Route` | The URLs the pages serve, as template literal types. |
| `Href` | `Route` with a query or fragment, `?…`, `#…`, and `http(s):`, `mailto:` and `tel:` URLs; also a zod schema of the same name, for `Href.parse(value)`, which the schemas use for each C# `Netjes.Href` property ([Links from C#](../guides/data-loading.md#links-from-c)). The file declares the schema, with `isHref` and `routePatterns`, right after its imports, before the schemas that use it. |
| `isHref(value)` | Whether a string is an `Href`, by the rules of [`isRouteHref`](#isroutehref). |
| `RouteParams`, `RoutePattern`, `routePatterns` | The parameters per pattern, the patterns as a type, and as an array. |

In an app that mounts page packages, the routes (`routePatterns`, `RouteParams`, `Route`, `route()`, `Href`) hold every page, the packages' included, at the URLs where they are mounted and with the prefix's parameters first: `route('/[tenant]/help/articles/[slug]', { tenant, slug })`. The maps (`pages`, `forms`, `layouts`, `api`, `EndpointParams`, `serverActions`) hold only what the app maps itself, its own pages under a prefix included, so a package adds no schema to the app's file and renames none of the app's, except through an export it adds with `AddTypeScriptExport`, whose schemas are in the app's file too and whose name a C# type of the app's then cannot take; a type of the export's named like one of the app's gets another name there ([A page package's file](#a-page-packages-file)). A page the app replaces with `.Override()` renders with the package's loader, so its props schema is in the package's file.

TanStack Query's hooks (`useQuery`, `useMutation`, `useQueryClient` and the rest) come straight from `@tanstack/react-query`; Netjes provides the client ([Server state](../guides/data-loading.md#server-state-with-tanstack-query)).

### A page package's file

A page package has a generated file of its own, which the app it is developed in writes with `.WriteTypes(path)` on its mount ([C# API](csharp-api.md#pagepackagebuilder)) and the package ships. It is the same wherever an app mounts the package. It has the exports above, with these differences:

| Export | In a page package's file |
|---|---|
| `pages`, `forms`, `RouteParams`, `routePatterns`, `Route`, `route()` | The package's own pages, by their URL below the mount (`/articles/[slug]`, `/` for the mount's own page), without the prefix's parameters. `route()` returns a `MountHref`. |
| `layouts` | The package's layout loaders, by their folder in the package: its pages folder, then the folder below the mount (`app/(center)`). |
| `api`, `EndpointParams`, `endpointUrl()` | The endpoints mapped through the mount, by method and route below it (`POST /feedback`), without the prefix's values. `endpointUrl()` gives a URL below the mount: pass it through the file's `useHref`. |
| `serverActions` | The server actions mapped through the mount, by name. |
| `sharedProps` | `z.unknown()`: a package does not know the app's shared props. |
| `MountHref` | What the file's `Link`, `Form`, `SubmitButton` and `useRouter` take: the package's routes below the mount, with a query or fragment, `?…` and `#…`. |
| `Link`, `Form`, `SubmitButton`, `useRouter`, `usePathname`, `useHref` | [`mounted`](#mounted)`<MountHref>(name)` for the package, which put the mount in front of each href. |
| `Href`, `isHref` | The core [`Href`](#href) type, which is the app's once the app's file has registered it, and a check of the shape alone, by the rules of [`isHrefShape`](#ishrefshape): a URL from the C# side is one of the app's, the mount in it. Pass it to the core `Link`. |

An export the package adds with `AddTypeScriptExport` on its mount, such as `blocks`, is in both files, the package's and the app's, unless it is added with `appOnly: true`, which writes it in the app's alone ([C# API](csharp-api.md#pagepackagebuilder)). The file declares no `module 'netjes'`, so it and the app's file type-check in one program. Its names `MountHref`, `Link`, `Form`, `SubmitButton`, `useRouter`, `usePathname`, `useHref`, `mounted` and `isHrefShape` are taken in it alone: a C# type named so gets another name in the package's file only.



## netjes/og

`new ImageResponse(element, { width, height, fonts, loadAdditionalAsset })` returns a PNG `Response` from JSX in a server-side [social image generator](../guides/metadata.md#generated-social-images). Import it from `netjes/og` and use the `MetadataImageProps<T>` type from `netjes` to describe the route parameters and C# loader props the generator receives. Image rendering is not a browser API.
