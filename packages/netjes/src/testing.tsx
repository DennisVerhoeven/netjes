// Test harness for components and pages that use Netjes: `render(<Page />, { wrapper: createTestApp().Wrapper })`.
// The router is a fake: it records what the component asked for and moves to the new URL, but loads nothing.
// renderDocument renders a page's whole document instead, as the server would send it.
import { type DefaultOptions, QueryClient, QueryClientProvider, hydrate } from '@tanstack/react-query';
import { type ReactNode, useLayoutEffect, useMemo, useState } from 'react';
import { type ActionClient, type ActionState, setActionClient } from './actions.tsx';
import type { AntiforgeryToken, PagePayload, Params, Placement } from './payload.ts';
import { PublicConfigProvider } from './public-config.tsx';
import { dehydratedStateOf, mergeOptions } from './query.tsx';
import { NavigationGuards } from './navigation-guard.ts';
import { type HistoryContextValue, type InternalRouter, type NavigationState, RouterContexts, type SubmitBody } from './router.tsx';

export { type RenderDocumentOptions, inlineScriptHashes, renderDocument } from './render-document.tsx';
export type { DocumentHead, HeadIcon } from './payload.ts';

/** What the fake app of `createTestApp` reports to the components under test. */
export type TestAppOptions = {
  /** The current URL. Default `/`. */
  url?: string;
  /** The page's route pattern, e.g. `/blog/[slug]`. */
  route?: string;
  /** What `useLocale()` returns. */
  locale?: string;
  /** What `useDraftMode()` reports. */
  draftMode?: boolean;
  /** What `usePublicConfig()` returns, like the server's `Netjes:PublicConfig` section. */
  publicConfig?: Record<string, unknown>;
  params?: Params;
  /** What the server would send as `SharedProps`. */
  shared?: unknown;
  /**
   * Each mounted page package's URL for the page, by npm name, as the server sends it: `{ '@acme/help-center': '/help' }`,
   * without the base path, or `null` for a prefix whose value the page has none for. The links, forms and router hooks
   * of the package's generated file go below it.
   */
  mounts?: Record<string, string | null>;
  /**
   * The pages a package has at a second prefix, by npm name, as the server sends them:
   * `{ '@acme/help-center': { url: '/office', paths: ['/people'], except: ['/people/join'] } }`. The package is in
   * `mounts` too.
   */
  placements?: Record<string, Placement>;
  /** Seeded into the QueryClient the way `PageResult.WithQuery` seeds it, as of now. */
  queries?: ReadonlyArray<{ key: readonly unknown[]; data: unknown }>;
  /**
   * Like `netjes({ query: { defaultOptions } })`, merged over the harness's own: failed queries and mutations are tried
   * as often as in the app, with no wait between the tries, and no query's data is garbage-collected.
   */
  defaultOptions?: DefaultOptions;
  /** What `useNavigation()` returns. Default idle. */
  navigation?: NavigationState;
  /**
   * The `useHistoryState` values of the history entry on screen, by name: what a navigation carried into it
   * (`historyState`), or what an earlier visit left there. Default none.
   */
  historyState?: Record<string, unknown>;
  /**
   * What `usePageActionState()` returns after the page action's input failed its checks, as the server sends it with a
   * 422: the errors per field and the submitted values of the fields the action declares (default none). `status` is
   * the failure's status, 422 by default, or 429 for a post the rate limiter refused. It belongs to the page, so `route`
   * names it; without `route`, the page is the URL's path. Default no failure.
   */
  pageActionState?: { errors: Record<string, string[]>; values?: Record<string, string | string[]>; status?: number };
  /** The token `<Form method="post">` adds. Default a test token; `false` for none. */
  antiforgery?: AntiforgeryToken | false;
  queryClient?: QueryClient;
  /**
   * Answers server action calls by name; unknown actions succeed with no result. Like `.WithQuery` and
   * `.Invalidate` in C#, an answer can set and invalidate query entries.
   */
  actions?: Record<string, (input: unknown) => TestActionAnswer | Promise<TestActionAnswer>>;
};

/** What a fake server action answers: a success or failure state, plus query entries to set or invalidate. */
export type TestActionAnswer = ActionState<unknown> & {
  queries?: ReadonlyArray<{ key: readonly unknown[]; data: unknown }>;
  invalidate?: ReadonlyArray<readonly unknown[]>;
  /** After a failure: the submitted fields the state's `values` keep, as the server names them (the action's declared, non-private fields). Default: all. */
  fields?: readonly string[];
  /**
   * After a failure other than a 422: the message the server would send, which the `ServerActionError` then carries, as
   * the server does for a 4xx (`Forbidden`) and for a 5xx with error details on. Without one, the call fails as a 5xx
   * does with error details off: the error's message is Netjes's own and `withheld` is true.
   */
  message?: string;
};

