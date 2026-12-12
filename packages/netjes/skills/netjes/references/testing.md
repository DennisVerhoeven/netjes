# Testing

Write the test first and watch it fail for the reason you expect. Then change the code. Assert what a user or a browser observes: rendered text, roles, URLs, status codes and the props a page receives. Not internals.

## Components and pages: Vitest

`netjes()` in `vite.config.ts` sets up Vitest. Tests sit next to the code as `*.test.tsx` and run with `npm test`. The setup:

- jsdom, and Testing Library's cleanup. A config with `setupFiles` of its own lists `netjes/testing/setup` in them.
- `e2e/`, `dist/`, `bin/` and `obj/` are excluded.
- In every app, Netjes's own setup file, `netjes/testing/vitest`, makes Testing Library work with fake timers and hands `createTestApp` the app's query defaults. A page package's tests run without the plugin and list it in `setupFiles`.

Vitest 5 shares the root's Vite server with inline `test.projects` by default, and they get none of this. Set `sharedViteServer: false` in the root's `test` options.

```tsx
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createTestApp } from 'netjes/testing';
import { expect, it } from 'vitest';
import { HelloForm } from './HelloForm.tsx';

it('shows the validation error from C# next to the field', async () => {
  const app = createTestApp({
    actions: { 'home.greet': () => ({ ok: false, status: 422, errors: { name: ['Tell us your name.'] } }) },
  });
  render(<HelloForm />, { wrapper: app.Wrapper });

  await userEvent.click(screen.getByRole('button', { name: 'Say hello' }));

  expect(await screen.findByText('Tell us your name.')).toBeDefined();
});
```

`createTestApp({ url, params, shared, queries, defaultOptions, navigation, antiforgery, pageActionState, historyState, actions })` returns `{ Wrapper, navigations, queryClient }`.

- `url` and `params` set what `usePathname`, `useSearchParams` and `useParams` see.
- `shared` is what `useSharedProps` returns.
- `queries: [{ key, data }]` seeds TanStack Query as a loader's `.WithQuery` would.
- `defaultOptions` goes over the app's query defaults, and `actions` answers server action calls by name.
- `pageActionState: { errors, values }` is what `usePageActionState()` returns after a page action's input failed its checks. The status is 422, or `status: 429` for a post the rate limiter refused. The page is the one `route` names, else the URL's path.
- `historyState: { name: value }` is what `useHistoryState` reads for the entry on screen, as a navigation carried it or an earlier visit left it, for example a record page's `{ list: '/orders?status=open' }`.

- **Query retries.** The `QueryClient` starts from the app's `netjes({ query: { defaultOptions } })`. A failed query or mutation is tried as often as in the app, with no wait between tries. The test sees the app's error after its last try. `{ queries: { retry: false } }` shows it after the first request.
- **Seeded data and `staleTime`.** Seeded data is fresh for the app's `staleTime`, counted from `createTestApp()`. With a `staleTime` of 0, or after a fake clock moved past it, a seeded query is fetched again as it mounts. Answer that request with MSW or pass `{ queries: { staleTime: 60_000 } }`.
- **Action answers.** An answer is `{ ok: true, result }` or `{ ok: false, status: 422, errors }`. `fields: ['email']` names the fields a failed state's `values` keep, as the server does.
- **Other failures.** A failure other than a 422 throws a `ServerActionError`. Its message is withheld unless the answer has the `message` the server would send: `{ ok: false, status: 403, errors: {}, message: 'Forbidden' }`.
- **Wrapper.** A component that calls an action, even from an effect as it mounts, must render inside `app.Wrapper`. Outside it the call fails with "called before the page was ready".
- **History state.** A value a component sets is kept. A push or a replace keeps the values of the same path. A push to another path starts over and sets what it carried, as the router does.
- **Navigation guard.** A component with `useNavigationGuard` that holds is asked about a push or a replace (a link, a GET form) first. `navigations` records it once the guard proceeds. `back` and `forward` are recorded unasked.

