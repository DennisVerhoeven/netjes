import { act, fireEvent, render, screen } from '@testing-library/react';
import { useEffect, useState, type ReactNode } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { serverAction } from '../src/actions.tsx';
import { useLocale, useAlternateLocales } from '../src/locale.ts';
import { parseLayout } from '../src/payload.ts';
import { createModuleLoader } from '../src/modules.ts';
import { RouterProvider, useNavigationGuard, useRouter, usePagePayload, useHistoryState, useSearchParams, useSharedProps, useParams, usePathname, type Router } from '../src/router.tsx';

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function setup(mode: 'direct' | 'prefetch' | 'whole' | 'replace' | 'template' = 'direct', account = false) {
  vi.useFakeTimers();
  vi.stubGlobal('navigation', {activation:{navigationType:'push'},canGoForward:false});
  // A fresh document, even when the previous test left entries in jsdom.
  vi.spyOn(performance, 'getEntriesByType').mockReturnValue([{ type: 'navigate' } as PerformanceNavigationTiming]);
  history.replaceState(null, '', '/');
  let router!: Router;
  let notify!: () => void;
  vi.stubGlobal('BroadcastChannel', class {
    onmessage?: (message: MessageEvent) => void;
    constructor() { notify = () => this.onmessage?.(new MessageEvent('message', {data:'cookies-changed'})); }
    close() {}
  });
  function Account() {
    const shared = useSharedProps() as {name:string} | null;
    return <span>{shared?.name ?? 'anonymous'}</span>;
  }
  function Waiting() {
    const [active, setActive] = useState(false);
    useNavigationGuard({when:active, onAttempt:attempt => attempt.stay()});
    return <><p>Waiting</p><input type="search" aria-label="filter"/>{account && <Account/>}<button onClick={() => setActive(true)}>Protect</button></>;
  }
  function Layout({children}: {children:ReactNode}) {
    useEffect(() => {
      if (mode === 'replace') void serverAction('layout.open')(new FormData());
    }, []);
    const [value,set] = useHistoryState('filter','');
    const local = useRouter();
    return <section><input/><button onClick={() => set('saved')}>{value || 'write'}</button><button onClick={() => local.prefetch('?filter')}>prefetch</button>{children}</section>;
  }
  const loader = createModuleLoader({
    '/app/template.tsx': async () => ({default: ({children}:{children:ReactNode}) => <main>{children}</main>}),
    '/app/error.tsx': async () => ({default: () => <main>Error <Account/></main>}),
    '/app/fresh/page.tsx': async () => ({default: ({name}:{name:string}) => <p>{name}</p>}),
    '/app/page.tsx': async () => ({default: () => { router = useRouter(); return <p>Home</p>; }}),
    '/app/new/sub/layout.tsx': async () => ({default: ({children}: {children:ReactNode}) => <article>{children}</article>}),
    '/app/new/sub/loading.tsx': async () => ({default: () => <p>Inner waiting</p>}),
    '/app/new/layout.tsx': async () => ({default: Layout}),
    '/app/new/loading.tsx': async () => ({default: Waiting}),
    '/app/new/page.tsx': async () => ({default: () => <p>Done</p>}),
  });
  const initial = { kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:mode === 'template' ? [{id:'app',template:'app/template.tsx'}] : [], status:200, version:'1', props:{}, shared:account ? {name:"Alice"} : {}, params:{} };
  const page = {...initial,page:'app/new/page.tsx',url:'/new',route:'/new',segments:[...initial.segments,{id:'app/new', layout:'app/new/layout.tsx',loading:'app/new/loading.tsx',props:{}}]};
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({start(controller){stream=controller;}});
  const fetcher = vi.fn().mockResolvedValueOnce(new Response(body,{headers:{'Content-Type':'application/x-ndjson'}})).mockResolvedValue(Response.json(page));
  vi.stubGlobal('fetch',fetcher);
  vi.spyOn(history,'go').mockImplementation(() => {});
  const hard = vi.fn();
  render(<RouterProvider hardNavigate={hard} loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={account ? {page:'app/error.tsx',segments:[]} : null}/>);
  const state = history.state;
  const send = async (value:unknown) => act(async () => stream.enqueue(new TextEncoder().encode(JSON.stringify(value)+'\n')));
  if (mode === 'prefetch' || mode === 'replace') {
    router.prefetch('/new');
    await send({...page,kind:'layout'});
    expect(screen.queryByRole('textbox')).toBeNull();
  }
  if (mode === 'replace') {
    fetcher.mockImplementation(() => new Promise<Response>(() => {}));
    act(() => { void router.replace('/new'); });
    await act(() => vi.advanceTimersByTimeAsync(100));
    return {page,send,stream,fetcher,state,notify,router,hard};
  }
  act(() => { void router.push('/new'); });
  await act(() => vi.advanceTimersByTimeAsync(100));
  expect(fetcher.mock.calls[0]?.[1].headers['X-Netjes-Parts']).toBe('1');
  expect(screen.getByText('Waiting')).toBeTruthy();
  if (mode === 'direct') await send({...page,kind:'layout'});
  return {page,send,stream,fetcher,state,notify,router,hard};
}