/** One thing the component under test did: a navigation, a router call, a form post or a server action call. */
export type TestNavigation =
  | { type: 'push' | 'replace'; href: string; historyState?: Readonly<Record<string, unknown>> }
  | { type: 'refresh' | 'back' | 'forward' }
  | { type: 'submit'; action: string; data: URLSearchParams | FormData }
  | { type: 'action'; name: string; input: unknown };

/** The fake app `createTestApp` returns: a wrapper for Testing Library and a record of what the components did. */
export type TestApp = {
  /** Pass as Testing Library's `wrapper`. */
  Wrapper: (props: { children: ReactNode }) => ReactNode;
  /** Every navigation, router call and form post, in order. */
  navigations: TestNavigation[];
  queryClient: QueryClient;
};

/**
 * Registers the stand-in in the commit, and only then: a render React throws away (`renderToString`, children that
 * threw) leaves calls made outside any Wrapper failing at once. React runs the effects of earlier siblings first, and
 * a component's after those of the components inside it, so rendered ahead of the children this runs before any of
 * their effects, layout effects included.
 */
function RegisterActionClient({ client }: { client: ActionClient }) {
  useLayoutEffect(() => setActionClient(client), [client]);
  return null;
}

const TEST_TOKEN: AntiforgeryToken = { formFieldName: '__RequestVerificationToken', headerName: 'RequestVerificationToken', requestToken: 'test-token' };

/**
 * The harness's own query defaults, over the app's: a failed query or mutation is tried as often as in the app, but
 * without the wait between the tries (TanStack Query's 1, 2 and 4 seconds would outlast a test), and data stays in the
 * client for the whole test.
 */
const HARNESS_DEFAULTS: DefaultOptions = { queries: { retryDelay: 0, gcTime: Number.POSITIVE_INFINITY }, mutations: { retryDelay: 0 } };

/** The app's `netjes({ query })` defaults, where Netjes's Vitest setup file keeps them (src/testing-vitest.ts). */
const APP_QUERY_DEFAULTS = Symbol.for('netjes.testing.queryDefaults');

function appQueryDefaults(): DefaultOptions | undefined {
  return (globalThis as Record<symbol, DefaultOptions | undefined>)[APP_QUERY_DEFAULTS];
}

function dataOf(body: SubmitBody): URLSearchParams | FormData {
  return body.contentType === null ? body.body : new URLSearchParams(body.body);
}

