import { mounted } from '../src/mounted.tsx';
import { keepOffline } from '../src/offline.ts';
import { Form } from '../src/form.tsx';
import { createPortal } from 'react-dom';
import { Link, useLinkStatus } from '../src/link.tsx';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { Script } from '../src/script.tsx';
import { serverAction, useAction } from '../src/actions.tsx';
import { useReportWebVitals } from '../src/vitals.tsx';
import { renderToString } from 'react-dom/server';
import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { Activity, StrictMode, useState, useEffect, useLayoutEffect, type ReactNode } from 'react';
import { createModuleLoader } from '../src/modules.ts';
import type { NavigationAttempt } from '../src/navigation-guard.ts';
import { RouterProvider, useInternalRouter, useHistoryState, useNavigationGuard, useNavigation, type InternalRouter } from '../src/router.tsx';

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function setup(instantLoading = true, throws = false, editor?: React.ComponentType, Shared?: React.ComponentType, loadingPage?: Promise<{default: () => ReactNode}>, navigationType?: string) {
  vi.useFakeTimers();
  // Each mount starts a new tab. jsdom otherwise accumulates the entries of all preceding tests.
  if (!navigationType) vi.spyOn(history,'length','get').mockReturnValue(1);
  if (navigationType) vi.spyOn(performance,'getEntriesByType').mockReturnValue([{type:navigationType} as PerformanceNavigationTiming]);
  history.replaceState({custom:'kept'}, '', '/old');
  let router!: InternalRouter;
  let channel!: BroadcastChannel;
  vi.stubGlobal('BroadcastChannel', class {
    constructor() { channel = this as unknown as BroadcastChannel; }
    postMessage() {}
    close() {}
  });
  const held = vi.fn();
  const hard = vi.fn();
  const showDocument = vi.fn();
  const loading = vi.fn(async () => ({ default: () => { if (throws) throw new Error('fallback failed'); return <p>Loading</p>; } }));
  const changed = () => channel.onmessage?.(new MessageEvent('message', {data:'cookies-changed'}));
  const loader = createModuleLoader({
    '/app/layout.tsx': async () => ({ default: ({children,modal}: {children: ReactNode; modal?: ReactNode}) => {
      router = useInternalRouter();
      const navigation = useNavigation();
      const [armed, arm] = useState(false);
      useNavigationGuard({when:armed, onAttempt: attempt => {
        if (attempt.to === '/held') { held(); attempt.stay(); }
        else attempt.proceed();
      }});
      return <main>{Shared && <Shared/>}<button onClick={() => arm(true)}>Protect</button>{navigation.state === "idle" && navigation.error && <p data-status={String(navigation.error.status)}>Failed</p>}<input aria-label="layout"/>{children}{modal}</main>;
    }}),
    '/app/old/page.tsx': async () => ({ default: editor ?? (() => <input aria-label="draft"/>) }),
    '/app/new/loading.tsx': loading,
    '/app/loading.tsx': async () => ({default: () => <p>Shared fallback</p>}),
    '/app/new/deep/loading.tsx': async () => ({default: () => <p>Deep fallback</p>}),
    '/app/new/deep/page.tsx': async () => ({default: () => <p>Deep</p>}),
    '/app/other/page.tsx': async () => ({default: () => <p>Other</p>}),
    '/app/@modal/(.)new/page.tsx': async () => ({default: () => <aside>Intercepted</aside>}),
    '/app/@modal/default.tsx': async () => ({default: () => <aside>Parallel</aside>}),
    '/app/new/page.tsx': async () => loadingPage ?? ({ default: () => <p>Done</p> }),
  });
  const initial = { antiforgery:{formFieldName:'test',headerName:'X-Test',requestToken:'test'}, kind:'page' as const, page:'app/old/page.tsx', url:'/old', route:'/old', segments:[{id:'app', layout:'app/layout.tsx'}], status:200, version:'1', props:{}, shared:{}, params:{} };
  let resolve!: (value: Response) => void;
  const promise = new Promise<Response>(done => { resolve = done; });
  const response = {promise, resolve};
  vi.stubGlobal('fetch', vi.fn(() => response.promise.then(value => value.clone())));
  render(<RouterProvider showDocument={showDocument} hardNavigate={hard} instantLoading={instantLoading} loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
  const answer = () => response.resolve(Response.json({...initial, page:'app/new/page.tsx', url:'/new', route:'/new'}));
  return { router, response, answer, changed, held, hard, showDocument, initial, loading };
}

async function tick(ms: number) {
  await act(() => vi.advanceTimersByTimeAsync(ms));
}

it('keeps the draft and layout through a failed slow navigation', async () => {
  const {router,response} = await setup();
  const draft = screen.getByLabelText('draft');
  const layout = screen.getByLabelText('layout');
  fireEvent.change(layout, {target:{value:'kept'}});
  fireEvent.change(draft, {target:{value:'half'}});
  const go = vi.spyOn(history,'go').mockImplementation(() => {});
  act(() => { void router.push('/new'); });
  await tick(99);
  expect(screen.queryByText('Loading')).toBeNull();
  await tick(1);
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(screen.getByLabelText('layout')).toBe(layout);
  expect(draft.style.display).toBe('none');
  expect(location.pathname).toBe('/new');
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(go).toHaveBeenCalledWith(-1);
  expect(screen.getByText('Failed')).toBeTruthy();
  expect((screen.getByLabelText('layout') as HTMLInputElement).value).toBe('kept');
  expect(draft.style.display).toBe('');
  expect((draft as HTMLInputElement).value).toBe('half');
});

it.each([true,false])('commits the answer with instant loading %s', async enabled => {
  const {router,answer} = await setup(enabled);
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(!!screen.queryByText('Loading')).toBe(enabled);
  expect(location.pathname).toBe(enabled ? '/new':'/old');
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it('Back cancels the preview and ignores a late answer', async () => {
  const {router, answer} = await setup();
  const state = history.state;
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  history.replaceState(state, '', '/old');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate', {state})); });
  await act(async () => answer());
  expect(screen.queryByText('Loading')).toBeNull();
  expect(screen.getByLabelText('draft').style.display).toBe('');
});

it('a ready prefetch commits without showing the fallback', async () => {
  const {router, answer} = await setup();
  router.prefetch('/new');
  await act(async () => answer());
  await act(() => router.push('/new'));
  await tick(101);
  expect(fetch).toHaveBeenCalledTimes(1);
  expect(screen.getByText('Done')).toBeTruthy();
  expect(screen.queryByText('Loading')).toBeNull();
});

async function visiblePreview() {
  const app = await setup();
  const before = history.state;
  const push = vi.spyOn(history,'pushState');
  act(() => { void app.router.push('/new'); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(location.pathname).toBe('/new');
  const other = {...app.initial, page:'app/other/page.tsx', url:'/other', route:'/other'};
  return {...app, other, push, before};
}

it('follows a redirect after showing the preview', async () => {
  const {response,other,push} = await visiblePreview();
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(other));
  await act(async () => response.resolve(Response.json({kind:'redirect',location:'/other',version:'1'})));
  expect(screen.getByText('Other')).toBeTruthy();
  expect(location.pathname).toBe('/other');
  expect(push).toHaveBeenCalledTimes(1);
});

it.each(['notFound','error'])('replaces a wrong preview with the server %s boundary', async pageKind => {
  const {response,other} = await visiblePreview();
  const status = pageKind === 'error' ? 500 : 404;
  await act(async () => response.resolve(Response.json({...other,url:'/new',status,pageKind},{status})));
  expect(screen.getByText('Other')).toBeTruthy();
  expect(screen.queryByText('Loading')).toBeNull();
});

it('a second click supersedes a visible preview and ignores the old answer', async () => {
  const {router,other,push,answer} = await visiblePreview();
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(other));
  await act(() => router.push('/other'));
  await act(async () => answer());
  expect(screen.getByText('Other')).toBeTruthy();
  expect(push).toHaveBeenCalledTimes(1);
  expect(location.pathname).toBe('/other');
});

it('a guard can refuse a second click while the original preview is visible', async () => {
  const {router,held,answer} = await visiblePreview();
  fireEvent.click(screen.getByText('Protect'));
  await act(async () => { void router.push('/held'); });
  expect(held).toHaveBeenCalledOnce();
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(fetch).toHaveBeenCalledOnce();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it('restarts on changed cookies during the preview without another history entry', async () => {
  const {changed,other,push,answer} = await visiblePreview();
  let fresh!: (response: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { fresh = resolve; }));
  await act(async () => { changed(); });
  await act(async () => answer());
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(screen.queryByLabelText('draft')).toBeNull();
  expect(document.activeElement?.hasAttribute('aria-busy')).toBe(true);
  await act(async () => fresh(Response.json(other)));
  expect(fetch).toHaveBeenCalledTimes(2);
  expect(screen.getByText('Other')).toBeTruthy();
  expect(push).toHaveBeenCalledOnce();
});

function landOnDraft(state: unknown) {
  history.replaceState(state,'','/old');
  window.dispatchEvent(new PopStateEvent('popstate',{state}));
}

it('hands another build to the browser from the draft entry after the preview', async () => {
  const {response,other,hard,before} = await visiblePreview();
  const go = vi.spyOn(history,'go').mockImplementation(() => {});
  await act(async () => response.resolve(Response.json({...other,version:'2'})));
  expect(go).toHaveBeenCalledWith(-1);
  expect(hard).not.toHaveBeenCalled();
  await act(async () => landOnDraft(before));
  expect(hard).toHaveBeenCalledWith(new URL('/other',location.href).href);
  expect(screen.queryByText('Loading')).toBeNull();
});

it('lets a newer click cancel the document handoff while Back lands', async () => {
  const {router,other,hard,before} = await visiblePreview();
  vi.spyOn(history,'go').mockImplementation(() => {});
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({...other,version:'2'}));
  await act(async () => { void router.push('/other'); });
  expect(hard).not.toHaveBeenCalled();
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(other));
  await act(async () => { void router.push('/other?again'); });
  await act(async () => landOnDraft(before));
  expect(hard).not.toHaveBeenCalled();
  expect(screen.getByText('Other')).toBeTruthy();
});

it('warms the loading module on intent before the page responds', async () => {
  const {router,loading,answer} = await setup();
  router.prefetch('/new');
  expect(loading).toHaveBeenCalledOnce();
  await act(async () => answer());
});

it('a fast answer cancels the loading timer', async () => {
  const {router,answer} = await setup();
  act(() => { void router.push('/new'); });
  await tick(99);
  await act(async () => answer());
  await tick(1);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(screen.getByText('Done')).toBeTruthy();
});

it.each([['/new/deep','Loading'], ['/other','Shared fallback']] as const)('chooses the nearest eligible fallback for %s', async (path,text) => {
  const {router,answer} = await setup();
  act(() => { void router.push(path); });
  await tick(100);
  expect(screen.getByText(text)).toBeTruthy();
  await act(async () => answer());
});

it('does not preview a query change on the same path', async () => {
  const {router,answer} = await setup();
  act(() => { void router.push('/old?filter=yes'); });
  await tick(100);
  expect(screen.queryByText('Shared fallback')).toBeNull();
  expect(screen.getByLabelText('draft').style.display).toBe('');
  await act(async () => answer());
});

it('previews an uncached history destination without pushing it again', async () => {
  const {answer} = await setup();
  const push = vi.spyOn(history,'pushState');
  history.replaceState(null,'','/new');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate')); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
  expect(push).not.toHaveBeenCalled();
});

it('a post does not start a preview or request parts', async () => {
  const {router, answer} = await setup();
  act(() => { void router.submit(new URL('/new',location.href), {body:new FormData(), contentType:null}); });
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(screen.getByLabelText('draft').style.display).toBe('');
  expect(location.pathname).toBe('/old');
  expect(vi.mocked(fetch).mock.calls[0]?.[1]?.method).toBe('POST');
  const headers = vi.mocked(fetch).mock.calls[0]?.[1]?.headers;
  expect(new Headers(headers).has('X-Netjes-Parts')).toBe(false);
  await act(async () => answer());
});

it('a slow replacement restores the previous address and entry on failure', async () => {
  const {router,response} = await setup();
  const state = history.state;
  const push = vi.spyOn(history,'pushState');
  act(() => { void router.replace('/new', {source:'link'}); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(push).not.toHaveBeenCalled();
  expect(history.state).toEqual(state);
  expect(location.pathname).toBe('/old');
});

it('keeps the draft when the speculative component throws and the server fails', async () => {
  const {router,response} = await setup(true,true);
  vi.spyOn(history,'go').mockImplementation(() => {});
  const draft = screen.getByLabelText('draft');
  fireEvent.change(draft,{target:{value:'kept'}});
  act(() => { void router.push('/new'); });
  await tick(100);
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(screen.getByLabelText('draft')).toBe(draft);
  expect((draft as HTMLInputElement).value).toBe('kept');
});

it('keeps a focused shared editor visible without a preview', async () => {
  const {router,answer} = await setup();
  const field = screen.getByLabelText('layout');
  field.focus();
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(document.activeElement).toBe(field);
  await act(async () => answer());
  expect(document.activeElement).toBe(field);
});

function DraftWithButton() {
  return <><input aria-label="draft"/><button>Continue</button></>;
}

for (const first of ['push','replace'] as const) {
  it.each(['push','replace','hash','Back','handoff','guard'] as const)(first + ' preview followed by %s', async next => {
    const {router,initial,response,hard,held} = await setup(true, false, DraftWithButton);
    const draft = screen.getByLabelText('draft');
    const layout = screen.getByLabelText('layout');
    fireEvent.change(draft,{target:{value:'draft'}});
    fireEvent.change(layout,{target:{value:'layout'}});
    const button = screen.getByText('Continue');
    button.focus();
    vi.stubGlobal("scrollY", 310);
    const before = history.state;
    const push = vi.spyOn(history,'pushState');
    const scroll = vi.spyOn(window,'scrollTo').mockImplementation(() => {});
    act(() => { void router[first]('/new', {source:'link'}); });
    await tick(100);
    expect(screen.getByText('Loading')).toBeTruthy();
    expect(screen.getByLabelText('layout')).toBe(layout);
    expect(document.activeElement?.hasAttribute('aria-busy')).toBe(true);
    expect(scroll).toHaveBeenCalledWith(0,0);
    expect(document.querySelector('[data-netjes-route-announcer]')?.textContent).toBe('');
    if (next === 'guard') {
      fireEvent.click(screen.getByText('Protect'));
      await act(async () => { void router.push('/held'); });
      expect(held).toHaveBeenCalledOnce();
      expect(screen.getByText('Loading')).toBeTruthy();
      expect(location.pathname).toBe('/new');
      vi.spyOn(history,'go').mockImplementation(() => {});
      await act(async () => response.resolve(new Response('',{status:503})));
    } else if (next === 'handoff') {
      vi.spyOn(history,'go').mockImplementation(() => {});
      await act(async () => response.resolve(Response.json({...initial,version:'other',url:'/document'})));
      if (first === 'push') await act(async () => landOnDraft(before));
      expect(hard).toHaveBeenCalledOnce();
      expect(hard).toHaveBeenCalledWith(new URL('/document',location.href).href);
      expect(location.pathname).toBe(first === 'push' ? '/old' : '/document');
    } else if (next === 'Back') {
      history.replaceState(before,'','/old');
      act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state:before})); });
      expect(location.pathname).toBe('/old');
    } else if (next === 'hash') {
      await act(() => router.push('/old#here'));
      expect(location.hash).toBe('#here');
      expect(push).toHaveBeenCalledTimes(1);
    } else {
      let release!: (response:Response) => void;
      vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
      act(() => { void router[next]('/other', {source:'link'}); });
      await tick(100);
      expect(screen.getByText('Shared fallback')).toBeTruthy();
      expect(location.pathname).toBe('/other');
      await act(async () => release(Response.json({...initial,route:'/other',url:'/other',page:'app/other/page.tsx'})));
      expect(screen.getByText('Other')).toBeTruthy();
      expect(push).toHaveBeenCalledTimes(first === 'push' || next === 'push' ? 1 : 0);
      if (first === 'replace' && next === 'push') expect(push.mock.calls[0]?.[2]).toContain('/other');
    }
    expect(screen.queryByText('Loading')).toBeNull();
    expect((screen.getByLabelText('layout') as HTMLInputElement).value).toBe('layout');
    const arrived = next === 'push' || next === 'replace';
    expect(document.activeElement).toBe(arrived ? document.body : button);
    expect(document.querySelector('[data-netjes-route-announcer]')?.textContent).toBe(arrived ? '/other' : '');
    expect(scroll).toHaveBeenLastCalledWith(0, arrived || next === 'hash' ? 0 : 310);
    if (arrived) expect(screen.queryByLabelText('draft')).toBeNull();
    else {
      expect(screen.getByLabelText('draft')).toBe(draft);
      expect((draft as HTMLInputElement).value).toBe('draft');
    }
  });
}

