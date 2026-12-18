import { act, render } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import * as hooks from '../src/router.tsx';
import { createModuleLoader } from '../src/modules.ts';
import { Link, useLinkStatus } from '../src/link.tsx';
import { Form, SubmitButton } from '../src/form.tsx';

it.each([200,503])('limits updates to consumers of the changed state (%i)', async status => {
  let router!: hooks.Router;
  const counts = { router:0, navigation:0, status:0 };
  function Commands() { router = hooks.useRouter(); counts.router++; return null; }
  function Navigation() { hooks.useNavigation(); counts.navigation++; return null; }
  function Status() { useLinkStatus(); counts.status++; return null; }
  // Stable elements isolate context updates. Count the hooks called by Link and Form themselves.
  const observers = <><Commands/><Navigation/><Link href="/other"><Status/></Link><Link href="#here">Here</Link><Form/><Form action="/search"/><Form action={() => {}}><SubmitButton/></Form></>;
  const initial = { kind:'page' as const, page:'app/page.tsx', url:'/', route:'/', segments:[], status:200, version:'1', props:{}, shared:{}, params:{} };
  const loader = createModuleLoader({'/app/page.tsx': async () => ({default: () => null})});
  const link = vi.spyOn(hooks,'usePathname');
  const form = vi.spyOn(hooks,'usePagePayload');
  const addresses = vi.spyOn(hooks,'useBasePath');
  const guess = vi.spyOn(loader,'guess');
  let finish!: (value:Response) => void;
  const request = vi.spyOn(window,'fetch').mockReturnValue(new Promise(resolve => { finish = resolve; }));
  try {
    render(<hooks.RouterProvider shell={({children}) => <>{observers}{children}</>} loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null}/>);
    const read = () => ({...counts, link:link.mock.calls.length, form:form.mock.calls.length,addresses:addresses.mock.calls.length});
    const before = read();
    expect(before.link).toBe(2);
    expect(before.form).toBe(3);
    expect(before.addresses).toBe(6);
    act(() => { void router.push('/next'); });
    expect.soft(read()).toEqual({...before,navigation:before.navigation+1});
    await act(async () => finish(status === 503 ? new Response('',{status}) : Response.json({...initial,url:'/next'},{status})));
    const moved = status === 200 ? 1 : 0;
    expect.soft(read()).toEqual({...before,navigation:before.navigation+2,link:before.link+2*moved,form:before.form+3*moved,addresses:before.addresses+6*moved});
    expect(guess).not.toHaveBeenCalled();
  } finally {
    request.mockRestore();
    vi.restoreAllMocks();
  }
});