it('keeps the early layout mounted when the page arrives', async () => {
  const {send,page} = await setup();
  const field = screen.getByRole('textbox');
  fireEvent.change(field,{target:{value:'draft'}});
  await send(page);
  expect(screen.getByText('Done')).toBeTruthy();
  expect(screen.getByRole('textbox')).toBe(field);
});

it.each(['duplicate','broken','whole'])('handles a %s stream',async kind => {
  const {stream,send,page,fetcher} = await setup();
  if (kind === 'broken') await act(async () => stream.close());
  else await send(kind === 'whole' ? {kind} : {...page,kind:'layout'});
  if (kind === 'whole') {
    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(fetcher.mock.calls[1]?.[1].headers['X-Netjes-Parts']).toBeUndefined();
    expect(screen.getByText('Done')).toBeTruthy();
  } else {
    expect(history.go).toHaveBeenCalledWith(-1);
    expect(screen.getByText('Home').style.display).toBe('');
  }
});

it('Back removes an early layout before a late page', async () => {
  const {page,send,state} = await setup();
  history.replaceState(state, '', '/');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
  await send(page);
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(screen.getByText('Home').style.display).toBe('');
});

it.each(['redirect','missing'])('lets the server finish with %s', async kind => {
  const {page,send,fetcher} = await setup();
  if (kind === 'redirect') {
    await send({kind,location:'/other',version:'1'});
    expect(fetcher.mock.calls[1]?.[0]).toContain('/other');
  } else {
    await send({...page,status:404,pageKind:'notFound'});
  }
  expect(screen.getByText('Done')).toBeTruthy();
});

it('drops early layouts on cookie change before the fresh answer arrives', async () => {
  const {notify,fetcher,page,send} = await setup();
  expect(screen.getByRole('textbox')).toBeTruthy();
  let resolve!: (response:Response) => void;
  fetcher.mockImplementationOnce(() => new Promise<Response>(done => { resolve = done; }));
  act(() => notify());
  expect(fetcher).toHaveBeenCalledTimes(2);
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(screen.getByText('Waiting')).toBeTruthy();
  await send(page);
  expect(screen.queryByText('Done')).toBeNull();
  await act(async () => resolve(Response.json(page)));
  expect(screen.getByText('Done')).toBeTruthy();
});

it('nests each layout with its own loading component before showing the page', async () => {
  const {send,page} = await setup();
  const first = screen.getByRole('textbox');
  const segments = [...page.segments, {id:'app/new/sub',layout:'app/new/sub/layout.tsx',loading:'app/new/sub/loading.tsx'}];
  await send({...page,segments,kind:'layout'});
  expect(screen.getByText('Inner waiting').closest('article')).toBeTruthy();
  expect(screen.queryByText('Done')).toBeNull();
  expect(screen.getByRole('textbox')).toBe(first);
  await send({...page,segments});
  expect(screen.getByText('Done').closest('article')).toBeTruthy();
  expect(screen.getByRole('textbox')).toBe(first);
});

it('rejects a branch change between layout lines', async () => {
  const {send,page} = await setup();
  await send({...page,kind:'layout',segments:[{id:'wrong'}, ...page.segments]});
  expect(history.go).toHaveBeenCalledWith(-1);
  expect(screen.getByText('Home').style.display).toBe('');
});

it('accepts an old server sending the page as the first NDJSON line', async () => {
  const {send,page,fetcher} = await setup('whole');
  await send(page);
  expect(screen.getByText('Done')).toBeTruthy();
  expect(fetcher).toHaveBeenCalledOnce();
});