it.each(['interception','parallel slot'])('settles a preview with a server-selected %s', async mode => {
  const {initial,response} = await visiblePreview();
  const draft = screen.getByLabelText('draft');
  const target = {...initial,page:'app/new/page.tsx',route:'/new',url:'/new'};
  const answer = mode === 'interception'
    ? {...target,intercepts:[{segment:'app',slot:'modal',page:'app/@modal/(.)new/page.tsx',params:{}}]}
    : {...target,segments:[{...initial.segments[0],slots:{modal:'app/@modal/default.tsx'}}]};
  await act(async () => response.resolve(Response.json(answer)));
  expect(screen.queryByText('Loading')).toBeNull();
  if (mode === 'interception') {
    expect(screen.getByText('Intercepted')).toBeTruthy();
    expect(screen.getByLabelText('draft')).toBe(draft);
  } else {
    expect(screen.getByText('Parallel')).toBeTruthy();
    expect(screen.getByText('Done')).toBeTruthy();
  }
});

it('keeps the visible page and its draft through a cookie change without a preview', async () => {
  const {initial, changed, response} = await setup();
  const draft = screen.getByLabelText('draft');
  fireEvent.change(draft, {target: {value: 'typed'}});
  act(() => { changed(); });
  expect(screen.getByLabelText('draft')).toBe(draft);
  await act(async () => response.resolve(Response.json(initial)));
  expect(screen.getByLabelText('draft')).toBe(draft);
  expect((draft as HTMLInputElement).value).toBe('typed');
});