`navigations` records what the component did:

| Entry | Meaning |
|---|---|
| `{ type: 'push' \| 'replace', href }` | A navigation, with `historyState` when it carried any: `{ type: 'push', href: '/orders/7', historyState: { list: '/orders' } }`. |
| `{ type: 'refresh' \| 'back' \| 'forward' }` | A router call. |
| `{ type: 'submit', action, data }` | A form post. |
| `{ type: 'action', name, input }` | An action call. |

Render a page component with the props its loader would send:

```tsx
render(<Post title="Hello" body="..." />, { wrapper: createTestApp({ url: '/blog/hello' }).Wrapper });
```

A page made with `definePage` parses its props with its schema, so props the loader could not send fail the test with `Invalid props: ...`.

### The whole document

`renderDocument` from `netjes/testing` resolves with the document as the server sends it: the layouts, the head and Netjes's inline scripts.

```ts
// @vitest-environment node
const html = await renderDocument('app/blog/[slug]/page.tsx', {
  props, params: { slug: 'hello' }, url: '/blog/hello', layouts: { 'app/blog/layout.tsx': { categories } }, shared,
});
```

- In a DOM environment `renderDocument` rejects, because the server renders without a DOM. Start the file with `// @vitest-environment node`.
- No C# runs: pass what the loaders would send. A layout that `layouts` does not name gets no props.
- These are not in the document: metadata from C#, the antiforgery token, the locale, draft mode, the base path and the image optimiser's settings. Query entries seeded with `.WithQuery` are missing too, so a `useQuery` renders without its data.
- A boundary file renders inside the layouts down to its own folder. `global-error` renders without any layout, with no route.
- A Promise in the props is a `Page.Defer` value. Pass `signal: AbortSignal.timeout(1000)` when one may never settle.

`inlineScriptHashes(html)` is async. It resolves to the `'sha256-…'` hashes of the document's inline scripts that a browser runs, for a Content-Security-Policy without a nonce. With no inline scripts of the app's own, they equal `CSP_SCRIPT_HASHES.split(' ')` from `netjes`. A new app's `app/document.test.ts` checks this for the home page:

```ts
expect(await inlineScriptHashes(html)).toEqual(CSP_SCRIPT_HASHES.split(' '));
```

The document is a crawler's: it has no React scripts that reveal a Suspense boundary for a visitor. It has no inline code of an `afterInteractive` or `lazyOnload` `<Script>` either, because the browser adds that code: its hash goes in the policy only. A `beforeInteractive` `<Script>`'s inline code is in the document: its hash goes in the policy and in the list a test expects from `inlineScriptHashes`.

### Fake timers

- Testing Library works with them. After `vi.useFakeTimers()`, create the user with `userEvent.setup({ advanceTimers: vi.advanceTimersByTime })`.
- `findBy…` and `waitFor` move the fake clock on while they wait. Their timeout counts fake time.
- Run a timer that `fireEvent` started by wrapping `vi.advanceTimersByTimeAsync(ms)` in `await act`.
- Call `vi.useRealTimers()` in an `afterEach`.

## Loaders and actions: C#

An app made with `netjes new` has a test project in `tests/<App>.Tests`, with an `AppFactory` set up as below and tests of the home page. `dotnet test tests/<App>.Tests` runs them.