it('reveals a prefetched layout only after the click and delay', async () => {
  const {send,page,fetcher} = await setup('prefetch');
  const field = screen.getByRole('textbox');
  await send(page);
  expect(screen.getByRole('textbox')).toBe(field);
  expect(fetcher).toHaveBeenCalledOnce();
});

it('rolls back a stream that errors after the first layout', async () => {
  const {stream} = await setup();
  await act(async () => stream.error(new Error('interrupted')));
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(screen.getByText('Home').style.display).toBe('');
  expect(history.go).toHaveBeenCalledWith(-1);
});

for (const identity of ['signed out','another account']) {
  it.each(['Back','Forward','failure','supersession'])('never restores stale content on %s after ' + identity, async end => {
    const {notify,fetcher,page,state,send,router,hard} = await setup();
    const destination = history.state;
    let resolve!: (response:Response) => void;
    const pending = new Promise<Response>(done => { resolve = done; });
    fetcher.mockImplementation(() => pending.then(response => response.clone()));
    let fail!: (response:Response) => void;
    if (end === 'failure') fetcher.mockImplementationOnce(() => new Promise(resolve => { fail = resolve; }));
    act(() => notify());
    expect(fetcher).toHaveBeenCalledTimes(2);
    if (end === 'failure') {
      await act(async () => fail(new Response('',{status:503})));
      expect(fetcher).toHaveBeenCalledTimes(2);
      expect(hard).not.toHaveBeenCalled();
      history.replaceState(state,'','/');
      await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
      expect(hard).toHaveBeenCalledExactlyOnceWith(location.href);
    } else if (end === 'supersession') {
      act(() => { void router.push('/new/sub'); });
      expect(fetcher).toHaveBeenCalledTimes(3);
    } else {
      history.replaceState(state,'','/');
      act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
      expect(fetcher).toHaveBeenCalledTimes(3);
      if (end === 'Forward') {
        history.replaceState(destination,'','/new');
        act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state:destination})); });
        expect(fetcher).toHaveBeenCalledTimes(4);
      }
    }
    await send(page);
    expect(screen.queryByText('Home')).toBeNull();
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.queryByText('Done')).toBeNull();
    expect(screen.getByText('Waiting')).toBeTruthy();
    expect(document.activeElement?.hasAttribute('aria-busy')).toBe(true);
    if (end === 'failure') return;
    const url = end === 'supersession' ? '/new/sub' : location.pathname;
    await act(async () => resolve(Response.json({...page, page:'app/fresh/page.tsx', url, props:{name:identity}, segments:[]})));
    expect(screen.getByText(identity)).toBeTruthy();
    expect(location.pathname).toBe(url);
    expect(screen.queryByText('Home')).toBeNull();
  });
}

it('rejects a regular terminal page from another branch', async () => {
  const {send,page} = await setup();
  await send({...page,page:'app/page.tsx',segments:[],url:'/'});
  expect(history.go).toHaveBeenCalledWith(-1);
});

it.each(['redirect','whole'])('keeps early data only for a compatible retry while waiting for a %s', async kind => {
  const {fetcher,send} = await setup();
  fetcher.mockReturnValue(new Promise<Response>(() => {}));
  const field = screen.getByRole('textbox');
  await send({kind,location:'/other',version:'1'});
  expect(screen.queryByRole('textbox')).toBe(kind === 'whole' ? field : null);
});