it.each(['success', 'redirect', 'notFound', 'error', 'cookie change', 'failure', 'Forward after Back'])(
  'settles draft, layout, focus, scroll and announcement on %s', async ending => {
    const {initial, router, response, changed} = await setup(true, false, DraftWithButton);
    const draft = screen.getByLabelText('draft');
    const layout = screen.getByLabelText('layout');
    fireEvent.change(draft, {target: {value: 'draft'}});
    fireEvent.change(layout, {target: {value: 'layout'}});
    const button = screen.getByText('Continue');
    button.focus();
    const previous = history.state;
    const scroll = vi.spyOn(window, 'scrollTo').mockImplementation(() => {});
    vi.stubGlobal('scrollY', 310);
    vi.spyOn(history, 'go').mockImplementation(() => {});
    act(() => { void router.push('/new'); });
    await tick(100);
    const announcement = () => document.querySelector('[data-netjes-route-announcer]')?.textContent;
    expect(announcement()).toBe('');
    expect(document.activeElement?.hasAttribute('aria-busy')).toBe(true);
    expect(scroll).toHaveBeenLastCalledWith(0, 0);
    if (ending === 'Forward after Back') {
      const next = history.state;
      const traverse = (state: unknown, path: string) => {
        history.replaceState(state, '', path);
        act(() => { window.dispatchEvent(new PopStateEvent('popstate', {state})); });
      };
      traverse(previous, '/old');
      expect(document.activeElement).toBe(button);
      expect(scroll).toHaveBeenLastCalledWith(0, 310);
      expect(announcement()).toBe('');
      expect((draft as HTMLInputElement).value).toBe('draft');
      traverse(next, '/new');
      await tick(100);
      expect(document.activeElement?.hasAttribute('aria-busy')).toBe(true);
    }
    const target = ending === 'redirect' ? '/other' : '/new';
    const status = ending === 'notFound' ? 404 : ending === 'error' ? 500 : 200;
    const final = Response.json({...initial, url: target, route: target, page: 'app' + target + '/page.tsx',
      status, ...(status === 200 ? {} : {pageKind: ending})}, {status});
    if (ending === 'cookie change') act(() => { changed(); });
    if (ending === 'redirect') vi.mocked(fetch).mockResolvedValueOnce(final);
    await act(async () => response.resolve(ending === 'redirect'
      ? Response.json({kind: 'redirect', location: target, version: '1'})
      : ending === 'failure' ? new Response('', {status: 503}) : final));
    const failed = ending === 'failure';
    expect(screen.queryByText('Loading')).toBeNull();
    expect((screen.getByLabelText('layout') as HTMLInputElement).value).toBe(ending === 'cookie change' ? '' : 'layout');
    expect(screen.queryByLabelText('draft')).toBe(failed ? draft : null);
    if (failed) expect((draft as HTMLInputElement).value).toBe('draft');
    expect(document.activeElement).toBe(failed ? button : document.body);
    expect(scroll).toHaveBeenLastCalledWith(0, failed ? 310 : 0);
    expect(announcement()).toBe(failed ? '' : target);
  },
);

it.each(['push', 'replace'] as const)('settles a %s preview before displaying a form response document', async first => {
  const {router, showDocument} = await setup();
  const go = vi.spyOn(history, 'go').mockImplementation(() => {});
  const push = vi.spyOn(history, 'pushState');
  act(() => { void router[first]('/new', {source:'link'}); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  vi.mocked(fetch).mockResolvedValueOnce(new Response('<p>Sent</p>', {headers: {'Content-Type': 'text/html'}}));
  const destination = new URL('/sent', location.href);
  await act(() => router.submit(destination, {body: new FormData(), contentType: null}));
  expect(showDocument).toHaveBeenCalledWith('<p>Sent</p>', destination.href);
  expect(location.pathname).toBe('/sent');
  expect(push).toHaveBeenCalledOnce();
  expect(go).not.toHaveBeenCalled();
});

it('never intercepts over a page awaiting an account refresh or caches that base for Back', async () => {
  const {router, changed, initial} = await setup();
  const draft = screen.getByLabelText('draft');
  fireEvent.change(draft, {target: {value:'Alice'}});
  act(() => { changed(); });
  expect(screen.getByLabelText('draft')).toBe(draft);
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({
    ...initial, page:'app/new/page.tsx', url:'/new', route:'/new',
    intercepts:[{segment:'app', slot:'modal', page:'app/@modal/(.)new/page.tsx', params:{}}],
  }));
  await act(() => router.push('/new'));
  const entry = history.state;
  const intercepted = screen.queryByText('Intercepted');
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({...initial, page:'app/other/page.tsx', url:'/other', route:'/other'}));
  await act(() => router.push('/other'));
  history.replaceState(entry, '', '/new');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate', {state:entry})); });
  expect(screen.queryByLabelText('draft')).toBeNull();
  expect(intercepted).toBeNull();
  expect(screen.getByText('Done')).toBeTruthy();
});

