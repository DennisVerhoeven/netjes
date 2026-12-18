import { act, cleanup, fireEvent, render } from '@testing-library/react';
import { useEffect, type ReactNode } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { createModuleLoader } from '../src/modules.ts';
import { RouterProvider, useHistoryState, useInternalRouter, useNavigation, useViewHref, type InternalRouter } from '../src/router.tsx';

const starts = ['push','replace','back','forward','cached back','cached forward','refresh'] as const;
const stages = ['before','loading','early'] as const;
const ends = ['page','redirect','return','attachment','build','failure','broken','whole','Back','superseded','cookies'] as const;
type Start = typeof starts[number];
type Stage = typeof stages[number];
type End = typeof ends[number];

function unavailable(start: Start, stage: Stage, end: End) {
  if (start.startsWith('cached') && (stage !== 'before' || end !== 'page')) return 'A remembered entry commits synchronously without a request';
  if (start === 'refresh' && (stage !== 'before' || end === 'whole')) return 'Refresh requests a whole page immediately and never previews';
}

const cases = starts.flatMap(start => stages.flatMap(stage => ends.map(end => ({
  start, stage, end, reason: unavailable(start, stage, end),
}))));
const possible = cases.filter(row => !row.reason);

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function announced() {
  return document.querySelector('[data-netjes-route-announcer]')?.textContent;
}

function stack(paths: string[], at: number) {
  const write = history.replaceState.bind(history);
  const items = paths.map((path,i) => ({ path, state: { __netjes: path, __netjesIndex:i } as Record<string,unknown> }));
  // A fresh document has no router key until it starts.
  delete items[at]!.state.__netjes;
  vi.spyOn(history,'length','get').mockImplementation(() => items.length);
  const select = () => write(items[at]!.state,'',items[at]!.path);
  select();
  function move(delta = 0) {
    if (!items[at+delta]) throw new Error('Traversal outside history');
    at += delta;
    select();
    window.dispatchEvent(new PopStateEvent('popstate',{state:history.state}));
  }
  const pending: number[] = [];
  vi.spyOn(history,'go').mockImplementation((delta = 0) => { pending.push(delta); });
  vi.spyOn(history,'back').mockImplementation(() => { pending.push(-1); });
  vi.spyOn(history,'forward').mockImplementation(() => { pending.push(1); });
  const land = () => move(pending.shift()!);
  vi.spyOn(history,'replaceState').mockImplementation((state,_,url) => {
    write(state,'',url);
    items[at] = {state,path:location.pathname+location.hash};
  });
  vi.spyOn(history,'pushState').mockImplementation((state,_,url) => {
    write(state,'',url);
    items.splice(++at,items.length,{state,path:location.pathname+location.hash});
  });
  return {items, move, pending, land, get index(){ return at; }};
}

let delayedEdit: () => void;
function Editor({name}:{name:string}) {
  const [value,set] = useHistoryState(name,'');
  if (name === 'old') delayedEdit = () => set('Alice');
  return <><input id={name} value={value} onChange={event => set(event.target.value)}/><input id={name+'Text'}/></>;
}

const input = (id:string) => document.getElementById(id) as HTMLInputElement;
function edit(id:string) {
  fireEvent.change(input(id),{target:{value:id}});
  fireEvent.change(input(id+'Text'),{target:{value:'draft'}});
}