it.each(['mount', 'locale', 'base path', 'combined'])('exposes destination context during a preview with %s', async mode => {
  const base = mode === 'base path' || mode === 'combined' ? '/site' : '';
  const locale = mode === 'locale' || mode === 'combined' ? '/nl' : '';
  const prefix = mode === 'mount' || mode === 'combined' ? '/help' : '';
  const language = locale ? '/[lang]' : '';
  const folder = prefix ? 'pkg/app' : 'app' + language;
  const params = {...locale ? {lang:'nl'} : {}, id:'7'};
  const path = locale + prefix + '/7';
  vi.useFakeTimers();
  history.replaceState(null,'',base + '/en/');
  let router!: Router;
  function Destination() {
    const [note] = useHistoryState('note', 'empty');
    const payload = usePagePayload();
    return <output>{JSON.stringify({
      path:usePathname(), query:useSearchParams().get('q'), note, alternates:useAlternateLocales(),
      params:useParams(), metadata:payload.metadata, previous:payload.props.previous, route:payload.route,
    })}</output>;
  }
  function Layout({params,children}: {params:{id:string};children:ReactNode}) {
    return <section><strong>{usePathname()} {String(useParams().id)} {params.id} {useLocale()} {usePagePayload().mounts?.docs}</strong><Destination/>{children}</section>;
  }
  const loader = createModuleLoader({
    '/app/page.tsx': async () => ({default: () => { router = useRouter(); return <p>Home</p>; }}),
    [`/${folder}/[id]/page.tsx`]: async () => ({default: () => <p>Done</p>}),
    [`/${folder}/[id]/loading.tsx`]: async () => ({default: () => <><p>Waiting</p>{!useParams().id && <Destination/>}</>}),
    [`/${folder}/[id]/layout.tsx`]: async () => ({default: Layout}),
  }, {mountFolders:prefix ? {pkg:language.slice(1) + (language && '/') + prefix.slice(1)} : {}});
  const initial = {kind:'page' as const,page:'app/page.tsx',basePath:base,locale:'en',localeAlternates:{nl:'/nl/'},mounts:{docs:'/en/docs',...prefix ? {pkg:(locale && '/en') + prefix} : {}},url:base + '/en/',route:'/',segments:[],props:{previous:true},metadata:{title:'Home'},params:{old:'x'},status:200,version:'1',shared:{}};
  const page = {...initial,locale:'nl',mounts:{docs:'/nl/docs',...prefix ? {pkg:locale + prefix} : {}},page:folder + '/[id]/page.tsx',url:base + path,params,segments:[{id:'app' + language + prefix + '/[id]',layout:folder + '/[id]/layout.tsx'}]};
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({start(controller){stream=controller;}});
  vi.stubGlobal('fetch',vi.fn().mockResolvedValue(new Response(body,{headers:{'Content-Type':'application/x-ndjson'}})));
  render(<RouterProvider loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
  act(() => { void router.push(path + '?q=detail', {historyState:{note:'target'}}); });
  await act(() => vi.advanceTimersByTimeAsync(100));
  expect(screen.getByText('Waiting')).toBeTruthy();
  const expected = {path, query:'detail', note:'target', alternates:[], route:null};
  expect.soft(JSON.parse(screen.getByRole('status').textContent!)).toEqual({...expected,params:{}});
  await act(async () => stream.enqueue(new TextEncoder().encode(JSON.stringify({...page,kind:'layout'})+'\n')));
  expect(JSON.parse(screen.getByRole('status').textContent!)).toEqual({...expected,params});
  expect(screen.getByText(path + ' 7 7 nl /nl/docs')).toBeTruthy();
});

it('lets the document handle errors on the original page after invalidation', async () => {
  const {notify,fetcher,state,hard} = await setup();
  fetcher.mockImplementation(() => Promise.resolve(new Response('', {status:503})));
  await act(async () => notify());
  expect(fetcher).toHaveBeenCalledTimes(2);
  history.replaceState(state,'','/');
  await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
  expect(hard).toHaveBeenCalledExactlyOnceWith(location.href);
  expect(screen.queryByText('Home')).toBeNull();
});

it.each([{locale: 42}, {mounts: {pkg:'//outside'}}, {placements: {pkg:{url:'//outside',paths:['/x'],except:[]}}}])('rejects invalid layout context %j', fields => {
  expect(() => parseLayout({page:'app/page.tsx', params:{}, segments:[], version:'1', ...fields})).toThrow();
});

it('keeps shared props while loading until the browser takes over on failure', async () => {
  const {notify, fetcher, state, hard} = await setup('direct', true);
  let fail!: (value: Response) => void;
  fetcher.mockImplementationOnce(() => new Promise(resolve => { fail = resolve; }))
    .mockResolvedValueOnce(new Response('', {status:503}));
  act(() => notify());
  expect(screen.getByText('Alice')).toBeTruthy();
  await act(async () => fail(new Response('', {status:503})));
  history.replaceState(state,'','/');
  await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
  expect(hard).toHaveBeenCalledExactlyOnceWith(location.href);
  expect(screen.queryByRole('main')).toBeNull();
});

it('reloads the original document after a failed Forward after a cookie change', async () => {
  const {hard, notify, fetcher, state} = await setup();
  const forward = history.state;
  fetcher.mockImplementation(() => new Promise<Response>(() => {}));
  act(() => notify());
  history.replaceState(state, '', '/');
  act(() => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
  fetcher.mockResolvedValueOnce(new Response('', {status:503}));
  history.replaceState(forward, '', '/new');
  await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state:forward})); });
  expect(history.go).toHaveBeenCalledWith(-1);
  expect(hard).not.toHaveBeenCalled();
  history.replaceState(state,'','/');
  await act(async () => { window.dispatchEvent(new PopStateEvent('popstate',{state})); });
  expect(hard).toHaveBeenCalledExactlyOnceWith(location.href);
  expect(screen.queryByText('Home')).toBeNull();
});