it('keeps the provisional push when a guard refuses a two-entry traversal', async () => {
  const {router, held, answer} = await setup();
  const push = vi.spyOn(history, 'pushState');
  const go = vi.spyOn(history, 'go').mockImplementation(() => {});
  act(() => { void router.push('/new'); });
  await tick(100);
  const pending = history.state;
  const traverse = (url: string, state: unknown) => {
    history.replaceState(state, '', url);
    act(() => { window.dispatchEvent(new PopStateEvent('popstate', {state})); });
  };
  fireEvent.click(screen.getByText('Protect'));
  traverse('/held', {__netjesIndex:pending.__netjesIndex - 2});
  expect(go).toHaveBeenCalledWith(2);
  traverse('/new', pending);
  expect(held).toHaveBeenCalledOnce();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
  expect(push).toHaveBeenCalledOnce();
});

it('fetches a same-page history entry again during an uncovered account refresh', async () => {
  const {router, changed} = await setup();
  const previous = history.state;
  await act(() => router.push('/old#details'));
  act(() => { changed(); });
  history.replaceState(previous, '', '/old');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate', {state:previous})); });
  expect(fetch).toHaveBeenCalledTimes(2);
});

it('leaves the confirmation reachable when the reader edits after the click', async () => {
  function Editor() {
    const [text, setText] = useState('');
    const [leaving, setLeaving] = useState<NavigationAttempt | null>(null);
    useNavigationGuard({when: !!text, onAttempt: setLeaving});
    return <>
      <input aria-label="edit" value={text} onChange={event => setText(event.target.value)}/>
      {leaving && <button onClick={() => { leaving.stay(); setLeaving(null); }}>Stay</button>}
    </>;
  }
  const {router, response} = await setup(true, false, Editor);
  act(() => { void router.push('/new'); });
  await tick(99);
  const input = screen.getByLabelText('edit');
  input.focus();
  fireEvent.change(input, {target:{value:'unsaved'}});
  await tick(1);
  await act(async () => { void router.push('/other'); });
  fireEvent.click(screen.getByRole('button', {name:'Stay'}));
  expect(location.pathname).toBe('/old');
  expect(screen.queryByText('Loading')).toBeNull();
  expect(fetch).toHaveBeenCalledOnce();
  expect(window.dispatchEvent(new Event('beforeunload',{cancelable:true}))).toBe(false);
  await act(async () => response.resolve(new Response('',{status:503})));
  expect((screen.getByRole('textbox',{name:'edit'}) as HTMLInputElement).value).toBe('unsaved');
});

it.each(['enabled','no loading file','disabled'])('releases a guard hidden by the app’s Activity in Strict Mode (%s)', async mode => {
  history.replaceState(null, '', '/');
  const held = vi.fn();
  let router!: InternalRouter;
  function Editor() {
    useNavigationGuard({when:true, onAttempt: attempt => { held(); attempt.stay(); }});
    return <input/>;
  }
  function Page() {
    router = useInternalRouter();
    const [hidden, hide] = useState(false);
    return <><button onClick={() => hide(true)}>Hide</button>
      <Activity mode={hidden ? 'hidden' : 'visible'}><Editor/></Activity></>;
  }
  const loader = createModuleLoader({
    '/app/page.tsx': async () => ({default:Page}),
    '/app/new/page.tsx': async () => ({default: () => <p>Done</p>}),
    ...(mode === 'no loading file' ? {} : {'/app/new/loading.tsx': async () => ({default: () => <p>Loading</p>})}),
  });
  const initial = {kind:'page' as const,page:'app/page.tsx',url:'/',route:'/',segments:[],status:200,version:'1',props:{},shared:{},params:{}};
  const modules = await loader.loadRoute(initial);
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({...initial,page:'app/new/page.tsx',url:'/new',route:'/new'})));
  render(<StrictMode><RouterProvider initial={initial} initialModules={modules} loader={loader} instantLoading={mode !== 'disabled'} errorPage={null}/></StrictMode>);
  const allowed = () => window.dispatchEvent(new Event('beforeunload',{cancelable:true}));
  expect(allowed()).toBe(false);
  fireEvent.click(screen.getByText('Hide'));
  expect.soft(allowed()).toBe(true);
  await act(() => router.push('/new'));
  expect(held).not.toHaveBeenCalled();
  expect(screen.getByText('Done')).toBeTruthy();
});

it('disconnects effects but retains selection and local scroll while the editor is covered', async () => {
  const events: string[] = [];
  function Editor() {
    useEffect(() => { events.push('subscribe'); return () => { events.push('save'); }; }, []);
    useLayoutEffect(() => { events.push('measure'); return () => { events.push('disconnect'); }; }, []);
    return <Form action="/new"><textarea aria-label="edit" defaultValue="abcdef"/></Form>;
  }
  const {response} = await setup(true, false, Editor);
  const input = screen.getByLabelText('edit') as HTMLTextAreaElement;
  input.focus();
  input.setSelectionRange(1,4);
  input.scrollTop = 42;
  vi.spyOn(history,'go').mockImplementation(() => {});
  fireEvent.submit(input.form!);
  await tick(100);
  expect(events).toEqual(['measure','subscribe','disconnect','save']);
  expect(input.form!.style.display).toBe('none');
  expect(screen.queryByRole('textbox',{name:'edit'})).toBeNull();
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(events).toEqual(['measure','subscribe','disconnect','save','measure','subscribe']);
  expect(document.activeElement).toBe(input);
  expect([input.selectionStart,input.selectionEnd,input.scrollTop]).toEqual([1,4,42]);
});

it('leaves an open dialog on screen until the destination commits', async () => {
  const {router, answer} = await setup(true, false, () => <dialog open>Confirm</dialog>);
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(screen.getByRole('dialog')).toBeTruthy();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it('undoes a provisional push before refreshing the original entry', async () => {
  const {router, initial} = await setup(true, false, DraftWithButton);
  const button = screen.getByText('Continue');
  button.focus();
  vi.stubGlobal('scrollY', 345);
  const scroll = vi.spyOn(window, 'scrollTo').mockImplementation(() => {});
  const original = history.state;
  const go = vi.spyOn(history,'go').mockImplementation(() => {
    history.replaceState(original,'','/old');
    window.dispatchEvent(new PopStateEvent('popstate',{state:original}));
  });
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(location.pathname).toBe('/new');
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(initial));
  await act(() => router.refresh());
  expect(history.state.__netjesIndex).toBe(original.__netjesIndex);
  expect(go).toHaveBeenCalledWith(-1);
  expect(location.pathname).toBe('/old');
  expect.soft(document.activeElement).toBe(button);
  expect(scroll).toHaveBeenLastCalledWith(0,345);
  expect(screen.queryByText('Loading')).toBeNull();
});

it('waits for the browser to step back before writing a fast refresh into history', async () => {
  const {router, initial} = await setup();
  const original = history.state;
  vi.spyOn(history,'go').mockImplementation(() => {});
  act(() => { void router.push('/new'); });
  await tick(100);
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(initial));
  await act(() => router.refresh());
  expect(location.pathname).toBe('/new');
  history.replaceState(original,'','/old');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state:original})); });
  expect(history.state.__netjesIndex).toBe(original.__netjesIndex);
  expect(location.pathname).toBe('/old');
});