In another app, copy the setup from the [testing guide](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/testing.md#c-tests-of-loaders-and-actions). First add `<DefaultItemExcludes>$(DefaultItemExcludes);tests/**;e2e/**</DefaultItemExcludes>` to the app's project: the Web SDK compiles everything below it.

- **Loader logic:** call the loader or its method and read `PageResult<T>.Props` in an xUnit test.
- **Data access:** use a real database (Testcontainers), not an in-memory fake.
- **Endpoints:** test the real app with `WebApplicationFactory<Program>` from `Microsoft.AspNetCore.Mvc.Testing`. ASP.NET Core 10 makes the `Program` class of top-level statements public, so the test project sees it.

An endpoint test needs no Node. The factory sets:

```csharp
builder.UseEnvironment("Testing");
builder.UseSetting("Netjes:Mode", "Development");
builder.ConfigureServices(services =>
{
    services.AddSingleton<ISsrRenderer, FixedHtml>();
    services.Configure<NetjesOptions>(options => options.TypesFile = null);
});
```

- `Netjes:Mode` is `Development`: routes come from `app/`.
- `FixedHtml` is your own `ISsrRenderer` (`Netjes.Rendering`), returning fixed HTML.
- `TypesFile` is `null`. In development mode the app rewrites `generated/netjes.ts` at startup. A test run that did would let a later `netjes generate --check` pass on a stale committed file.
- The environment is `Testing`. `WebApplicationFactory` uses `Development` unless told otherwise, and there Netjes output-caches no page, so a test of `CachePage` would see every request render.
- When the app cannot start (no build in Production, `node` not found), `CreateClient()` throws an `InvalidOperationException` that says why.

Request a page as the client router does: `client.DefaultRequestHeaders.Add(NetjesHeaders.Data, "1")` sets `X-Netjes-Data: 1`. The answer is the page payload as JSON, with `props`, `status` and `antiforgery`. A page with `Page.Defer` values answers NDJSON, payload first.

Server actions are `POST /_netjes/actions/{name}`. Call one as the client router does:

- Send the fields form-encoded, with `X-Netjes-Data: 1`.
- Send the payload's `antiforgery.requestToken` in the header named by `antiforgery.headerName`. Use a client that keeps cookies, so the antiforgery cookie goes along. `GET /_netjes/antiforgery` returns a token too.
- A plain form post, as without JavaScript, sends the token as the `antiforgery.formFieldName` field instead.

## End to end: Playwright

An app made with `netjes new` has `playwright.config.ts`, `e2e/home.spec.ts` and `npm run test:e2e`. Run `npx playwright install chromium` once. Playwright tests go in `e2e/`, which Vitest skips.

Build the app once with `dotnet build`, as `npm run test:e2e` does. Then run the tests against two servers, each waiting on `/healthz`:

- Development: `dotnet run --no-build --no-launch-profile` with `ASPNETCORE_ENVIRONMENT=Development` and a `Netjes__ViteDevPort` of its own.
- Production: `npm run build`, then `dotnet run --no-build --no-launch-profile` with `ASPNETCORE_ENVIRONMENT=Production`.

Playwright starts its servers at once, so two `dotnet run` without `--no-build` would build the same project at the same time.

Test the forms with `test.use({ javaScriptEnabled: false })` too. They must post, show errors and keep what was typed.

With JavaScript on, wait for hydration after each full page load, before the first click or keystroke. Until then links load pages in full and forms post natively, so a test can pass without the client. Netjes sets `data-netjes-hydrated` on `<html>` once the router runs:

```ts
await page.goto('/');
await expect(page.locator('html')).toHaveAttribute('data-netjes-hydrated', '');
```

`page.locator('html[data-netjes-hydrated]').waitFor({ state: 'attached' })` waits for it without `expect`'s 5-second limit. Never wait on `history.state`. A reload keeps it, so it is there before the page's scripts have run. Content inside a Suspense boundary can hydrate after the mark, but React hydrates it first when a click lands on it.

## Before calling a change done

```bash
npm test && npm run typecheck && dotnet build && npx netjes generate --check
```

Then run `npm run routes`, which must print no new warnings. Where the app has them, also run `dotnet test tests/<App>.Tests`, and `npm run test:e2e` for a change to a page or a form.

## More

[Testing](https://github.com/DennisVerhoeven/netjes/blob/main/docs/guides/testing.md) in the guides, and [`createTestApp`](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/react-api.md#createtestapp) and [`renderDocument`](https://github.com/DennisVerhoeven/netjes/blob/main/docs/reference/react-api.md#renderdocument) in the React API.
