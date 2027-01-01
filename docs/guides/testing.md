# Testing

This guide covers component and page tests in Vitest with the `netjes/testing` harness, C# loader and action tests with `WebApplicationFactory`, Playwright end-to-end tests, and the checks to run in CI. An app made with `netjes new` starts with:

- two component tests in `components/`;
- a test of the home page's whole document (`app/document.test.ts`);
- a [C# test project](#the-test-project) (`tests/<App>.Tests`);
- a [Playwright suite](#end-to-end-tests) (`e2e/`).

## Vitest

`npm test` runs Vitest (`vitest run`). Under Vitest, the `netjes()` Vite plugin sets these defaults, each only when the app's own `test` config leaves it unset:

- `environment: 'jsdom'`, when `jsdom` is installed.
- `exclude`: `node_modules/`, `dist/`, `bin/`, `obj/`, `e2e/` (Playwright's folder) and `.git/`.
- A setup file that unmounts what each test rendered (Testing Library's `cleanup`). It is added when `@testing-library/react` is installed and the app sets no `setupFiles`. An app that sets `setupFiles` lists `netjes/testing/setup` itself.

The plugin always adds two more settings:

- `netjes/testing/vitest` in `setupFiles`, after the app's own setup files. It makes Testing Library work with fake timers ([Fake timers](#fake-timers)) and gives `createTestApp()` the app's query defaults.
- `provide['netjes:query']`: the `defaultOptions` of `netjes({ query })`, which that setup file reads ([Queries that fail](#queries-that-fail)). It is `{}` when there are none and absent with `query: false`. The app's own `provide` keys stay.

The plugin sets no `include`, so Vitest finds `*.test.*` and `*.spec.*` files outside the excluded folders. `netjes({ test: false })` adds none of these settings ([Vite plugin](../reference/vite-plugin.md#vitest-defaults)).

An inline project in `test.projects` is the exception. Under Vitest 5, an inline project that changes no Vite options shares the Vite server of the config that declares it. Vitest builds its `test` options from that config before any plugin runs, so the project gets neither these defaults nor Netjes's setup file. Set `sharedViteServer: false` in the root's `test` options to give each project both.

## Component and page tests

`createTestApp()` from `netjes/testing` gives a component what a Netjes page has around it: the router, the page payload, the query client and the public config. Pass its `Wrapper` to Testing Library:

```tsx
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createTestApp } from 'netjes/testing';
import { describe, expect, it } from 'vitest';
import { Greeting } from './Greeting.tsx';

describe('Greeting', () => {
  it('links to the about page without a full page load', async () => {
    const app = createTestApp();
    render(<Greeting message="Hello" renderedAt="2026-10-28T12:00:00Z" />, { wrapper: app.Wrapper });

    await userEvent.click(screen.getByRole('link', { name: 'About this app' }));

    expect(app.navigations).toEqual([{ type: 'push', href: '/about' }]);
  });
});
```

The router is a fake. `<Link>`, `router.push` and `router.replace` change the URL that `usePathname()` and `useSearchParams()` see, but load no page. A [navigation guard](#navigation-guards) that holds is asked first. `app.navigations` records every navigation, router call, form post and server action call, in order:

| Entry | For |
|---|---|
| `{ type: 'push' \| 'replace', href }` | A link, `router.push` or `router.replace`. It has `historyState` when the call carried [history state](#history-state). |
| `{ type: 'refresh' \| 'back' \| 'forward' }` | `router.refresh()`, `router.back()`, `router.forward()` |
| `{ type: 'submit', action, data }` | A `<Form method="post">` post, with its fields as `URLSearchParams` or `FormData` |
| `{ type: 'action', name, input }` | A server action call, with its input (an object, or the form's `FormData`) |

### Options

| Option | What it sets |
|---|---|
| `url` | The current URL. Default `/`. |
| `route` | The page's route pattern, such as `/blog/[slug]`. |
| `params` | What `useParams()` returns. |
| `shared` | The shared props, as the server would send them. |
| `queries` | Entries seeded into the query client, as `.WithQuery` seeds them: `[{ key, data }]`. |
| `defaultOptions` | TanStack Query defaults, like `netjes({ query: { defaultOptions } })`, merged over the app's own and the harness's. Failed queries and mutations are retried as often as in the app, with no wait between tries ([Queries that fail](#queries-that-fail)). |
| `queryClient` | Your own client, used as it is, without any of those defaults. |
| `actions` | Answers for server action calls, by name (below). |
| `navigation` | What `useNavigation()` returns. Default idle. `{ state: 'idle', error: { kind: 'refresh', status: null, location: '/x' } }` renders a page after a failed refresh ([When a navigation fails](routing.md#when-a-navigation-fails)). |
| `pageActionState` | What `usePageActionState()` returns after the page action's input failed its checks: `{ errors, values }`, the errors per field and the submitted values, as the server sends them with a 422. `status` sets another status, such as 429 for a post the rate limiter refused ([A page action that failed](#a-page-action-that-failed)). The failure belongs to the page that `route` names, or to the URL's path without `route`. Default no failure. |
| `antiforgery` | The token `<Form method="post">` adds. Default a test token; `false` for none. |
| `publicConfig` | What `usePublicConfig()` returns. |
| `locale` | What `useLocale()` returns. |
| `draftMode` | What `useDraftMode()` reports. |
| `historyState` | The `useHistoryState` values of the history entry on screen, by name: what a navigation carried into it, or an earlier visit left there ([History state](#history-state)). Default none. |
| `mounts` | The URL of each mounted [page package](page-packages.md) for the page, by npm name and without the base path, as the server sends it: `{ '@acme/help-center': '/help' }`. `null` stands for a prefix the page has no value for. The `Link`, `Form` and hooks of a package's generated file put the URL in front of their hrefs and throw for a package `mounts` leaves out. |
| `placements` | The pages a package in `mounts` has at a [second prefix](page-packages.md#some-of-the-pages-at-a-second-prefix), as the server sends them: `{ '@acme/help-center': { url: '/office', paths: ['/people'], except: [] } }`. Default none. |

`createTestApp()` returns `{ Wrapper, navigations, queryClient }`. The [React API reference](../reference/react-api.md#createtestapp) has the types.

### Answering server actions

`actions` answers server action calls by name, as the C# action would. An action without an answer succeeds with no result. A failure can list in `fields` the fields its state's `values` keep, as the server does for the fields an action declares. Without `fields`, `values` keeps all of them.

```tsx
const app = createTestApp({
  actions: {
    'home.greet': () => ({ ok: false, status: 422, errors: { name: ['Tell us your name.'] }, fields: ['name'] }),
  },
});
render(<HelloForm />, { wrapper: app.Wrapper });

await userEvent.click(screen.getByRole('button', { name: 'Say hello' }));

expect(await screen.findByText('Tell us your name.')).toBeDefined();
```

An answer can also carry `queries` (`[{ key, data }]`) and `invalidate` (query keys), like `.WithQuery` and `.Invalidate` on a C# result.

A failure other than a 422 throws a `ServerActionError` into the nearest error boundary, as in the app. Its `message` is what the server would send: the status's reason phrase for a refused call, or the exception's message with error details on. Without a `message`, the call fails like a 5xx with error details off, whatever its status. The error is then [`withheld`](../reference/react-api.md#errorpageprops), and an error page that renders the message only when `!error.withheld` leaves it out. To test a refused call, send the server's message:

```tsx
const app = createTestApp({
  actions: { 'posts.archive': () => ({ ok: false, status: 403, errors: {}, message: 'Forbidden' }) },
});
```

The `Wrapper` installs its stand-in for the router before any effect inside it runs. An action a component calls from `useEffect` or `useLayoutEffect` while it mounts is therefore answered and recorded like any other call. Render such a component inside the `Wrapper`. Outside it there is no router, and the call fails at once with "called before the page was ready".

### A page action that failed

When the input of a page's action fails its DataAnnotations, the server renders the page again with a 422. `usePageActionState()` then hands the page the errors per field and the posted values. `pageActionState` puts that failure in the test app without a server:

```tsx
it('shows what the page action refused, next to the field', () => {
  const app = createTestApp({
    route: '/guestbook',
    pageActionState: { errors: { name: ['Tell us your name.'] }, values: { name: '', message: 'Hi' } },
  });

  render(<GuestbookForm />, { wrapper: app.Wrapper });

  expect(screen.getByText('Tell us your name.')).toBeDefined();
});
```

The hook reports status 422, as after the server's. A post the rate limiter refused ([Rate limits](actions-and-forms.md#rate-limits)) comes back with status 429 and the limiter's message under `''`. To test how the page shows it, pass `status: 429` and `errors: { '': ['Too many requests. Try again later.'] }`. Without `pageActionState`, the hook returns `null`. A page that takes the failure from its loader's props needs none of this.

### History state

`historyState` gives a page that reads [`useHistoryState`](routing.md#state-per-history-entry) the values of the entry on screen, as a navigation carried them or an earlier visit left them. Here a record page is opened from a list:

```tsx
const app = createTestApp({ url: '/orders/7', historyState: { list: '/orders?status=open' } });
render(<OrderPage {...props} />, { wrapper: app.Wrapper });

expect(screen.getByRole('link', { name: 'Back to the orders' }).getAttribute('href')).toBe('/orders?status=open');
```

A value a component sets is kept. A push or a replace records what it carries, such as `{ type: 'push', href: '/orders/7', historyState: { list: '/orders?status=open' } }`. The fake router then works as the real one:

- A navigation that stays on the same path keeps the page's values and sets what it carried on top.
- A navigation to another path starts the page over with what it carried.
- A setter from before a navigation that keeps the path still sets the value. A setter from before a navigation to another path sets nothing.

The fake router restores no page from memory, so `useHistoryRestore` never calls back.

### Navigation guards

A component that holds navigations with [`useNavigationGuard`](routing.md#holding-a-navigation) is asked about links, navigating forms, `router.push` and `router.replace` as in the app, so a test can answer its question. The navigation is recorded once the guard lets it go on:

```tsx
const app = createTestApp({ url: '/orders/7/edit' });
render(<EditOrder />, { wrapper: app.Wrapper });

await userEvent.type(screen.getByLabelText('Note'), 'Call first');
await userEvent.click(screen.getByRole('link', { name: 'Orders' }));
expect(screen.getByRole('alertdialog', { name: 'Leave without saving?' })).toBeDefined();
expect(app.navigations).toEqual([]);

await userEvent.click(screen.getByRole('button', { name: 'Leave without saving' }));
expect(app.navigations).toEqual([{ type: 'push', href: '/orders' }]);
```

A link to a fragment of the page on screen is not held, as in the app. The fake router keeps no history, so it records `router.back()` and `router.forward()` without asking. Test the browser's own Back and Forward, which the router also holds, end to end: TaskBoard's [`e2e/guard.spec.ts`](../../examples/TaskBoard/e2e/guard.spec.ts) runs in Chromium, Firefox and WebKit.

### Pages

A page file's default export is a component like any other. Render it with the props its loader would send. `definePage` checks them against the generated schema, as in the app, so props the schema rejects fail the test the way they fail the page:

```tsx
import Guestbook from './page.tsx';

it('shows the validation errors the action sent back, next to their fields', () => {
  const app = createTestApp({ url: '/guestbook' });

  render(<Guestbook entries={[]} errors={{ name: 'Tell us your name.' }} values={{ name: '', message: 'Hi' }} />, {
    wrapper: app.Wrapper,
  });

  expect(screen.getByText('Tell us your name.')).toBeDefined();
});
```

A component that fetches its own data with `useQuery` gets seeded data from `queries`. Answer what it fetches after that with a mock server such as [MSW](https://mswjs.io), as the Blog example's `LikeButton.test.tsx` does.

### Queries that fail

In the browser, a failed query is retried three times, after 1, 2 and 4 seconds (TanStack Query's defaults for `retry` and `retryDelay`), unless the app's `netjes({ query: { defaultOptions } })` says otherwise. `createTestApp()` builds its client from those same defaults, which the plugin hands to the tests. The harness's defaults go over them, and the test's `defaultOptions` over those:

- A failed query or mutation is retried as often as in the app, with no wait between tries. The test sees what the app shows in the end: the error after every try failed, or the data a later try got.
- The app's `staleTime`, `retry`, refetch options and mutation `retry` apply in tests. Its `retryDelay` and its queries' `gcTime` do not. The harness sets `retryDelay: 0` and `gcTime: Infinity`, so every query's data stays for the whole test.
- `defaultOptions: { queries: { retry: false } }` shows the error after the first request. To test the waits themselves, pass your own `retryDelay`, such as TanStack Query's `(attemptIndex) => Math.min(1000 * 2 ** attemptIndex, 30_000)`, and move the clock on with [fake timers](#fake-timers).
- Under fake timers, each retry waits on a 0 ms timer that runs only when the fake clock moves on. `findBy…` and `waitFor` move it on as they wait.
- Seeded data is fresh for the app's `staleTime`, counted from the `createTestApp()` call. With a `staleTime` of 0, a component fetches its seeded query again as it mounts, as in the browser. With a longer one, only a component that mounts after that time does, such as one rendered after the test moved [fake timers](#fake-timers) on. Answer that request, or set `defaultOptions: { queries: { staleTime: 60_000 } }`.

A Vitest config without `netjes()` hands over no app defaults. `createTestApp()` then starts from the Netjes defaults (a `staleTime` of one minute) and the harness's ([ADR 0028](../decisions/0028-test-harness-starts-from-the-apps-query-defaults.md)). In Vitest's browser mode, provided values reach the test page as JSON. An `Infinity` in `netjes({ query })`, such as `staleTime: Infinity`, arrives as `null`, and seeded data is stale at once. Pass such a value in the test's `defaultOptions` there.

### Fake timers

Test a component that waits, such as a search box that searches once typing stops, with Vitest's fake timers:

```tsx
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createTestApp } from 'netjes/testing';
import { afterEach, expect, it, vi } from 'vitest';
import { SearchBox } from './SearchBox.tsx';

afterEach(() => {
  vi.useRealTimers();
});

it('searches once the typing stops', async () => {
  vi.useFakeTimers();
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
  const app = createTestApp({ url: '/search' });
  render(<SearchBox />, { wrapper: app.Wrapper });

  await user.type(screen.getByRole('searchbox'), 'tea');

  await waitFor(() => expect(app.navigations).toEqual([{ type: 'replace', href: '/search?q=tea' }]));
});
```

- `findBy…` queries and `waitFor` move the fake clock on by their polling interval (50 ms) while they wait. Their `timeout` (1 s by default) runs on the fake clock.
- user-event moves the clock on through its `advanceTimers` option: `userEvent.setup({ advanceTimers: vi.advanceTimersByTime })`. Without that option, and with user-event's direct API (`userEvent.click(...)` with no `setup()`), user-event waits out its own delays on the fake clock and the call never returns.
- `fireEvent` dispatches the event at once. To run a timer the event started, move the clock on inside `act`: `await act(() => vi.advanceTimersByTimeAsync(300))`.

A package's component tests run without the `netjes()` plugin, so list the setup file yourself: `setupFiles: ['netjes/testing/vitest']` in the package's Vitest config. It is the file the plugin adds to an app. It reads the app's query defaults when Vitest provides them. Without them, `createTestApp()` keeps its own.

Testing Library moves fake timers on only through a `jest` global, and Vitest has none. Netjes's setup file defines one while Vitest's timers are fake:

- With fake timers, `typeof jest` is `'object'`. With real timers it is `'undefined'`.
- `'jest' in globalThis` is always true.
- `vi.useFakeTimers({ shouldAdvanceTime: true })`, whose fake clock also follows real time, takes Testing Library's fake-timer path too.
- A `jest` global that the app's setup file defines or a test assigns is kept instead of Netjes's ([ADR 0027](../decisions/0027-testing-library-advances-vitest-fake-timers.md)).

### The document

`renderDocument()` from `netjes/testing` returns a page's whole document as HTML, from `<!DOCTYPE html>` to `</html>`, as the Node process renders it for a crawler. The document holds:

- the page inside its layouts;
- the head with the metadata of the page and its layouts;
- Netjes's inline scripts;
- the page payload.

Name the page by its file, as `app/` holds it, and pass what the C# side would send with it:

```ts
// @vitest-environment node
import { renderDocument } from 'netjes/testing';
import { expect, it } from 'vitest';

it('renders the post inside the blog layout, which lists the categories', async () => {
  const html = await renderDocument('app/blog/[slug]/page.tsx', {
    url: '/blog/hello',
    params: { slug: 'hello' },
    props: { title: 'Hello', body: 'The first post.' },
    layouts: { 'app/blog/layout.tsx': { categories: ['react', 'dotnet'] } },
    shared: { siteName: 'Shop' },
  });

  expect(html).toContain('<h1>Hello</h1>');
  expect(html).toContain('<li>dotnet</li>');
});
```

- Run the test file in Vitest's node environment: start it with `// @vitest-environment node`. The server renders without a DOM, and parts of a page take another path where there is one: a `<Form>` for a server action renders with the action's URL only on the server. In a DOM environment, such as the jsdom the plugin sets by default, `renderDocument` rejects with an error that says so.
- The Vitest config needs the `netjes()` plugin, as the template's `vite.config.ts` has. The plugin provides the pages map: the page, layout and boundary files in `app/`. From it, `renderDocument` builds the segments the server would send, by the server's rules ([ADR 0038](../decisions/0038-netjes-testing-renders-a-pages-document.md)). Pass a map of your own as `modules`, keyed `/app/...` as `import.meta.glob` keys it.
- No C# runs. The test passes the props, each layout's props (by the layout's file), the shared props, the route values and the URL. A layout that `layouts` does not name gets no props. Nothing else the server sends with the page is in the document (below).
- `renderDocument` renders a page file, or a `not-found`, `error`, `forbidden`, `unauthorized` or `global-error` file. The status is the server's for that file (404, 500, 403, 401 and 500) unless `status` sets another.
- An error file gets only the props the test passes. The server sends an error page `{ status, message, stack }`, with `withheld: true` when the message stands in for an exception's (error details off). Netjes builds the `error` prop that `error.tsx` reads from these, so pass them.
- A page in a parallel route slot (`app/@modal/...`) is refused. So is any page in or below a folder that has a slot, since the server chooses what each slot renders.
- A boundary file renders as the server renders it in place of a page in or below its folder. It sits inside the layouts down to its own folder, that folder's layout included. `global-error` renders without any layout.
- The payload's route for a boundary file is `null`. The server sends `null` only when no page matched, and the page's route when a boundary replaces a page.
- One case renders otherwise. When a user fails the authorization of a section's layout loader, the server renders the section's own `forbidden` or `unauthorized` file without the section's layout. `renderDocument` renders that file inside it.
- The document is a crawler's: it waits for every Suspense boundary and renders what each holds in place.
- With page packages, `mounts` names each package's prefix as `MapPagePackage` takes it. The package's files in the pages map go into the app's folders under that prefix, by the server's rule. A package's page, named by its id, renders inside the app's layouts above the mount and the package's own. An app page in a folder of the package renders inside the package's layouts there, such as TaskBoard's `app/(marketing)/help/(center)/shortcuts/page.tsx`. The payload's `mounts` holds each prefix's URL for the test's `params`:

  ```ts
  const html = await renderDocument('@acme/help-center/app/contact/page.tsx', {
    mounts: { '@acme/help-center': '/(marketing)/help' },
    url: '/help/contact',
    props: { email: 'help@example.com', hours: 'Monday to Friday' },
  });
  ```

The server adds the following to a page's document, and a test cannot pass them. A page that reads them renders as it does without them:

- The TanStack Query entries a loader seeds with `.WithQuery`. A component that reads one with `useQuery` renders as it does before its data arrives, where the server's document has the data.
- Metadata from a C# loader (`.WithMetadata(...)`). The head has what the files' `metadata` exports give, and the elements the page and its layouts render there, such as a `<title>`.
- The antiforgery token: a `<Form method="post">` renders without its token field.
- The request's locale, draft mode and base path. `useLocale()` returns `null`, `useDraftMode()` reports draft mode off, and `useBasePath()` returns `''`.
- The image optimiser's settings from `Netjes:Images`. `<Image>` builds its URLs from the default path and widths, with the quality it is given.
- The build's stylesheets and module scripts, and the styles that development inlines.

| Option | What it sets |
|---|---|
| `props` | The page's props, as its C# loader sends them. A Promise in them is a `Page.Defer` value. |
| `params` | The route values, as `useParams()` returns them: a string for `[slug]`, an array for a catch-all. Default none. |
| `url` | The page's URL, path and query. Default `/`. |
| `layouts` | Each layout loader's props, by the layout's file: `{ 'app/blog/layout.tsx': { categories } }`. A Promise in them is a `Page.Defer` value. |
| `shared` | The shared props, as the server sends them (`UseSharedProps`). Default `null`. |
| `status` | The page's status. Default 200, or the boundary file's (above). |
| `nonce` | A Content-Security-Policy nonce, which goes on every script and stylesheet, as under a policy with `{nonce}`. |
| `lang` | `<html lang>`. Default `en`. |
| `publicConfig` | What `usePublicConfig()` reads, as the `Netjes:PublicConfig` section. |
| `mounts` | The page packages the app mounts, by npm name, each at its prefix (above). |
| `placements` | The second prefix of a package in `mounts`, with its pages there: `{ '@acme/help-center': { prefix: '/(staff)/office', paths: ['/people'] } }`. |
| `modules` | The pages map, keyed `/app/...`. Default the app's, from the plugin. |
| `head` | The links to the app's metadata files (`favicon.ico`, `icon*`, `apple-icon*`, the manifest) that the server would send. The document writes them in its head. Default none. |
| `siteUrl` | The server's `NetjesOptions.SiteUrl`, the base that relative metadata URLs resolve against. Default none. |
| `signal` | Stops the render, which then rejects with the signal's reason. |

A Promise in the props, at any depth, or in a layout's props is a `Page.Defer` value. It reaches the page as the server's does:

- A Promise that resolves renders in place.
- A Promise that rejects leaves the fallback of the Suspense boundary that reads it. The error's message goes in the script that hands the failure to the browser, as the server sends a failed value with error details on. With them off, it sends an empty message ([Page.Defer](rendering-and-streaming.md#on-the-wire)). The error is also logged with `console.error`, as the Node process logs it.
- A Promise that never settles keeps the render waiting, and the test runs into Vitest's timeout. Pass `signal: AbortSignal.timeout(1000)` and `renderDocument` rejects with the signal's reason instead.

A Content-Security-Policy without a nonce lists the hash of each inline script a page runs ([hash-based policies](security.md#hash-based)). `inlineScriptHashes(html)` resolves with the hashes of a document's inline scripts, as `'sha256-…'` sources in their quotes:

- It covers each script element without `src` that a browser runs and checks against the policy: no type, a JavaScript type, `module`, `importmap` or `speculationrules`.
- The hashes come in the order the scripts first appear, each once.
- The payload and the entry of an external `beforeInteractive` `<Script>` are `type="application/json"` data blocks and have no hash.

A page that renders no inline scripts of its own has only Netjes's, whose hashes `CSP_SCRIPT_HASHES` holds. The new app's `app/document.test.ts` checks this for the home page:

```ts
// @vitest-environment node
import { CSP_SCRIPT_HASHES } from 'netjes';
import { inlineScriptHashes, renderDocument } from 'netjes/testing';
import { expect, it } from 'vitest';

it('has no inline script in its document but the one whose hash Netjes lists for a policy without a nonce', async () => {
  const html = await renderDocument('app/page.tsx', {
    props: { message: 'Hello from C#', renderedAt: '2026-11-05T12:00:00Z' },
    shared: { siteName: 'Shop' },
  });

  expect(await inlineScriptHashes(html)).toEqual(CSP_SCRIPT_HASHES.split(' '));
});
```

The C# policy is built from `NetjesContentSecurityPolicy.ScriptHashes`, which holds the same hashes. When the app's pages or layouts render inline code of their own, in `<script>` elements or `beforeInteractive` `<Script>`s, such as a theme script, the policy lists its hashes too, and so does the test's expected list. A page with `Page.Defer` values has one more inline script per value in its document, which carries the value. No fixed hash covers it, so under a hash-based policy such a page must not stream.

The check sees the document a crawler gets. A visitor's browser also gets inline scripts that are not in that document, and a policy without a nonce checks them too:

- React's scripts that reveal a Suspense boundary still waiting when a visitor's shell goes out. A crawler's document waits for every boundary, so it has none of them. No hash covers them, since they name the boundaries of that render. Under a hash-based policy, no boundary may still wait when the shell goes out, lazy code under `loading.tsx` included ([hash-based policies](security.md#hash-based)). This check cannot show that none does.
- The inline code of an `afterInteractive` or `lazyOnload` `<Script>`, which `<Script>` adds in the browser. It is in no document, so it stays out of the test's expected list, and its hash goes in the policy. A `beforeInteractive` `<Script>`'s inline code is in the document, so its hash is in both.

## C# tests of loaders and actions

### The test project

An app made with `netjes new` has a test project in `tests/<App>.Tests`, on xUnit v3:

| File | What it is |
|---|---|
| `<App>.Tests.csproj` | References the app's project, `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.NET.Test.Sdk`, `xunit.v3.mtp-off` and `xunit.runner.visualstudio`. It has its own `<Using Include="Netjes" />`, because the `using Netjes;` from the package's build targets reaches only the app's project. |
| `AppFactory.cs` | A `WebApplicationFactory<Program>` like the one in [The app over HTTP](#the-app-over-http), with a renderer that returns fixed HTML and keeps no payload. To read the payload of a document request, use that section's `FakeRenderer` and its `Last`. |
| `HomePageTests.cs` | Requests the home page's payload, and posts the `home.greet` form with a name and without one. |

`dotnet test tests/<App>.Tests` builds and runs the tests, with no Node process and no client build. Name the project. A plain `dotnet test` at the app's root finds only the app's project, which has no tests, so it runs none and exits 0.

Three details of the setup:

- **The runner.** `xunit.v3.mtp-off` is xUnit v3 for VSTest, the default runner of `dotnet test`. It runs wherever the app sits, so the app needs no `global.json`. The `xunit.v3` package runs only under Microsoft.Testing.Platform, which needs a `global.json`, and a `global.json` in the app would shadow the SDK version of a repository around it.

  If the repository's `global.json` selects that runner, `dotnet test` refuses a VSTest project:

  ```json
  { "test": { "runner": "Microsoft.Testing.Platform" } }
  ```

  Then reference `xunit.v3` instead of `xunit.v3.mtp-off`, at the same version, and run `dotnet test --project tests/<App>.Tests`. Change the two `dotnet test tests/<App>.Tests` lines in the app's `AGENTS.md` (under Commands and under Before you finish) and every script or CI step that runs it.
- **The generated types.** `AppFactory` sets `NetjesOptions.TypesFile` to `null`. In development mode the app rewrites `generated/netjes.ts` at startup, as `dotnet run` does. Without that line a test run updates a stale file, and a `netjes generate --check` after it passes.
- **The app's build.** The Web SDK compiles every `.cs` file below the project and makes every `.json` file below it content. So the app's project file leaves out two root folders, the test project and the Playwright specs:

  ```xml
  <DefaultItemExcludes>$(DefaultItemExcludes);tests/**;e2e/**</DefaultItemExcludes>
  ```

  The root folders `tests/` and `e2e/` are not part of the app on any OS. On macOS and Windows, where `Tests/` is the same folder, no other spelling of them is either. Keep the app's own code out of them. A deeper folder of that name, such as `Features/Home/tests/`, compiles like any other. `netjes info` ignores the root `tests/` folder when it compares the C# code's age with the generated types.

To add a test project to an app that has none:

1. Add the `DefaultItemExcludes` line to the app's project file. Without it the test files compile into the app and fail its build.
2. Copy the three files from [the template](https://github.com/DennisVerhoeven/netjes/tree/main/packages/netjes/template/tests/__NAME__.Tests), with `__NAME__` replaced by the app's project name.
3. Adjust the tests to the app's pages.
4. If the app has a Dockerfile, add `tests`, `e2e` and `**/playwright-report` to its `.dockerignore`.

Name the folder `tests/<App>.Tests`, with `<App>` the name of the app's project file. [`netjes agents`](coding-agents.md#an-existing-app) looks for that name.

### Loaders as plain methods

`Page.Props(x)` returns a `PageResult<T>` whose `Props` holds `x`, and is null for a redirect or a not-found. A test can call a loader written as a method:

```csharp
public static class HomePage
{
    public sealed record HomeProps(string Message, DateTimeOffset RenderedAt);

    public static PageResult<HomeProps> Home(TimeProvider time) => Page.Props(new HomeProps("Hello from C#", time.GetUtcNow()));

    public static void MapHomePage(this IEndpointRouteBuilder app) => app.MapPageLoader("/", Home);
}

[Fact]
public void Home_SaysHello() => Assert.Equal("Hello from C#", HomePage.Home(TimeProvider.System).Props?.Message);
```

### The app over HTTP

`WebApplicationFactory` from `Microsoft.AspNetCore.Mvc.Testing` runs the real app in memory, with its pipeline, authorization and services. Two settings let it run without a client build or Node. Development mode takes the routes from the files in `app/`. A stand-in for the renderer keeps the sidecar from starting. The TaskBoard example's tests do this:

```csharp
public sealed class AppFactory : WebApplicationFactory<Program>
{
    public FakeRenderer Renderer { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // Development mode reads the routes from app/ on disk; nothing is rendered, so no Vite or Node is needed.
        builder.UseSetting("Netjes:Mode", "Development");
        builder.ConfigureServices(services => services.AddSingleton<ISsrRenderer>(Renderer));
    }
}

/// <summary>Keeps the payload of the last document instead of rendering it.</summary>
public sealed class FakeRenderer : ISsrRenderer
{
    public string? Last { get; private set; }

    public Task<string> RenderAsync(string payloadJson, CancellationToken cancellationToken)
    {
        Last = payloadJson;
        return Task.FromResult("<!DOCTYPE html><html><body>rendered</body></html>");
    }
}
```

The factory runs the app in the `Testing` environment, not `Development`. In `Development`, Netjes output-caches no page: each request renders again, and a page that would be output-cached goes out `no-store` ([caching](caching.md#in-the-development-environment)). A test of what `CachePage` or other output caching stores runs in `Testing`, or any environment but `Development`. A test of what `Development` does calls `UseEnvironment("Development")`.

The test project references the app's project and `Microsoft.AspNetCore.Mvc.Testing`. ASP.NET Core 10 makes the `Program` class of top-level statements public, so `WebApplicationFactory<Program>` can start it. In development mode the app writes `generated/netjes.ts` at startup when it is out of date. A new app's factory turns that off, as [The test project](#the-test-project) says:

```csharp
builder.ConfigureServices(services => services.Configure<NetjesOptions>(options => options.TypesFile = null));
```

When the app cannot start, `CreateClient()` throws an `InvalidOperationException` whose message says what to do:

- `No production build found at …`: the test runs the app in Production without a build.
- `Could not start 'node'. …`: the test renders with the real Node processes, and Node.js is not installed.

Run as its own program, the app logs that message on one line and exits with code 1 ([deployment](deployment.md#what-the-server-needs)).

A host that the test project builds with `WebApplication.CreateBuilder` has the test assembly's name, and Netjes takes that for the program. When its Node processes cannot start, `StartAsync()` returns, and the app logs why and stops. Set another name with `WebApplicationOptions.ApplicationName`, as `WebApplicationFactory` does for the app's own, and `StartAsync()` throws instead.

Talk to the app as the client router does. A request with `X-Netjes-Data: 1` gets the page payload as JSON:

```csharp
public sealed class HomePageTests(AppFactory app) : IClassFixture<AppFactory>
{
    [Fact]
    public async Task TheHomePage_HasTheLoadersMessage()
    {
        var client = app.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add(NetjesHeaders.Data, "1");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Hello from C#", (string?)payload["props"]!["message"]);
    }
}
```

A page with `Page.Defer` values answers with NDJSON: the payload on the first line, then one line per value. A document request, which has no such header, goes through the fake renderer. Its `Last` then holds the payload the sidecar would have rendered.

TestServer, the factory's server, passes on no request target: `IHttpRequestFeature.RawTarget` is empty. Netjes redirects another spelling of a page's URL only when the target shows that the client sent it ([One URL per page](routing.md#one-url-per-page)). So `/About` renders the page `/about` does in these tests, where the app on Kestrel answers 308. Test the redirect end to end, or give each request the target Kestrel would. A startup filter does that, because it runs ahead of the app's pipeline:

```csharp
using Microsoft.AspNetCore.Http.Extensions; // GetEncodedPathAndQuery
using Microsoft.AspNetCore.Http.Features;   // IHttpRequestFeature

// In AppFactory.ConfigureWebHost:
builder.ConfigureServices(services => services.AddTransient<IStartupFilter, RequestTargets>());

/// <summary>Gives each request the target its client sent, as Kestrel does.</summary>
public sealed class RequestTargets : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((http, inner) =>
        {
            http.Features.Get<IHttpRequestFeature>()!.RawTarget = http.Request.GetEncodedPathAndQuery();
            return inner(http);
        });
        next(app);
    };
}
```

A server action needs an antiforgery token. `GET /_netjes/antiforgery` returns one and sets the antiforgery cookie, which the factory's client keeps. Send the token in the header the response names:

```csharp
[Fact]
public async Task Greeting_WithoutAName_IsAFieldError()
{
    var client = app.CreateClient();
    var token = JsonNode.Parse(await client.GetStringAsync("/_netjes/antiforgery", TestContext.Current.CancellationToken))!;
    var request = new HttpRequestMessage(HttpMethod.Post, "/_netjes/actions/home.greet")
    {
        Content = new FormUrlEncodedContent([new("name", "")]),
    };
    request.Headers.Add(NetjesHeaders.Data, "1");
    request.Headers.Add((string)token["headerName"]!, (string)token["requestToken"]!);

    var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
    var result = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;

    Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    Assert.Equal("Tell us your name.", (string?)result["errors"]!["name"]![0]);
}
```

Without `X-Netjes-Data` the same post is a form post without JavaScript. Put the token in the form field named by `token["formFieldName"]`. Expect a 303 redirect on success, or the form's page rendered again with status 422.

`tests/TaskBoard.Tests` has a fuller harness. Its `Browser` type keeps cookies and the last token, signs up users and calls actions, against Postgres in Testcontainers.

A test about every page at once needs no request. For example, a test can check that each page `CachePage` caches has a tag to revalidate it by. It walks the app's endpoints and reads the metadata Netjes puts on them ([endpoint metadata](../reference/csharp-api.md#endpoint-metadata)).

## End-to-end tests

Playwright tests the app in a real browser. An app made with `netjes new` has a suite in `e2e/`, and the examples have their own. Each suite starts two servers, one in Development (the Vite dev server) and one in Production (the build), because some failures show in one only. Each server in the Playwright config waits for the app's health check:

```ts
webServer: [
  {
    command: 'dotnet run --no-build --no-launch-profile',
    url: `${DEV_URL}/healthz`,
    env: { ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: DEV_URL, Netjes__ViteDevPort: VITE_PORT },
    reuseExistingServer: !process.env['CI'],
    timeout: 120_000,
  },
  {
    command: 'npm run build && dotnet run --no-build --no-launch-profile',
    url: `${PROD_URL}/healthz`,
    env: { ASPNETCORE_ENVIRONMENT: 'Production', ASPNETCORE_URLS: PROD_URL },
    reuseExistingServer: !process.env['CI'],
    timeout: 180_000,
  },
],
```

- `--no-build` starts the last build, so build first. The `test:e2e` script of a new app and of the examples is `dotnet build && playwright test`.
- To run two development servers side by side, give each its own `Netjes__ViteDevPort`.
- Put the specs in `e2e/`, which the Vitest defaults leave out.
- Install the browser once with `npx playwright install chromium`.

`examples/Blog/playwright.config.ts` adds runs for the app under a base path, with no Node process ready (the client-rendered fallback), with offline pages and as a static export.

### The suite of a new app

An app made with `netjes new` has these two servers in its `playwright.config.ts` ([the template's](https://github.com/DennisVerhoeven/netjes/blob/main/packages/netjes/template/playwright.config.ts)), with a project for each. `npm run test:e2e` runs the suite, after `npx playwright install chromium` once. `npm install` brings `@playwright/test` and the two packages it depends on, about 19 MB, and no browser. The tests are in `e2e/home.spec.ts`, and each runs against both servers:

- The home page shows the message from its C# loader.
- The link "About this app" leads to `/about`.
- With JavaScript turned off, posting the form without a name shows "Tell us your name."

A link and a form work before the page hydrates, so these three need no [wait for hydration](#wait-for-hydration). A test that needs the client does.

| Variable | What it moves | Default |
|---|---|---|
| `E2E_DEV_PORT` | The development server | 5090 |
| `E2E_PROD_PORT` | The production server | 5091 |
| `E2E_VITE_PORT` | The development server's Vite dev server (`Netjes__ViteDevPort`) | 5190 |

With `CI` set, Playwright always starts its own servers, retries a failed test once and fails on a `test.only`. Without it, Playwright reuses a server already listening on those ports, so two runs on the same ports test each other's code. Give each run its own ports.

To add the suite to an app that has none:

1. Add the `DefaultItemExcludes` line from [The test project](#the-test-project), or the build treats `e2e/` as the app's.
2. Run `npm install -D @playwright/test`.
3. Add the script `"test:e2e": "dotnet build && playwright test"`.
4. Copy the template's [`playwright.config.ts`](https://github.com/DennisVerhoeven/netjes/blob/main/packages/netjes/template/playwright.config.ts) and [`e2e/`](https://github.com/DennisVerhoeven/netjes/tree/main/packages/netjes/template/e2e).
5. Map `/healthz` as the template's `Program.cs` does, with `builder.Services.AddHealthChecks().AddNetjes()` and `app.MapHealthChecks("/healthz")`. Or change the two `url`s in the config to a page the app serves.
6. Adjust the specs in `e2e/home.spec.ts` to the app's pages. They test the template's home page.

The config and the specs run in Node, so they type-check with Node's types. `tsconfig.node.json` in [the guide for an existing app](../getting-started.md#add-netjes-to-an-existing-app) lists them.

### Wait for hydration

Until the page has hydrated, a `<Link>` loads the next page in full, a `<Form>` posts natively and an `onClick` handler does not run. A test that clicks or types too early can pass on the path a browser without JavaScript takes. Once the client router runs in the document, Netjes puts `data-netjes-hydrated` on `<html>`, with an empty value. After each full page load, wait for it before the test's first click or keystroke:

```ts
await page.goto('/guestbook');
await page.locator('html[data-netjes-hydrated]').waitFor({ state: 'attached' });
```

`waitFor` waits until the test times out, unless the config sets an `actionTimeout`. The same wait as a web-first assertion retries for `expect`'s timeout (5 seconds by default):

```ts
await expect(page.locator('html')).toHaveAttribute('data-netjes-hydrated', '');
```

What the mark says, and what it does not:

- **The client router runs in this document.** React has hydrated the page, except the content of its Suspense boundaries. Or React has rendered the page in the browser because no Node process was ready ([the client-rendered fallback](rendering-and-streaming.md#when-no-sidecar-is-ready)). The router has keyed the history entry, listens for back and forward, and is the page's action client, so a server action call goes out at once.
- **Each document gets its own.** After a reload, or a back or forward that loads the page again, the new document has no mark until its own router runs. A client navigation keeps it.
- **It does not say that every Suspense boundary has hydrated.** React hydrates a boundary's content in a pass of its own after the rest of the page. That covers a `loading.tsx` and the page's own boundaries. Content still streaming in hydrates once it arrives. A click on such content before React gets to it makes React hydrate it at once and then handle the click. Content that has not arrived cannot be clicked, so wait for it to show, as Playwright's actions do.
- **The server never renders it.** A test with JavaScript turned off never sees it. A page whose modules fail to load never gets it either. The page stays as the server rendered it, without the client router, and a test that waits for the mark times out.

Do not wait for the router's key in `history.state`. The key is internal. The browser keeps a history entry's state when it loads the document again, so after a reload the key is there before any of the page's scripts has run.

### Focus, announcements and other spellings

A browser shows three things that a component test does not:

- After a client navigation to another page, the focus starts over at the top of the document, on `body` ([Focus and announcements](routing.md#focus-and-announcements)). A test that types right after a navigation focuses its field first, as `locator.fill()` does. `page.keyboard.type()` on its own types into `body`.
- After a navigation to another path or query, the router puts the new page's name in a live region after the app's content. A test that reads the text of a whole container such as `body` gets the region's text too, so read the element you mean. The region has no role. Find it with `page.locator('[data-netjes-route-announcer]')`.
- A URL in another case of a page's literal segments, such as `/About` for `app/about/page.tsx`, answers 308 to the file's spelling on Kestrel. The `WebApplicationFactory` tests above get the page instead ([One URL per page](routing.md#one-url-per-page)).

## In CI

```bash
npm ci
npx netjes generate --check                # the committed generated/netjes.ts matches the C# code
npm run typecheck
npm test                                   # Vitest
dotnet test tests/MyApp.Tests -c Release   # loaders and actions
npx playwright install --with-deps chromium
npm run test:e2e                           # dotnet build, for the Debug build that dotnet run --no-build starts, then Playwright
```

`netjes generate --check` runs the app once in command mode, without a build or a Node process, on a throwaway loopback port. It exits 1 when the generated types are out of date. An app that does not start fails the check with the exception's message, for example one with a loader or action that minimal APIs cannot bind. Startup code that needs a database can skip that work with `app.GetNetjesCommand()`; see the [CLI reference](../reference/cli.md#netjes-generate).