it('restores the field focused during the delay instead of the original click target', async () => {
  const {router, response} = await setup();
  vi.spyOn(history,'go').mockImplementation(() => {});
  screen.getByLabelText('layout').focus();
  act(() => { void router.push('/new'); });
  const draft = screen.getByLabelText('draft');
  draft.focus();
  await tick(100);
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(document.activeElement).toBe(draft);
});

it('does not pull focus away from a shared field edited while loading', async () => {
  const {router, response} = await setup();
  vi.spyOn(history,'go').mockImplementation(() => {});
  screen.getByLabelText('draft').focus();
  act(() => { void router.push('/new'); });
  await tick(100);
  const layout = screen.getByLabelText('layout');
  layout.focus();
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(document.activeElement).toBe(layout);
});

it('keeps the same direct layout children in server HTML and after navigation with loading enabled or disabled', async () => {
  const inspect = (root: ParentNode) => {
    const list = root.querySelector('ul')!;
    expect(Array.from(list.children, child => child.tagName)).toEqual(['LI','LI']);
    return Array.from(root.querySelectorAll('*'), element => element.tagName);
  };
  const loader = createModuleLoader({
    '/app/layout.tsx': async () => ({default: ({children}:{children:ReactNode}) => <ul>{children}</ul>}),
    '/app/page.tsx': async () => ({default: () => <><li>one</li><li>two</li></>}),
    '/app/new/loading.tsx': async () => ({default: () => <p>Loading</p>}),
    '/app/new/page.tsx': async () => ({default: () => <><li>three</li><li>four</li></>}),
  });
  const initial = {kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:[{id:'app', layout:'app/layout.tsx'}], status:200, version:'1', props:{}, shared:{}, params:{}};
  const initialModules = await loader.loadRoute(initial);
  const shapes = [];
  for (const enabled of [false,true]) {
    history.replaceState(null,'','/');
    const app = <RouterProvider initial={initial} initialModules={initialModules} loader={loader} instantLoading={enabled} errorPage={null}/>;
    const html = document.createElement('div');
    html.innerHTML = renderToString(app);
    const server = inspect(html);
    const {container, unmount} = render(app);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(Response.json({...initial, page:'app/new/page.tsx',url:'/new',route:'/new'})));
    history.replaceState(null,'','/new');
    await act(async () => { window.dispatchEvent(new PopStateEvent('popstate')); });
    expect(screen.getByText('three')).toBeTruthy();
    shapes.push([server, inspect(container)]);
    unmount();
  }
  expect(shapes[1]).toEqual(shapes[0]);
});

it('retains a single unload listener while a guarded navigation fails', async () => {
  const add = vi.spyOn(window, 'addEventListener');
  const remove = vi.spyOn(window, 'removeEventListener');
  const calls = vi.fn();
  function Editor() {
    const [value, setValue] = useState('');
    useNavigationGuard({when:!!value, onAttempt: attempt => { calls(value); attempt.proceed(); }});
    return <input aria-label="edit" value={value} onChange={event => setValue(event.target.value)}/>;
  }
  const {router, response, initial} = await setup(true, false, Editor);
  const input = screen.getByLabelText('edit');
  act(() => { void router.replace('/new', {source:'link'}); });
  fireEvent.change(input, {target:{value:'first'}});
  await tick(100);
  await act(async () => response.resolve(new Response('',{status:503})));
  fireEvent.change(input, {target:{value:'second'}});
  expect(add.mock.calls.filter(([name]) => name === 'beforeunload')).toHaveLength(1);
  expect(remove.mock.calls.filter(([name]) => name === 'beforeunload')).toHaveLength(0);
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({...initial, page:'app/other/page.tsx', url:'/other', route:'/other'}));
  await act(() => router.push('/other'));
  expect(calls).toHaveBeenCalledExactlyOnceWith('second');
  expect(remove.mock.calls.filter(([name]) => name === 'beforeunload')).toHaveLength(1);
});

const vitals = vi.hoisted(() => ({report: (_metric: {name:string}) => {}}));
vi.mock('web-vitals', () => ({
  onLCP: (report: typeof vitals.report) => { vitals.report = report; },
  onCLS: vi.fn(), onFCP: vi.fn(), onINP: vi.fn(), onTTFB: vi.fn(),
}));

it('delivers only unseen web vitals when the covered reporter reconnects', async () => {
  const seen: string[] = [];
  function Reporter() {
    useReportWebVitals(metric => seen.push(metric.name));
    return null;
  }
  const {router, response} = await setup(true, false, Reporter);
  vitals.report({name:'LCP'});
  act(() => { void router.replace('/new', {source:'link'}); });
  await tick(100);
  vitals.report({name:'CLS'});
  await act(async () => response.resolve(new Response('', {status:503})));
  expect(seen).toEqual(['LCP','CLS']);
});

it('does not repeat a script load callback when the covered page reconnects', async () => {
  const loaded = vi.fn();
  const {router, response} = await setup(true, false, () => <Script id="covered-script" onLoad={loaded}>{''}</Script>);
  expect(loaded).toHaveBeenCalledOnce();
  act(() => { void router.replace('/new', {source:'link'}); });
  await tick(100);
  await act(async () => response.resolve(new Response('', {status:503})));
  expect(loaded).toHaveBeenCalledOnce();
});

it('keeps action and history state and reuses a fresh query after revealing the page', async () => {
  const client = new QueryClient();
  const query = vi.fn(async () => 'item');
  const save = serverAction<FormData, string>('draft.save');
  function Editor() {
    const [state, submit] = useAction(save);
    const [note, setNote] = useHistoryState('note', '');
    useQuery({queryKey:['draft'], queryFn:query, staleTime:Infinity});
    return <form aria-label="save" action={submit}>
      <button type="button" onClick={() => setNote('remembered')}>write</button>
      <output>{state?.ok && state.result} {note}</output>
    </form>;
  }
  const {router, response} = await setup(true, false, () => <QueryClientProvider client={client}><Editor/></QueryClientProvider>);
  fireEvent.click(screen.getByText('write'));
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({kind:'action',ok:true,status:200,result:'saved',revalidate:false}));
  await act(async () => { fireEvent.submit(screen.getByRole('form')); });
  expect(screen.getByText('saved remembered')).toBeTruthy();
  act(() => { void router.replace('/new', {source:'link'}); });
  await tick(100);
  await act(async () => response.resolve(new Response('', {status:503})));
  expect(screen.getByText('saved remembered')).toBeTruthy();
  expect(query).toHaveBeenCalledOnce();
  expect(fetch).toHaveBeenCalledTimes(2);
  client.clear();
});