/** Creates a fake app around the components under test: pass its `Wrapper` to Testing Library's `render`. The router loads nothing; it records what was asked of it. */
export function createTestApp(options: TestAppOptions = {}): TestApp {
  const navigations: TestNavigation[] = [];
  // The Netjes defaults, then the app's, then the harness's, then the test's.
  const defaultOptions = mergeOptions(appQueryDefaults(), HARNESS_DEFAULTS, options.defaultOptions);
  const queryClient = options.queryClient ?? new QueryClient({ defaultOptions });
  const now = Date.now();
  const seeded = dehydratedStateOf(options.queries?.map((query) => ({ ...query, updatedAt: now })));
  if (seeded) hydrate(queryClient, seeded);
  const initialUrl = new URL(options.url ?? '/', window.location.origin);
  // Forms without an action post to the current URL, which they read from the window.
  window.history.replaceState(null, '', initialUrl.href);
  const antiforgery = options.antiforgery === false ? undefined : (options.antiforgery ?? TEST_TOKEN);
  // The router's stand-in for server action calls: records each one and answers it from `options.actions`.
  const actionClient: ActionClient = {
    async invoke(name, _url, input) {
      navigations.push({ type: 'action', name, input });
      const answer: TestActionAnswer = (await options.actions?.[name]?.(input)) ?? { ok: true, result: undefined };
      for (const query of answer.queries ?? []) queryClient.setQueryData(query.key, query.data);
      for (const queryKey of answer.invalidate ?? []) void queryClient.invalidateQueries({ queryKey: [...queryKey] });
      return answer.ok
        ? { kind: 'action', ok: true, status: 200, result: answer.result, revalidate: false }
        : {
            kind: 'action',
            ok: false,
            status: answer.status,
            errors: answer.errors,
            ...(answer.fields ? { fields: [...answer.fields] } : {}),
            ...(answer.message !== undefined ? { message: answer.message } : {}),
            revalidate: false,
          };
    },
  };

  function Wrapper({ children }: { children: ReactNode }) {
    const [url, setUrl] = useState(initialUrl);
    // The useHistoryState values of the entry on screen, and their lineage: as the router's, a navigation to another page
    // starts a new one, and a setter of the lineage before sets nothing.
    const [historyEntry, setHistoryEntry] = useState<Pick<HistoryContextValue, 'lineage' | 'values'>>(() => ({
      lineage: 0,
      values: options.historyState ?? {},
    }));
    // Stable, as the router's, so a setter is a new function only in a new lineage.
    const [historyWriters] = useState<Pick<HistoryContextValue, 'set' | 'onRestore'>>(() => ({
      set: (lineage, name, compute) =>
        setHistoryEntry((entry) => (entry.lineage === lineage ? { lineage, values: { ...entry.values, [name]: compute(entry.values) } } : entry)),
      onRestore: () => () => {},
    }));
    const history = useMemo<HistoryContextValue>(() => ({ ...historyEntry, ...historyWriters }), [historyEntry, historyWriters]);
    const [guards] = useState(() => new NavigationGuards());
    const router = useMemo<InternalRouter>(() => {
      const go = (type: 'push' | 'replace', href: string, historyState: Readonly<Record<string, unknown>> | undefined) => {
        navigations.push(historyState ? { type, href, historyState } : { type, href });
        const next = new URL(href, window.location.href);
        // As the router does: a page that stays keeps its values, another starts over; what the navigation carries goes on top.
        const stays = next.pathname === window.location.pathname;
        setHistoryEntry(({ lineage, values }) =>
          stays ? { lineage, values: { ...values, ...historyState } } : { lineage: lineage + 1, values: { ...historyState } },
        );
        window.history.replaceState(null, '', next.href);
        setUrl(next);
        return Promise.resolve();
      };
      // As the router does: a guard that holds is asked first, except about a fragment of the page on screen or
      // another site, and the navigation is recorded once the guards let it go on. One that goes at once, as no guard
      // holds, takes the place of an attempt still waiting for its answer.
      const guarded = (type: 'push' | 'replace', href: string, historyState: Readonly<Record<string, unknown>> | undefined) => {
        const next = new URL(href, window.location.href);
        const here = new URL(window.location.href);
        const keepsPage = next.hash !== '' && next.pathname === here.pathname && next.search === here.search;
        if (next.origin !== here.origin || keepsPage) return go(type, href, historyState);
        return guards.attempt(next.pathname + next.search + next.hash, type, () => go(type, href, historyState));
      };
      return {
        push: (href, navigateOptions) => guarded('push', href, navigateOptions?.historyState),
        replace: (href, navigateOptions) => guarded('replace', href, navigateOptions?.historyState),
        prefetch: () => {},
        refresh: () => {
          navigations.push({ type: 'refresh' });
          return Promise.resolve();
        },
        back: () => navigations.push({ type: 'back' }),
        forward: () => navigations.push({ type: 'forward' }),
        submit: (action, body) => {
          navigations.push({ type: 'submit', action: action.href, data: dataOf(body) });
          return Promise.resolve();
        },
        onActionResponse: () => () => {},
        onCookiesChanged: () => () => {},
      };
    }, [guards]);
    const payload = useMemo<PagePayload>(() => {
      const route = options.route ?? (options.pageActionState ? url.pathname : null);
      return {
        kind: 'page',
        route,
        page: null,
        segments: [],
        props: {},
        params: options.params ?? {},
        shared: options.shared ?? null,
        status: options.pageActionState ? (options.pageActionState.status ?? 422) : 200,
        url: url.pathname + url.search,
        version: 'test',
        ...(antiforgery ? { antiforgery } : {}),
        ...(options.draftMode ? { draftMode: true } : {}),
        ...(options.locale ? { locale: options.locale } : {}),
        ...(options.mounts ? { mounts: options.mounts } : {}),
        ...(options.placements ? { placements: options.placements } : {}),
        ...(options.pageActionState && route !== null
          ? {
              actionState: {
                action: route,
                status: options.pageActionState.status ?? 422,
                errors: options.pageActionState.errors,
                values: options.pageActionState.values ?? {},
              },
            }
          : {}),
      };
    }, [url]);

    return (
      <QueryClientProvider client={queryClient}>
        <PublicConfigProvider value={options.publicConfig ?? {}}>
          <RouterContexts router={router} payload={payload} url={url} navigation={options.navigation ?? { state: 'idle' }} history={history} guards={guards}>
            <RegisterActionClient client={actionClient} />
            {children}
          </RouterContexts>
        </PublicConfigProvider>
      </QueryClientProvider>
    );
  }

  return { Wrapper, navigations, queryClient };
}
