import { act, render } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import * as hooks from '../src/router.tsx';
import { createModuleLoader } from '../src/modules.ts';
import { Link, useLinkStatus } from '../src/link.tsx';
import { Form, SubmitButton } from '../src/form.tsx';

it.each(['page', 'download', 'failure'])('limits updates to consumers of the changed state (%s)', async outcome => {
  let router!: hooks.Router;
  const counts = { router:0, navigation:0, status:0 };
  function Commands() { router = hooks.useRouter(); counts.router++; return null; }
  function Navigation() { hooks.useNavigation(); counts.navigation++; return null; }
  function Status() { useLinkStatus(); counts.status++; return null; }
  // Stable elements isolate context updates. Count the hooks called by Link and Form themselves.
  const observers = <>
    <Commands/><Navigation/>
    <Link href="/other"><Status/></Link>
    <Link href="#here">Here</Link>
    <Form/><Form action="/search"/>
    <Form action={() => {}}><SubmitButton/></Form>
  </>;
  const initial = { kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:[], status:200, version:'1', props:{}, shared:{}, params:{} };
  const loader = createModuleLoader({'/app/page.tsx': async () => ({default: () => null})});
  const link = vi.spyOn(hooks,'usePathname');
  const form = vi.spyOn(hooks,'usePagePayload');
  const addresses = vi.spyOn(hooks,'useBasePath');
  const guess = vi.spyOn(loader,'guess');
  let finish!: (value:Response) => void;
  const request = vi.spyOn(window,'fetch').mockReturnValue(new Promise(resolve => { finish = resolve; }));
  try {
    const hard = vi.fn();
    render(<hooks.RouterProvider shell={({children}) => <>{observers}{children}</>} hardNavigate={hard}
      loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
    const read = () => ({...counts, link:link.mock.calls.length, form:form.mock.calls.length,addresses:addresses.mock.calls.length});
    const before = read();
    expect(before.link).toBe(2);
    expect(before.form).toBe(3);
    expect(before.addresses).toBe(6);
    act(() => { void router.push('/next'); });
    expect.soft(read()).toEqual({...before,navigation:before.navigation+1});
    const response = outcome === 'failure' ? new Response('', {status:503})
      : outcome === 'download' ? new Response('file', {headers:{'Content-Disposition':'attachment'}})
      : Response.json({...initial, url:'/next'});
    await act(async () => finish(response));
    expect(hard).toHaveBeenCalledTimes(outcome === 'download' ? 1 : 0);
    // Only a new page updates aria-current, form payloads and base paths.
    const moved = outcome === 'page' ? 1 : 0;
    expect.soft(read()).toEqual({
      ...before, navigation: before.navigation + 2, link: before.link + 2 * moved,
      form: before.form + 3 * moved, addresses: before.addresses + 6 * moved,
    });
    expect(guess).not.toHaveBeenCalled();
  } finally {
    request.mockRestore();
    vi.restoreAllMocks();
  }
});

it.each(['application/x-ndjson','application/json'])('loads a document for unreadable %s without loading files', async type => {
  const initial = { kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:[], status:200, version:'1', props:{}, shared:{}, params:{} };
  let router!: hooks.Router;
  function Page() { router = hooks.useRouter(); return null; }
  const loader = createModuleLoader({'/app/page.tsx': async () => ({default:Page})});
  const hard = vi.fn();
  const request = vi.spyOn(window,'fetch').mockResolvedValue(new Response('{"kind":',{headers:{'Content-Type':type}}));
  try {
    render(<hooks.RouterProvider loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null} hardNavigate={hard}/>);
    await act(() => router.push('/next'));
    expect(hard).toHaveBeenCalledExactlyOnceWith(location.origin + '/next');
  } finally { request.mockRestore(); }
});