const followUps = ['push','replace','hash','refresh','post','effect','back','forward','write'] as const;
type Follow = typeof followUps[number] | 'retry push' | 'retry replace' | 'late edit' | 'carried' | 'failed back' | 'hash then push' | 'twice' | 'answered' | 'invalid redirect' | 'handoff';
type Moment = 'before' | 'pending' | 'landed';
async function exercise(start:Start, stage:Stage, end:End, native:boolean, changed = false, follow?: Follow, moment?: Moment, title = false, ahead = false) {
  vi.useFakeTimers();
  const cached = start.startsWith('cached');
  const back = start.endsWith('back');
  const forward = start.endsWith('forward');
  const refresh = start === 'refresh';
  const original = back ? 2 : 1;
  const paths = back ? ['/first','/new','/old'] : forward ? ['/first','/old','/new'] : ['/first','/old'];
  if (ahead) paths.push('/first');
  vi.spyOn(performance,'getEntriesByType').mockReturnValue([{type:'navigate'} as PerformanceNavigationTiming]);
  const entries = stack(cached ? paths.slice(0,2) : paths, cached && back ? 1 : original);
  vi.stubGlobal('navigation',{activation:{navigationType:'push'},get canGoForward(){return entries.index < entries.items.length-1;}});
  let cookies!: () => void;
  vi.stubGlobal('BroadcastChannel',class {
    onmessage?: (event:MessageEvent) => void;
    constructor(){ cookies = () => this.onmessage?.(new MessageEvent('message',{data:'cookies-changed'})); }
    close() {}
  });
  let router!: InternalRouter;
  let account = 'Alice';
  let scroll = 0;
  vi.spyOn(window,'scrollY','get').mockImplementation(() => scroll);
  vi.spyOn(window,'scrollTo').mockImplementation((_,y) => { scroll = y ?? 0; });
  const shared = {id:'app',layout:'app/layout.tsx'};
  const inner = {id:'app/new',layout:'app/new/layout.tsx',loading:'app/new/loading.tsx'};
  function payload(url:string) {
    return { kind:'page' as const, status:200, url, route:url, page:'app'+url+'/page.tsx', params:{}, shared:{}, version:'1',
      antiforgery:{formFieldName:'test',headerName:'X-Test',requestToken:'test'}, props:{url,account}, segments:url === '/new' ? [shared,inner] : [shared], ...(!native && {metadata:{title:url}}) };
  }
  function Page({url,account}:{url:string;account:string}) {
    return <>{native && <title>{url}</title>}<output id="page">{url}</output><span id="account">{account}</span>
      {url === '/old' && <><button id="focus">Edit</button><Editor name="old"/></>}</>;
  }
  function Shared({children}:{children:ReactNode}) {
    router = useInternalRouter();
    const navigation = useNavigation();
    useEffect(() => {
      if (follow === 'effect' && navigation.state === 'idle' && navigation.error) void router.push('/other');
    },[navigation]);
    return <><a id="local" href={useViewHref("?keep")}>Keep</a><Editor name="shared"/><output id="status">{useNavigation().state}</output>{children}</>;
  }
  const loader = createModuleLoader({
    '/app/layout.tsx':async () => ({default:Shared}),
    '/app/new/layout.tsx':async () => ({default:({children}:{children:ReactNode}) => <><Editor name="early"/>{children}</>}),
    '/app/new/loading.tsx':async () => ({default:() => <p>{title && <title>Loading</title>}Loading</p>}),
    ...Object.fromEntries(['old','new','other','first'].map(path => ['/app/'+path+'/page.tsx',async () => ({default:Page})])),
  });
  const hard = vi.fn();
  const download = vi.fn();
  const fetcher = vi.fn(async (url:string) => Response.json(payload(new URL(url).pathname)));
  vi.stubGlobal('fetch',fetcher);
  const initial = payload(location.pathname);
  render(<RouterProvider initial={initial} initialModules={await loader.loadRoute(initial)} loader={loader} errorPage={null} hardNavigate={hard} download={download}/>);
  const step = async (delta:number) => act(async () => entries.move(delta));
  if (cached) {
    await act(() => router.push(back ? '/old' : '/new'));
    if (forward) await step(-1);
  }
  if (changed && stage !== 'before') edit('old');
  const focus = input('focus');
  focus.focus();
  scroll = 310;
  window.dispatchEvent(new Event('scroll'));
  await act(() => vi.advanceTimersByTimeAsync(32));
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  const body = () => new ReadableStream<Uint8Array>({start(controller){stream=controller;}});
  const send = (value:unknown) => stream.enqueue(new TextEncoder().encode(JSON.stringify(value)+'\n'));
  if (!cached) fetcher.mockResolvedValueOnce(new Response(body(),{headers:{'Content-Type':'application/x-ndjson'}}));
  if (cached) { edit('old'); edit('shared'); }
  await act(async () => {
    if (back || forward) entries.move(back ? -1 : 1);
    else if (start === 'replace') void router.replace('/new',{source:'link'});
    else if (refresh) void router.refresh();
    else void router.push('/new', follow === 'carried' ? {historyState:{shared:'Alice'}} : {});
  });
  const preview = stage !== 'before';
  const target = refresh ? '/old' : '/new';
  if (preview) await act(() => vi.advanceTimersByTimeAsync(100));
  if (stage === 'early') {
    await act(async () => send({...payload('/new'),kind:'layout'}));
    edit('early');
  }
  if (!cached) {
    if (ahead) expect.soft(location.pathname).toBe('/old');
    expect(!!document.querySelector('[data-netjes-loading]')).toBe(preview);
    expect.soft(document.title,'waiting title').toBe(title ? 'Loading' : '/old');
    expect.soft(announced(),'silent while waiting').toBe('');
    edit('old');
    edit('shared');
    expect.soft(input('shared').value,'shared write').toBe('shared');
    if (changed) {
      account = 'Bob';
      fetcher.mockResolvedValueOnce(new Response(body(),{headers:{'Content-Type':'application/x-ndjson'}}));
      await act(async () => cookies());
      if (preview) expect(input('old')).toBeNull();
      if (follow === 'late edit') act(() => delayedEdit());
    }
    if (follow === 'retry push' || follow === 'retry replace') {
      fetcher.mockResolvedValueOnce(new Response(body(),{headers:{'Content-Type':'application/x-ndjson'}}));
      act(() => {
        if (follow === 'retry push') void router.push(ahead ? '/new' : '/new?retry');
        else void router.replace('/new?retry',{source:'link'});
      });
      await act(() => vi.advanceTimersByTimeAsync(100));
    }
    let released = false;
    const next = () => {
      switch (follow) {
        case 'hash then push': void router.push('/old#details'); void router.push('/other'); break;
        case 'answered': void router.push('/new').then(() => { released = true; }); break;
        case 'twice': void router.push('/new').then(() => { released = true; }); void router.replace('/other'); break;
        case 'push': void router.push('/other'); break;
        case 'replace': void router.replace('/other'); break;
        case 'hash': void router.push('/old#details'); break;
        case 'refresh': void router.refresh(); break;
        case 'back': router.back(); break;
        case 'forward': router.forward(); break;
        case 'write': fireEvent.change(input('shared'),{target:{value:'second'}}); break;
        case 'post':
          fetcher.mockResolvedValueOnce(Response.json({kind:'redirect',location:'/other',version:'1'}));
          void router.submit(new URL('/submit',location.href), {body:new FormData(), contentType:null});
      }
    };
    if (moment === 'before') await act(async () => next());
    await act(async () => {
      if (follow === 'invalid redirect') {
        send({kind:'redirect',location:'file:///invalid',version:'1'});
        return;
      }
      if (follow === 'handoff') {
        send({kind:'document',version:'1'});
        return;
      }
      if (follow === 'failed back') {
        fetcher.mockResolvedValueOnce(new Response('',{status:503}));
        entries.move(-1);
        return;
      }
      switch(end) {
        case 'Back': entries.move(ahead && follow === 'forward' ? 1 : -1); break;
        case 'superseded': await router.push('/other'); break;
        case 'cookies': account='Bob'; cookies(); break;
        case 'broken': stream.close(); break;
        case 'whole': send({kind:'whole'}); break;
        case 'build':
          // A deployment can change the build between requests, never halfway through a single response.
          if (stage === 'early') {
            fetcher.mockResolvedValueOnce(Response.json({...payload(target),version:'2'}));
            send({kind:'whole'});
          } else send({...payload(target),version:'2'});
          break;
        case 'redirect': case 'return': send({kind:'redirect',location:end === 'return' ? '/old' : '/other',version:'1'}); break;
        case 'attachment': case 'failure':
          fetcher.mockResolvedValueOnce(end === 'failure' ? new Response('',{status:503}) :
            new Response('file',{headers:{'Content-Disposition':'attachment; filename="a.txt"'}}));
          // An in-place recovery would redirect to a different page and leave the old address.
          if (changed && preview && end === 'failure') {
            fetcher.mockResolvedValueOnce(Response.json({kind:'redirect',location:'/other',version:'1'}));
          }
          send({kind:'redirect',location:'/download',version:'1'});
          break;
        default: send(payload(target));
      }
    });
    if (moment === 'pending') await act(async () => next());
    if (follow === 'answered') await act(async () => { void router.replace('/other'); });
    if (follow === 'twice' || follow === 'answered') expect(released,'superseded link released').toBe(true);
    if (entries.pending.length) {
      expect.soft(announced(),'silent during rollback').toBe('');
      const local = document.querySelector<HTMLAnchorElement>('#local');
      if (local) expect.soft(local.pathname,'relative address while returning').toBe('/old');
      await act(async () => entries.land());
    }
    if (moment === 'landed') await act(async () => next());
    if (entries.pending.length) await act(async () => entries.land());
    if (follow && moment) {
      const expected = follow === 'back' ? '/first' : follow === 'forward' ? '/new' :
        ['hash','write','refresh'].includes(follow) ? '/old' : '/other';
      expect(location.pathname).toBe(expected);
      expect(input('page').textContent).toBe(expected);
      expect(history.state.__netjesIndex).toBe(entries.index);
      expect(input('status').textContent).toBe('idle');
      expect(announced()).toBe(expected === '/old' ? '' : expected);
      if (follow === 'write') {
        expect(input('shared').value).toBe('second');
        expect(history.state.__netjesState.shared).toBe('second');
      }
      if (changed) {
        expect(input('account').textContent).toBe('Bob');
        expect(hard).not.toHaveBeenCalled();
      }
      if (follow === 'refresh') {
        expect(document.activeElement).toBe(focus);
        expect(input('oldText').value).toBe('draft');
        expect(document.title).toBe('/old');
        expect(scroll).toBe(310);
      }
      if (follow === 'hash') expect(location.hash).toBe('#details');
      if (follow === 'twice') expect(entries.index).toBe(original);
      if (['push','post','effect','hash','hash then push'].includes(follow)) {
        await step(-1);
        expect(location.pathname).toBe('/old');
        expect(input('page').textContent).toBe('/old');
        expect(location.hash).toBe(follow === 'hash then push' ? '#details' : '');
        if (follow !== 'hash then push') expect(scroll).toBe(310);
      }
      return;
    }
  }

  const aheadForward = ahead && follow === 'forward';
  const cancel = ahead && preview && end === 'Back' && !aheadForward;
  const rollback = cancel || ['attachment','failure','broken'].includes(end);
  const handed = end === 'build' || end === 'broken' && !preview;
  const slot = original + (back ? -1 : forward || start === 'push' && preview && !ahead ? 1 : 0);
  const index = aheadForward ? original+1 : handed ? (start === 'push' ? original : slot) : rollback ? original : end === 'Back' ? slot-1 :
    end === 'superseded' ? (preview && !ahead && start === 'push' ? slot : slot+1) :
    start === 'push' ? original+1 : slot;
  const length = end === 'superseded' ? index+1 :
    start === 'push' && (preview || !rollback && end !== 'Back' && !handed) ? original+2 : paths.length;
  const expected = rollback || end === 'return' ? '/old' : end === 'Back' ? paths[index]! :
    end === 'redirect' || end === 'superseded' ? '/other' : target;
  let named = '/old';
  let message = '';
  function checkPage(path:string) {
    if (path !== named || (changed || end === 'cookies') && preview && !message) message = path;
    named = path;
    expect.soft(announced(),'announcement').toBe(message);
    expect.soft(location.pathname,'address').toBe(path);
    expect.soft(input('page')?.textContent,'page').toBe(path);
    expect.soft(document.title,'title').toBe(path);
    expect.soft(input('status')?.textContent,'navigation').toBe('idle');
    expect.soft(history.state.__netjesIndex,'entry index').toBe(entries.index);
    expect.soft(input('account')?.textContent,'identity').toBe(account);
  }
  expect.soft(entries.index,'position').toBe(index);
  expect.soft(entries.items.length,'length').toBe(length);
  if (ahead && (rollback || handed)) expect(entries.items.at(-1)?.path).toBe('/first');
  if (changed && rollback && preview) {
    if (end === 'attachment') expect(download).toHaveBeenCalledWith(expect.anything(), 'a.txt');
    expect(history.state.__netjesState?.old).toBeUndefined();
    if (follow === 'invalid redirect') expect(hard).toHaveBeenCalledTimes(1);
    expect(hard).toHaveBeenLastCalledWith(location.origin + '/old');
    expect(location.pathname).toBe('/old');
    expect(input('old')).toBeNull();
    expect(announced()).toBe('');
    return;
  }
  if (changed && rollback) account = 'Alice';
  if (handed) {
    // The destination is a different document. This router never renders it or handles its history.
    expect(hard).toHaveBeenCalledWith(location.origin+target);
    expect(announced()).toBe('');
    return;
  }
  checkPage(expected);
  const kept = expected === '/old' && !((changed || end === 'cookies') && preview);
  const compatible = follow !== 'retry push' && !changed && stage === 'early' && (end === 'page' || end === 'whole');
  const sharedKept = !((changed || end === 'cookies') && preview);
  expect.soft(input('sharedText').value,'shared draft').toBe(sharedKept ? 'draft' : '');
  if (kept) {
    expect.soft(input('oldText').value,'old draft').toBe('draft');
    // A redirect changes the traversed entry's URL, not its identity or its values.
    const distinct = (forward || back) && end === 'return';
    expect.soft(input('old').value,'old history').toBe(distinct ? '' : 'old');
    expect.soft(input('shared').value,'shared history').toBe(distinct ? '' : 'shared');
  }
  if (expected === '/new') {
    expect.soft(input('earlyText').value,'early draft').toBe(compatible ? 'draft' : '');
    expect.soft(input('early').value,'early history').toBe(compatible ? 'early' : '');
  }
  if (!kept) expect.soft(input('shared').value,'fresh history').toBe('');
  expect.soft(document.activeElement === (kept ? focus : document.body),'focus').toBe(true);
  expect.soft(scroll,'scroll').toBe(rollback || end === 'Back' && expected === '/old' || refresh && end !== 'Back' && end !== 'superseded' ? 310 : 0);
  for (const delta of [-1,1]) {
    const neighbor = entries.items[index+delta];
    if (!neighbor) continue;
    if (changed) account = 'Bob';
    await step(delta);
    checkPage(neighbor.path);
    if (neighbor.path === '/old') expect.soft(scroll,'original scroll').toBe(310);
    if (neighbor.path === '/old' && (changed || end === 'cookies') && preview) {
      expect.soft(input('old').value,'discarded old edits').toBe('');
      expect.soft(input('shared').value,'discarded shared edits').toBe('');
    }
    if (neighbor.path === '/old' && end !== 'cookies' && !changed) {
      expect.soft(input('old').value,'outgoing history').toBe('old');
      expect.soft(input('shared').value,'outgoing shared').toBe('shared');
    }
    await step(-delta);
    checkPage(expected);
    if (compatible) expect.soft(input('early').value,'restored early').toBe('early');
  }
}