it('skips the preview if a shared layout starts holding during the delay', async () => {
  const {router, answer} = await setup();
  act(() => { void router.push('/new'); });
  fireEvent.click(screen.getByText('Protect'));
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(screen.getByRole('textbox',{name:'draft'})).toBeTruthy();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it('leaves a native popover visible when it opens during the delay', async () => {
  const {router, answer} = await setup();
  act(() => { void router.push('/new'); });
  const popover = document.createElement('div');
  // Simulate the top layer in a DOM without the Popover API.
  vi.stubGlobal('CSS', {...globalThis.CSS, supports: () => true});
  const select = document.querySelector.bind(document);
  vi.spyOn(document, 'querySelector').mockImplementation(selector =>
    selector === ':popover-open' ? popover : select(selector));
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it('leaves a pending form action visible if it starts during the delay', async () => {
  const save = serverAction<FormData, string>('draft.save');
  function Editor() {
    const [, submit, pending] = useAction(save);
    return <form aria-label="edit" action={submit}>{pending && <p>Saving</p>}</form>;
  }
  const {router, answer} = await setup(true, false, Editor);
  act(() => { void router.push('/new'); });
  let finish!: (value:Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  await act(async () => { fireEvent.submit(screen.getByRole('form')); });
  await tick(100);
  expect.soft(screen.queryByText('Loading')).toBeNull();
  expect.soft(screen.getByText('Saving').style.display).toBe('');
  await act(async () => finish(Response.json({kind:'action',ok:true,status:200,result:'saved',revalidate:false})));
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it('keeps a focused file input visible when the reader starts choosing a file', async () => {
  const {router, answer} = await setup(true, false, () => <input type="file" aria-label="attachment"/>);
  act(() => { void router.push('/new'); });
  const input = screen.getByLabelText('attachment');
  input.focus();
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(document.activeElement).toBe(input);
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it.each(['dialog', 'edit'])('leaves no gap for %s between the protection check and preview commit', async interaction => {
  function Editor() {
    const [dirty, setDirty] = useState(false);
    useNavigationGuard({when:dirty, onAttempt:attempt => attempt.stay()});
    return <><input aria-label="edit" onChange={() => setDirty(true)}/><dialog>Confirm</dialog></>;
  }
  const {router, answer} = await setup(true, false, Editor);
  act(() => { void router.push('/new'); });
  await act(async () => {
    // Hold React's normal batch open after the timer and module promise finish.
    await vi.advanceTimersByTimeAsync(100);
    expect(location.pathname).toBe('/new');
    const field = screen.queryByRole('textbox', {name:'edit'});
    if (field) {
      if (interaction === 'dialog') document.querySelector('dialog')!.open = true;
      else fireEvent.change(field, {target:{value:'unsaved'}});
    }
  });
  const dialog = document.querySelector('dialog')!;
  const field = screen.getByLabelText('edit') as HTMLInputElement;
  if (dialog.open) expect(screen.getByRole('dialog')).toBe(dialog);
  if (field.value) expect(window.dispatchEvent(new Event('beforeunload',{cancelable:true}))).toBe(false);
  expect(screen.getByText('Loading')).toBeTruthy();
  await act(async () => answer());
});

async function pendingForm() {
  const save = serverAction<FormData, string>('draft.save');
  function Editor() {
    const [, submit, pending] = useAction(save);
    return <form aria-label="edit" action={submit}>{pending && <p>Saving</p>}</form>;
  }
  const app = await setup(true, false, Editor);
  let finish!: (value: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  await act(async () => { fireEvent.submit(screen.getByRole('form')); });
  expect(screen.getByText('Saving')).toBeTruthy();
  const settle = (result = {}, headers = {}) => act(async () => finish(Response.json({
    kind:'action', ok:true, status:200, result:'saved', revalidate:false, ...result,
  }, {headers})));
  return {...app, settle};
}

it.each(['fragment','Back over a fragment'])('protects the pending form after %s', async mode => {
  const {router, settle, answer} = await pendingForm();
  const original = history.state;
  await act(() => router.push('/old#section'));
  if (mode !== 'fragment') {
    history.replaceState(original,'','/old');
    act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state:original})); });
  }
  act(() => { void router.push('/new'); });
  await tick(100);
  expect.soft(screen.queryByText('Loading')).toBeNull();
  expect.soft(screen.queryByRole('form')).toBeTruthy();
  await settle();
  await act(async () => answer());
  expect(screen.getByText('Done')).toBeTruthy();
});

it.each(['redirect','revalidate','external'])('handles %s from an action after a fragment link', async mode => {
  const {router, settle, hard, initial} = await pendingForm();
  await act(() => router.push('/old#section'));
  const other = {...initial,page:'app/other/page.tsx', url:'/other',route:'/other'};
  vi.mocked(fetch).mockResolvedValueOnce(Response.json(mode === 'redirect' ? other : initial));
  if (mode === 'external') {
    await settle({redirect:'https://example.org/login'}, {'X-Netjes-Cookies':'changed'});
    expect(hard).toHaveBeenCalledWith('https://example.org/login');
    expect(fetch).toHaveBeenCalledOnce();
  } else {
    await settle(mode === 'redirect' ? {redirect:'/other'} : {revalidate:true});
    expect(fetch).toHaveBeenCalledTimes(2);
    expect(location.pathname).toBe(mode === 'redirect' ? '/other' : '/old');
  }
});

it('does not carry a pending form or its redirect into a later visit to the same URL', async () => {
  const {router, initial, response} = await setup();
  const original = history.state;
  let finish!: (value:Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
  const save = serverAction<FormData, string>('draft.save');
  const pending = save(new FormData());
  vi.mocked(fetch).mockResolvedValueOnce(Response.json({...initial, page:'app/other/page.tsx', url:'/other', route:'/other'}));
  await act(() => router.push('/other'));
  expect(screen.getByText('Other')).toBeTruthy();
  history.replaceState(original,'','/old');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state:original})); });
  expect(screen.getByLabelText('draft')).toBeTruthy();
  act(() => { void router.replace('/new', {source:'link'}); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  await act(async () => response.resolve(new Response('',{status:503})));
  vi.mocked(fetch).mockResolvedValueOnce(new Response('',{status:503}));
  await act(async () => {
    finish(Response.json({kind:'action',ok:true,status:200,redirect:'/other',revalidate:false}));
    await pending;
  });
  expect(fetch).toHaveBeenCalledTimes(3);
  expect(location.pathname).toBe('/old');
});

it.each(['field', 'button'])('keeps the shared editor live during a save replacement with focus on a %s', async focus => {
  vi.useFakeTimers();
  history.replaceState(null, '', '/posts/new');
  const save = serverAction<FormData, string>('posts.save');
  function Editor({ children }: { children: ReactNode }) {
    const router = useInternalRouter();
    const [state, submit] = useAction(save);
    useEffect(() => {
      if (state?.ok) void router.replace('/posts/' + state.result, { scroll: false });
    }, [state, router]);
    return <><Form action={submit}><input aria-label="title"/><textarea aria-label="body"/><button>Save</button></Form>{children}</>;
  }
  const loader = createModuleLoader({
    '/app/posts/layout.tsx': async () => ({default: Editor}),
    '/app/posts/new/page.tsx': async () => ({default: () => <p>New</p>}),
    '/app/posts/[id]/page.tsx': async () => ({default: () => <p>Saved</p>}),
    '/app/posts/[id]/loading.tsx': async () => ({default: () => <p>Saving</p>}),
  });
  const initial = { kind:'page' as const, page:'app/posts/new/page.tsx', url:'/posts/new', route:'/posts/new',
    segments:[{id:'app/posts',layout:'app/posts/layout.tsx'}], status:200, version:'1', props:{}, shared:{}, params:{},
    antiforgery:{formFieldName:'test',headerName:'X-Test',requestToken:'test'} };
  let release!: (response: Response) => void;
  const held = new Promise<Response>(resolve => { release = resolve; });
  const requests = vi.fn().mockResolvedValueOnce(Response.json({kind:'action',ok:true,status:200,result:'1',revalidate:false})).mockReturnValue(held);
  vi.stubGlobal('fetch', requests);
  render(<RouterProvider loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
  const body = screen.getByLabelText('body') as HTMLTextAreaElement;
  const button = screen.getByText('Save');
  fireEvent.change(screen.getByLabelText('title'), {target:{value:'Post'}});
  await act(async () => { fireEvent.click(button); });
  fireEvent.change(body, {target:{value:'Text before '}});
  const active = focus === 'field' ? body : button;
  active.focus();
  await tick(100);
  expect(screen.queryByText('Saving')).toBeNull();
  expect(requests.mock.calls[1]?.[1].headers['X-Netjes-Parts']).toBeUndefined();
  expect(document.activeElement).toBe(active);
  fireEvent.change(body, {target:{value:body.value + 'and after'}});
  await act(async () => release(Response.json({...initial, page:'app/posts/[id]/page.tsx', url:'/posts/1', route:'/posts/[id]', params:{id:'1'},
    segments:[...initial.segments, {id:'app/posts/[id]', loading:'app/posts/[id]/loading.tsx'}]})));
  expect(screen.getByText('Saved')).toBeTruthy();
  expect(screen.getByLabelText('body')).toBe(body);
  expect(body.value).toBe('Text before and after');
  expect(document.activeElement).toBe(active);
  expect(requests.mock.calls.map(([url, init]) => [init.method, new URL(url, location.href).pathname])).toEqual([
    ['POST', '/_netjes/actions/posts.save'], ['GET', '/posts/1'],
  ]);
});

it('previews a clicked replace link', async () => {
  await setup(true, false, () => <Link replace href="/new">Next</Link>);
  fireEvent.click(screen.getByText('Next'));
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
});

it.each(['input','textarea','select','editable'])('keeps a focused %s visible during the delay', async kind => {
  const {router} = await setup(true, false, () => kind === 'editable'
    ? <div contentEditable tabIndex={0} aria-label="edit"/> : kind === 'select'
    ? <select aria-label="edit"/> : kind === 'textarea' ? <textarea aria-label="edit"/> : <input aria-label="edit"/>);
  act(() => { void router.push('/new'); });
  const field = screen.getByLabelText('edit');
  field.focus();
  await tick(100);
  expect(screen.queryByText('Loading')).toBeNull();
  expect(document.activeElement).toBe(field);
});

it.each([true,false])('previews only the focused field’s own submission (same form %s)', async same => {
  await setup(true, false, () => <><Form action="/new" replace aria-label="search"><input aria-label="query"/></Form><input aria-label="other"/></>);
  screen.getByLabelText(same ? 'query' : 'other').focus();
  fireEvent.submit(screen.getByLabelText('search'));
  await tick(100);
  expect(!!screen.queryByText('Loading')).toBe(same);
});

it('keeps a focused portal visible', async () => {
  const {router} = await setup(true,false,() => createPortal(<input aria-label="floating"/>,document.body));
  act(() => { void router.push('/new'); });
  const input = screen.getByLabelText('floating');
  input.focus();
  await tick(100);
  expect(input.style.display).toBe('');
});

it.each(['post','get'] as const)('targets the shared form at the committed page for %s', async method => {
  const {router} = await setup(true,false,undefined,() => <Form method={method} aria-label="shared"/>);
  act(() => { void router.push('/new'); });
  await tick(100);
  fireEvent.submit(screen.getByLabelText('shared'));
  expect(vi.mocked(fetch).mock.calls[1]?.[0]).toBe(location.origin + '/old');
});

it.each(['push','prefetch','link'] as const)('resolves a relative %s from the shared layout', async how => {
  const {router} = await setup(true,false,undefined,() => <Link href="?q=1">Search</Link>);
  act(() => { void router.push('/new'); });
  await tick(100);
  act(() => { if (how === 'link') fireEvent.click(screen.getByText('Search')); else void router[how]('?q=1'); });
  expect(vi.mocked(fetch).mock.calls[1]?.[0]).toBe(location.origin + '/old?q=1');
});

it('stops reporting pending when a fragment supersedes a held page import', async () => {
  function Status() { return <span>{useLinkStatus().pending ? 'pending' : 'ready'}</span>; }
  const {router,answer} = await setup(true,false,undefined,() => <Link href="/new"><Status/></Link>,new Promise(() => {}));
  fireEvent.click(screen.getByText('ready'));
  await act(async () => answer());
  await tick(100);
  expect(screen.getByText('pending')).toBeTruthy();
  await act(() => router.push('/old#here'));
  expect(screen.getByText('ready')).toBeTruthy();
});

it('freezes outgoing scroll while the preview owns the viewport', async () => {
  const {router,answer} = await setup();
  const old = history.state;
  vi.stubGlobal('scrollY',310);
  const scroll = vi.spyOn(window,'scrollTo').mockImplementation(() => {});
  act(() => { void router.push('/new'); });
  await tick(100);
  vi.stubGlobal('scrollY',0);
  window.dispatchEvent(new Event('scroll'));
  await tick(32);
  await act(async () => answer());
  history.replaceState(old,'','/old');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state:old})); });
  expect(scroll).toHaveBeenLastCalledWith(0,310);
});