it('drops the previous early layout as soon as a new request supersedes it', async () => {
  const {router, fetcher} = await setup();
  expect(screen.getByRole('textbox')).toBeTruthy();
  fetcher.mockImplementation(() => new Promise<Response>(() => {}));
  act(() => { void router.push('/other'); });
  expect(screen.queryByRole('textbox')).toBeNull();
});

it('checks guards again before swapping a loading component for an early layout', async () => {
  const {send,page} = await setup('whole');
  fireEvent.click(screen.getByText('Protect'));
  await send({...page,kind:'layout'});
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(screen.getByText('Waiting')).toBeTruthy();
  await send(page);
  expect(screen.getByText('Done')).toBeTruthy();
});

it('commits an early layout in the same turn as its protection check', async () => {
  const {stream,page} = await setup('whole');
  const protect = screen.getByText('Protect');
  await act(async () => {
    stream.enqueue(new TextEncoder().encode(JSON.stringify({...page,kind:'layout'})+'\n'));
    await vi.advanceTimersByTimeAsync(0);
    // No earlier loading UI should still accept input after the layout has been admitted.
    expect(protect.isConnected).toBe(false);
  });
  expect(screen.getByRole('textbox')).toBeTruthy();
  expect(protect.isConnected).toBe(false);
});

it('keeps an editor in the loading state visible when an early layout arrives', async () => {
  const {send,page} = await setup('whole');
  const field = screen.getByLabelText('filter');
  field.focus();
  await send({...page,kind:'layout'});
  expect(document.activeElement).toBe(field);
  expect(screen.queryByRole('textbox')).toBeNull();
});

it('does not mount a prefetched layout or fetch a token for its action during a code replacement', async () => {
  const {fetcher} = await setup('replace');
  expect(fetcher.mock.calls.map(([url]) => new URL(url, location.href).pathname)).toEqual(['/new']);
  expect(screen.getByText('Home')).toBeTruthy();
  expect(screen.queryByText('Waiting')).toBeNull();
  expect(screen.queryByRole('textbox')).toBeNull();
});

it('waits for the page under a shared template that remounts', async () => {
  const {send,page} = await setup('template');
  await send({...page,kind:'layout'});
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(screen.getByText('Waiting')).toBeTruthy();
  await send(page);
  expect(screen.getByText('Done')).toBeTruthy();
});

it('keeps the page when the whole retry stream ends before its payload', async () => {
  const {send,fetcher} = await setup();
  fetcher.mockResolvedValueOnce(new Response('',{headers:{'Content-Type':'application/x-ndjson'}}));
  await send({kind:'whole'});
  expect(history.go).toHaveBeenCalledWith(-1);
  expect(screen.getByText('Home')).toBeTruthy();
});

it('carries early layout history writes into the committed entry', async () => {
  const {send,page} = await setup();
  fireEvent.click(screen.getByText('write'));
  expect(screen.getByText('saved')).toBeTruthy();
  await send(page);
  expect(screen.getByText('saved')).toBeTruthy();
  expect(history.state.__netjesState.filter).toBe('saved');
});

it('resolves queries in an early layout against its destination', async () => {
  const {fetcher} = await setup();
  fireEvent.click(screen.getByText('prefetch'));
  expect(fetcher.mock.calls[1]?.[0]).toBe(location.origin + '/new?filter');
});

it('treats a stream ending before its first line as a failure without a document request', async () => {
  const {stream,hard} = await setup('whole');
  await act(async () => stream.close());
  expect(hard).not.toHaveBeenCalled();
  expect(screen.getByText('Home').style.display).toBe('');
  expect(history.go).toHaveBeenCalledWith(-1);
});

it('keeps the loading component when a layout comes from another build', async () => {
  const {send,page} = await setup('whole');
  await send({...page,kind:'layout',version:'2'});
  expect(screen.queryByRole('textbox')).toBeNull();
  expect(screen.getByText('Waiting')).toBeTruthy();
});