it.each(possible)('$start / $stage / $end', async ({start,stage,end}) => {
  for (const native of [false,true]) {
    await exercise(start,stage,end,native);
    cleanup();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    vi.useRealTimers();
  }
});

it('discards history written in an early layout on an account change', () => exercise('push','early','cookies',false));
it('preserves the typed layout through a whole-response retry', () => exercise('push','early','whole',false));
it('accepts shared history writes during the preview', () => exercise('push','loading','failure',false));
it('returns from Forward to an attachment', () => exercise('forward','loading','attachment',false));
it('replaces the Forward address on a redirect', () => exercise('forward','loading','redirect',false));
it('keeps a directly rendered title while Activity hides the page', () => exercise('replace','loading','page',true));


// Before a cover, a stale page restarts without requesting parts, so a whole-retry line cannot arrive.
const restarted = possible.filter(row => row.end !== 'cookies' && !row.start.startsWith('cached') && !(row.stage === 'before' && row.end === 'whole'));
it.each(restarted)('account change / $start / $stage / $end', ({start,stage,end}) =>
  exercise(start,stage,end,false,true));

const overlaps = followUps.flatMap(follow => (['before','pending','landed'] as const)
  .filter(moment => moment === 'pending' || !['effect','back','forward','write'].includes(follow))
  .map(moment => ({follow,moment})));