it.each([true,false])('rolls back a preview for an attachment (redirect %s)', async redirect => {
  const {router,response,hard} = await setup();
  const old = history.state;
  vi.spyOn(history,'go').mockImplementation(() => {
    history.replaceState(old,'','/old');
    window.dispatchEvent(new PopStateEvent('popstate',{state:old}));
  });
  act(() => { void router.push('/new'); });
  await tick(100);
  const file = new Response('file',{headers:{'Content-Disposition':'attachment; filename="a.txt"'}});
  if (redirect) vi.mocked(fetch).mockResolvedValueOnce(file);
  await act(async () => response.resolve(redirect ? Response.json({kind:'redirect',location:'/file',version:'1'}) : file));
  expect(hard).toHaveBeenCalledWith(location.origin + (redirect ? '/file' : '/new'));
  expect(location.pathname).toBe('/old');
  expect(history.state).toEqual(old);
});

it('keeps focus on a shared button when the preview appears', async () => {
  const {router} = await setup();
  const button = screen.getByText('Protect');
  button.focus();
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(document.activeElement).toBe(button);
});

it('keeps the native destination of a relative link in the shared layout', async () => {
  const {router} = await setup(true,false,undefined,() => <Link href="#here">Here</Link>);
  act(() => { void router.push('/new'); });
  await tick(100);
  expect((screen.getByText('Here') as HTMLAnchorElement).href).toBe(location.origin + '/old#here');
});

it('tells the guard the committed address for a query change', async () => {
  const asked = vi.fn();
  function Guard() {
    const [active,set] = useState(false);
    useNavigationGuard({when:active,onAttempt:a => { asked(a.to); a.stay(); }});
    return <button onClick={() => set(true)}>Guard</button>;
  }
  const {router} = await setup(true,false,undefined,Guard);
  act(() => { void router.push('/new'); });
  await tick(100);
  fireEvent.click(screen.getByText('Guard'));
  await act(() => router.push('?a'));
  expect(asked).toHaveBeenCalledWith('/old?a');
});

it('keeps the committed page offline during a preview', async () => {
  await visiblePreview();
  const postMessage = vi.fn();
  vi.stubGlobal('navigator',{serviceWorker:{getRegistration:async (scope:string) => ({scope,active:{postMessage}})}});
  vi.stubGlobal('MessageChannel',class {
    port1 = {close() {}, onmessage: (_:unknown) => {}};
    port2 = {};
  });
  postMessage.mockImplementation(() => { throw new Error('stop'); });
  await expect(keepOffline('?a')).rejects.toThrow('stop');
  expect(postMessage.mock.calls[0]?.[0].urls).toEqual(['/old?a']);
});

it('targets a native POST at the shared form’s own page during a preview', async () => {
  const {router} = await setup(true,false,undefined,() => <Form method="post" reloadDocument aria-label="native"/>);
  act(() => { void router.push('/new'); });
  await tick(100);
  expect((screen.getByLabelText('native') as HTMLFormElement).action).toBe(location.origin + '/old');
});

