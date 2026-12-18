import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { createModuleLoader } from '../src/modules.ts';
import { RouterProvider, useRouter, type Router } from '../src/router.tsx';

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function setup(instantLoading = true) {
  vi.useFakeTimers();
  history.replaceState(null, '', '/old');
  let router!: Router;
  const loader = createModuleLoader({
    '/app/layout.tsx': async () => ({ default: ({children}: {children: ReactNode}) => {
      router = useRouter();
      return <main><input aria-label="layout"/>{children}</main>;
    }}),
    '/app/old/page.tsx': async () => ({ default: () => <input aria-label="draft"/> }),
    '/app/new/loading.tsx': async () => ({ default: () => <p>Loading</p> }),
    '/app/new/page.tsx': async () => ({ default: () => <p>Done</p> }),
  });
  const initial = { kind:'page' as const, page:'app/old/page.tsx', url:'/old', route:'/old', segments:[{id:'app', layout:'app/layout.tsx'}], status:200, version:'1', props:{}, shared:{}, params:{} };
  let resolve!: (value: Response) => void;
  const promise = new Promise<Response>(done => { resolve = done; });
  const response = {promise, resolve};
  vi.stubGlobal('fetch', vi.fn(() => response.promise));
  render(<RouterProvider instantLoading={instantLoading} loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
  const answer = () => response.resolve(Response.json({...initial, page:'app/new/page.tsx', url:'/new', route:'/new'}));
  return { router, response, answer };
}

async function tick(ms: number) {
  await act(() => vi.advanceTimersByTimeAsync(ms));
}

it('keeps the draft and layout through a failed slow navigation', async () => {
  const {router,response} = await setup();
  const draft = screen.getByLabelText('draft');
  const layout = screen.getByLabelText('layout');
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