it.each(overlaps)('second $follow / $moment rollback', ({follow,moment}) =>
  exercise('push','loading','failure',false,false,follow,moment));

it('restores a page title after the loading component supplied its own', () =>
  exercise('push','loading','failure',true,false,undefined,undefined,true));

it.each(['back','forward'] as const)('returns to the same entry after %s, another slow push and failure', start =>
  exercise(start,'early','failure',true,false,'retry push'));
it.each(['back','forward'] as const)('returns to the same entry after %s, another slow replace and failure', start =>
  exercise(start,'early','failure',false,false,'retry replace'));
it('rejects a late setter from the discarded page after sign-out and Back', () =>
  exercise('push','early','page',false,true,'late edit'));
it('drops values carried by a link after an account switch and retry', () =>
  exercise('push','early','whole',false,true,'carried'));

it.each([true,false])('restores a provisional replace after Back fails, changed account %s', changed =>
  exercise('replace','early','failure',true,changed,'failed back'));
it('lands a fragment and then a push in order after a failed visit', () =>
  exercise('push','early','broken',false,false,'hash then push','pending'));
it('supersedes a push with replace before a failed visit lands', () =>
  exercise('push','early','broken',true,false,'twice','pending'));
it('lets a push take over from a failed account restart before landing', () =>
  exercise('push','early','broken',false,true,'push','pending'));