it('captures scroll before hiding a long page can shrink the viewport', async () => {
  function LongPage() {
    useLayoutEffect(() => () => { vi.stubGlobal('scrollY',0); }, []);
    return <p>Long</p>;
  }
  const {router,response} = await setup(true,false,LongPage);
  vi.stubGlobal('scrollY',1500);
  const scroll = vi.spyOn(window,'scrollTo').mockImplementation(() => {});
  act(() => { void router.replace('/new',{source:'link'}); });
  await tick(100);
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(scroll).toHaveBeenLastCalledWith(0,1500);
});

it('ignores a loading module resolved after a different visit took over', async () => {
  const {router,loading} = await setup();
  let resolve!: (value:Awaited<ReturnType<typeof loading>>) => void;
  loading.mockReturnValueOnce(new Promise(done => { resolve = done; }));
  act(() => { void router.push('/new'); });
  await tick(100);
  act(() => { void router.push('/other'); });
  await act(async () => resolve({default: () => <p>Late preview</p>}));
  expect(screen.queryByText('Late preview')).toBeNull();
  expect(location.pathname).toBe('/old');
});

it.each(['application/x-ndjson','application/json'])('handles unreadable %s according to whether the draft was covered', async type => {
  const {router,response,hard} = await setup();
  vi.spyOn(history,'go').mockImplementation(() => {});
  const draft = screen.getByLabelText('draft');
  fireEvent.change(draft,{target:{value:'work'}});
  act(() => { void router.push('/new'); });
  await tick(100);
  await act(async () => response.resolve(new Response('{"kind":',{headers:{'Content-Type':type}})));
  expect(hard).not.toHaveBeenCalled();
  expect(screen.getByText('Failed').getAttribute('data-status')).toBe('null');
  expect(screen.getByLabelText('draft')).toBe(draft);
});

it.each(['reload','back_forward'])('preserves unknown Forward history after %s without Navigation API', async type => {
  vi.stubGlobal('navigation', undefined);
  const {router,response} = await setup(true,false,undefined,undefined,undefined,type);
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(location.pathname).toBe('/old');
  await act(async () => response.resolve(new Response('',{status:503})));
  expect(location.pathname).toBe('/old');
});

it.each(['back_forward','reload','longer','full','replaced','navigate'])('checks the whole tab before pushing early (%s)', async kind => {
  vi.stubGlobal('navigation', {activation:{navigationType:'push'},canGoForward:false});
  const length = vi.spyOn(history,'length','get').mockReturnValue(kind === 'full' ? 50 : 2);
  const {router,response} = await setup(true,false,undefined,undefined,undefined,['back_forward','reload'].includes(kind) ? kind : 'navigate');
  if (kind === 'longer') length.mockReturnValue(3);
  if (kind === 'replaced') history.replaceState({}, '');
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(location.pathname).toBe(kind === 'navigate' ? '/new' : '/old');
  await act(async () => response.resolve(new Response('',{status:503})));
});

it.each([1, 2])('accounts for a native fragment and %i added history entries', async added => {
  const navigation = {activation:{navigationType:'push'},canGoForward:false, currentEntry:{index:0}};
  vi.stubGlobal('navigation', navigation);
  const length = vi.spyOn(history,'length','get').mockReturnValue(2);
  const {router,response} = await setup(true,false,undefined,undefined,undefined,'navigate');
  navigation.currentEntry.index++;
  length.mockReturnValue(2 + added);
  history.replaceState(null,'','/old#edit');
  await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state:null})); });
  act(() => { void router.push('/new'); });
  await tick(100);
  expect(screen.getByText('Loading')).toBeTruthy();
  expect(location.pathname).toBe(added === 1 ? '/new' : '/old');
  vi.spyOn(history,'go').mockImplementation(() => {});
  await act(async () => response.resolve(new Response('',{status:503})));
});

it("links from a page that loads to the destination's prefixes, the second one too", async () => {
  vi.useFakeTimers();
  history.replaceState(null, '', '/acme');
  let router!: InternalRouter;
  const desk = mounted('desk');
  const loader = createModuleLoader({
    '/app/[tenant]/page.tsx': async () => ({default:() => { router = useInternalRouter(); return <p>Home</p>; }}),
    '/desk/app/loading.tsx': async () => ({default:() => <p>{[desk.useHref('/'), desk.useHref('/people'), desk.usePathname()].join(' ')}</p>}),
    '/desk/app/people/page.tsx': async () => ({default:() => <p>People</p>}),
  }, {mountFolders:{desk:'[tenant]/desk'}, placementFolders:{desk:'[tenant]/office'}});
  const initial = {kind:'page' as const, page:'app/[tenant]/page.tsx', url:'/acme', route:'/[tenant]', segments:[],
    mounts:{desk:'/acme/desk'}, placements:{desk:{url:'/acme/office',paths:['/people'],except:[]}},
    status:200,version:'1',props:{},shared:{},params:{tenant:'acme'}};
  render(<RouterProvider loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
  vi.stubGlobal('fetch',vi.fn(() => new Promise<Response>(() => {})));
  act(() => { void router.push('/other/office/people'); });
  await tick(100);
  expect(screen.getByText('/other/desk /other/office/people /people')).toBeTruthy();
});

it('keeps the group shell from the app to a package, between packages and back', async () => {
  vi.useFakeTimers();
  history.replaceState(null, '', '/admin');
  let router!: InternalRouter;
  const group = 'app/admin/(console)';
  function Shell({children}: {children: ReactNode}) {
    router = useInternalRouter();
    const [count, set] = useState(0);
    return <aside><button onClick={() => set(count + 1)}>{count}</button>{children}</aside>;
  }
  const shop = mounted('shop');
  const reports = mounted('reports');
  const loader = createModuleLoader({
    [`/${group}/layout.tsx`]: async () => ({default:Shell}),
    [`/${group}/page.tsx`]: async () => ({default:() => <p>Admin</p>}),
    '/shop/app/loading.tsx': async () => ({default:() => <p>{shop.useHref('/orders')}</p>}),
    '/reports/app/loading.tsx': async () => ({default:() => <p>{reports.useHref('/orders')}</p>}),
    '/shop/app/page.tsx': async () => ({default:() => <p>Shop</p>}),
    '/reports/app/page.tsx': async () => ({default:() => <p>Reports</p>}),
  }, {mountFolders:{shop:'admin/(console)/shop',reports:'admin/(console)/reports'}});
  const initial = {kind:'page' as const, page:group+'/page.tsx', url:'/admin', route:'/admin',
    segments:[{id:group,layout:group+'/layout.tsx',depth:1}], mounts:{shop:'/admin/shop',reports:'/admin/reports'},
    status:200,version:'1',props:{},shared:{},params:{}};
  render(<RouterProvider loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
  const shell = screen.getByRole('complementary');
  fireEvent.click(screen.getByRole('button'));
  shell.scrollTop = 90;
  function check() {
    expect(screen.getByRole('complementary')).toBe(shell);
    expect(screen.getByRole('button').textContent).toBe('1');
    expect(shell.scrollTop).toBe(90);
  }
  const previous = [];
  for (const name of ['shop','reports']) {
    previous.push({state:history.state,url:location.href});
    const url = '/admin/'+name;
    let finish!: (response:Response) => void;
    vi.stubGlobal('fetch',vi.fn(() => new Promise<Response>(resolve => { finish = resolve; })));
    act(() => { void router.push(url); });
    await tick(100);
    check();
    expect(screen.getByText(url+'/orders')).toBeTruthy();
    await act(async () => finish(Response.json({...initial,url,route:url,page:name+'/app/page.tsx',
      segments:[...initial.segments,{id:group+'/'+name,loading:name+'/app/loading.tsx'}]})));
    check();
  }
  for (const {state,url} of previous.reverse()) {
    history.replaceState(state,'',url);
    await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
    check();
    expect(screen.getByText(location.pathname === '/admin' ? 'Admin' : 'Shop')).toBeTruthy();
  }
});