it('returns from a refused redirect after a switch during a slow push', () =>
  exercise('push','early','failure',true,true,'invalid redirect'));
it('returns from a document handoff after a switch on Forward', () =>
  exercise('forward','loading','failure',false,true,'handoff'));

it('releases an answered link superseded by replace while rollback is pending', () =>
  exercise('push','loading','attachment',false,false,'answered','pending'));

it.each(['back','forward'] as const)('saves a shared edit while returning from %s to an attachment', start =>
  exercise(start,'early','attachment',true,false,'write','pending'));
it.each(['back','forward'] as const)('lands a POST redirect during the return from a broken %s stream', start =>
  exercise(start,'loading','broken',false,false,'post','pending'));
it('commits a replace during the return from an invalidated attachment', () =>
  exercise('push','early','attachment',true,true,'replace','pending'));

it.each(['back','forward'] as const)('restores focus and the draft on refresh while %s rolls back', start =>
  exercise(start,'early','broken',true,false,'refresh','pending',true));
it('can follow a form redirect during rollback after an account switch', () =>
  exercise('push','loading','broken',true,true,'post','pending'));
it('leaves a failed provisional replace by an effect without a spurious entry', () =>
  exercise('replace','early','failure',true,false,'effect','pending'));
it('takes a fragment link while returning from an attachment on Forward', () =>
  exercise('forward','early','attachment',true,false,'hash','pending'));

const aheadCases = possible.filter(row => row.start === 'push');
it.each(aheadCases)('Forward entry / $stage / $end', ({start,stage,end}) =>
  exercise(start,stage,end,false,false,undefined,undefined,false,true));

it.each(aheadCases.filter(row => row.stage !== 'before' && ['failure','broken','attachment','page'].includes(row.end)))(
  'Forward entry after an account switch / $stage / $end', ({start,stage,end}) =>
    exercise(start,stage,end,false,true,undefined,undefined,false,true));

it('keeps outgoing scroll on Back after two slow clicks with an entry ahead', () =>
  exercise('push','early','page',false,false,'retry push',undefined,false,true));

it.each(['loading','early'] as const)('Forward during a deferred %s push opens the existing entry', stage =>
  exercise('push',stage,'Back',false,false,'forward',undefined,false,true));
