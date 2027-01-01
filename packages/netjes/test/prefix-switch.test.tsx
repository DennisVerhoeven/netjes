import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { type ReactNode, useState } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { createModuleLoader } from '../src/modules.ts';
import { mounted } from '../src/mounted.tsx';
import type { PagePayload, SegmentRef } from '../src/payload.ts';
import { type Router, RouterProvider, useNavigation, usePathname, useRouter, useSelectedLayoutSegments } from '../src/router.tsx';

// A page package with its tickets at the first prefix and its people at the second, one layout around both.

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const back = mounted('@acme/back');
const file = (path: string) => `@acme/back/app/(main)/${path}.tsx`;

type Place = { first: string; second: string };
const siblings: Place = { first: '/desk', second: '/office' };
const nested: Place = { first: '/desk', second: '/desk/work' };
const around: Place = { first: '/office/desk', second: '/office' };
const atTheRoot: Place = { first: '/', second: '/tools/office' };

const join = (prefix: string, path: string) => (prefix === '/' ? '' : prefix) + path;

type AppLayout = (props: { children?: ReactNode }) => ReactNode;
type Options = {
  instantLoading?: boolean;
  loading?: boolean;
  /** A layout of the package around its shell. */
  frame?: AppLayout;
  /** Layouts of the app itself. */
  appFiles?: Record<string, AppLayout>;
  /** A layout of the package in its folder `work`, outside the shell, with a loading file and the page `/work/archive`. */
  work?: AppLayout;
};

/** Starts on the page `from` of the package, with the address each answer comes from in the test's hands. */
async function start({ first, second }: Place, from: string, { instantLoading = true, loading = true, frame, appFiles = {}, work }: Options = {}) {
  vi.useFakeTimers();
  vi.spyOn(history, 'length', 'get').mockReturnValue(1);
  vi.spyOn(history, 'go').mockImplementation(() => {});
  let router!: Router;
  function Shell({ children, reader }: { children: ReactNode; reader?: string }) {
    router = useRouter();
    const navigation = useNavigation();
    const [count, set] = useState(0);
    return (
      <section aria-label="shell">
        <nav>{navigation.state === 'idle' ? 'here' : navigation.location}</nav>
        <p>{reader}</p>
        <button onClick={() => set(count + 1)}>{count}</button>
        {children}
      </section>
    );
  }
  function Waiting() {
    return <p role="status">{[usePathname(), back.usePathname(), useSelectedLayoutSegments().join('/'), back.useHref('/tickets'), back.useHref('/people')].join(' ')}</p>;
  }
  const page = (text: string) => async () => ({ default: ({ secret }: { secret?: string }) => <p>{text} {secret}</p> });
  const layout = async () => ({ default: ({ children }: { children: ReactNode }) => <main>{children}</main> });
  const loader = createModuleLoader(
    {
      '/app/layout.tsx': layout,
      [`/${file('layout')}`]: async () => ({ default: Shell }),
      ...(loading ? { [`/${file('loading')}`]: async () => ({ default: Waiting }) } : {}),
      [`/${file('tickets/page')}`]: page('Tickets'),
      [`/${file('tickets/new/page')}`]: page('New ticket'),
      [`/${file('work/history/page')}`]: page('History'),
      [`/${file('people/page')}`]: page('People'),
      ...(frame ? { '/@acme/back/app/layout.tsx': async () => ({ default: frame }) } : {}),
      ...(work ? {
        '/@acme/back/app/work/layout.tsx': async () => ({ default: work }),
        '/@acme/back/app/work/loading.tsx': async () => ({ default: () => <p role="status">Opening {usePathname()}</p> }),
        '/@acme/back/app/work/archive/page.tsx': page('Archive'),
      } : {}),
      ...Object.fromEntries(Object.entries(appFiles).map(([path, component]) => [path, async () => ({ default: component })])),
    },
    { packages: [{ name: '@acme/back', pages: 'app' }], mountFolders: {}, placementFolders: {} },
  );
  const payload = (path: string): PagePayload => {
    const prefix = path.startsWith('/people') ? second : first;
    const url = join(prefix, path);
    const main: SegmentRef = {
      id: `app${join(prefix, '/(main)')}`, layout: file('layout'), depth: prefix.split('/').filter(Boolean).length,
      props: { reader: `reader of ${prefix}` }, ...(loading ? { loading: file('loading') } : {}),
    };
    // The one around the pages of both prefixes is at the outer one.
    const top = second.startsWith(`${first}/`) ? first : prefix;
    const outer = frame ? [{ id: `app${top}`, layout: '@acme/back/app/layout.tsx', depth: top.split('/').filter(Boolean).length }] : [];
    const own = Object.keys(appFiles).map((name) => name.slice(1, -'/layout.tsx'.length)).filter((folder) => main.id.startsWith(`${folder}/`));
    if (path === '/work/archive') {
      Object.assign(main, { id: 'app/desk/(*)/work', layout: '@acme/back/app/work/layout.tsx', loading: '@acme/back/app/work/loading.tsx', depth: 2 });
    }
    return {
      kind: 'page', page: path === '/work/archive' ? '@acme/back/app/work/archive/page.tsx' : file(`${path.slice(1)}/page`),
      route: url, url, status: 200, version: '1', props: { secret: `secret of ${path}` }, shared: {}, params: {},
      segments: [{ id: 'app', layout: 'app/layout.tsx', depth: 0 }, ...own.map((id) => ({ id, layout: `${id}/layout.tsx`, depth: 1 })), ...outer, main],
      mounts: { '@acme/back': first }, placements: { '@acme/back': { url: second, paths: ['/people'], except: [] } },
    };
  };
  const initial = payload(from);
  history.replaceState(null, '', initial.url);
  const hard = vi.fn();
  render(<RouterProvider hardNavigate={hard} instantLoading={instantLoading} loader={loader} initial={initial} initialModules={await loader.loadRoute(initial)} errorPage={null} />);
  const shell = screen.getByRole('region', { name: 'shell' });
  fireEvent.click(within(shell).getByRole('button'));

  let answer!: (response: Response) => void;
  vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>((resolve) => { answer = resolve; })));
  /** Goes to `path` and waits until a loading screen shows, if one does. */
  const go = async (path: string) => {
    act(() => { void router.push(payload(path).url as `/${string}`); });
    await act(() => vi.advanceTimersByTimeAsync(100));
  };
  const respond = (response: Response) => act(async () => answer(response));
  return { shell, payload, go, respond, arrive: (path: string) => respond(Response.json(payload(path))), hard };
}

const currentShell = () => screen.getByRole('region', { name: 'shell' });
const visible = (text: RegExp) => screen.queryAllByText(text).some((element) => !element.closest('[style*="display: none"]'));

/** The shell of the page that is left, as it was, around the loading screen alone. */
function expectTheSameShell(shell: HTMLElement, reader: string) {
  expect(currentShell()).toBe(shell);
  expect(within(shell).getByRole('button').textContent).toBe('1');
  expect(within(shell).getByText(reader)).toBeTruthy();
}

it.each([
  ['beside it', siblings, '/tickets', '/people'],
  ['beside it, back', siblings, '/people', '/tickets'],
  ['inside it', nested, '/tickets', '/people'],
  ['inside it, back', nested, '/people', '/tickets'],
  ['it is already inside', nested, '/work/history', '/people'],
  ['it is already inside, back', nested, '/people', '/work/history'],
  ['around it', around, '/tickets', '/people'],
  ['around it, back', around, '/people', '/tickets'],
  ['below the root', atTheRoot, '/tickets', '/people'],
  ['below the root, back', atTheRoot, '/people', '/tickets'],
])('keeps the shell around the loading screen of a page at the prefix %s, then renders a new one', async (_, place, from, to) => {
  const { shell, payload, go, arrive } = await start(place, from);
  const [left, next] = [payload(from), payload(to)];

  await go(to);
  const reader = left.segments.at(-1)!.props!.reader as string;
  expectTheSameShell(shell, reader);
  expect(within(shell).getByRole('navigation').textContent).toBe(next.url);
  expect(within(shell).getByRole('status').textContent).toBe([next.url, to, to.slice(1), join(place.first, '/tickets'), join(place.second, '/people')].join(' '));
  expect(visible(/secret of/)).toBe(false);

  await arrive(to);
  const fresh = currentShell();
  expect(fresh).not.toBe(shell);
  expect(shell.isConnected).toBe(false);
  expect(within(fresh).getByRole('button').textContent).toBe('0');
  expect(within(fresh).getByText(`reader of ${to === '/people' ? place.second : place.first}`)).toBeTruthy();
  expect(screen.queryByText(reader)).toBeNull();
  expect(visible(new RegExp(`secret of ${to}`))).toBe(true);
  expect(screen.queryByText(new RegExp(`secret of ${from}`))).toBeNull();
});

it.each([
  ['instant loading off', { instantLoading: false }],
  ['no loading file', { loading: false }],
])('renders the layout anew at the other prefix with %s', async (_, options) => {
  const { shell, go, arrive } = await start(siblings, '/tickets', options);

  await go('/people');
  expectTheSameShell(shell, 'reader of /desk');
  expect(screen.queryByRole('status')).toBeNull();

  await arrive('/people');
  expect(currentShell()).not.toBe(shell);
  expect(within(currentShell()).getByRole('button').textContent).toBe('0');
  expect(screen.getByText('reader of /office')).toBeTruthy();
});

it.each([
  ['a loading file', {}],
  ['instant loading off', { instantLoading: false }],
  ['no loading file', { loading: false }],
])('keeps the layout between pages of one prefix with %s', async (_, options) => {
  const { shell, go, arrive } = await start(siblings, '/tickets', options);

  await go('/tickets/new');
  expectTheSameShell(shell, 'reader of /desk');
  await arrive('/tickets/new');
  expectTheSameShell(shell, 'reader of /desk');
  expect(visible(/New ticket/)).toBe(true);
});

it('leaves the folder of a page inside the other prefix for the loading screen of a page at that prefix', async () => {
  const frame: AppLayout = ({ children }) => <section aria-label="frame">{children}</section>;
  const work: AppLayout = ({ children }) => <section aria-label="work">{children}</section>;
  const { shell, go, arrive } = await start(nested, '/people', { frame, work });
  const kept = screen.getByRole('region', { name: 'frame' });
  const region = (name: string) => screen.queryByRole('region', { name });

  await go('/work/archive');
  expect(region('frame')).toBe(kept);
  expect(screen.getByRole('status').textContent).toBe('Opening /desk/work/archive');
  await arrive('/work/archive');
  expect(region('frame')).toBe(kept);
  expect(shell.isConnected).toBe(false);
  expect(within(region('work')!).getByText(/secret of \/work\/archive/)).toBeTruthy();

  await go('/people');
  expect(region('frame')).toBe(kept);
  expect(screen.getByRole('status').textContent).toContain('/desk/work/people /people work/people');
  expect(region('work')).toBeNull();
  expect(visible(/secret of/)).toBe(false);
  await arrive('/people');
  expect(region('frame')).toBe(kept);
  expect(region('work')).toBeNull();
  expect(currentShell()).not.toBe(shell);
  expect(within(currentShell()).getByText(/secret of \/people/)).toBeTruthy();
});

it('gives the page back in the shell it had when the other prefix fails', async () => {
  const { shell, go, respond } = await start(siblings, '/tickets');
  await go('/people');
  expect(screen.getByRole('status')).toBeTruthy();

  await respond(new Response('', { status: 503 }));

  expectTheSameShell(shell, 'reader of /desk');
  expect(screen.queryByRole('status')).toBeNull();
  expect(visible(/secret of \/tickets/)).toBe(true);
});

it('gives the page back on Back, and ignores the answer of the other prefix', async () => {
  const { shell, go, arrive, payload } = await start(siblings, '/people');
  const state: unknown = history.state;
  await go('/tickets');
  expect(screen.getByRole('status')).toBeTruthy();

  history.replaceState(state, '', payload('/people').url);
  act(() => { window.dispatchEvent(new PopStateEvent('popstate', { state })); });
  await arrive('/tickets');

  expectTheSameShell(shell, 'reader of /office');
  expect(screen.queryByRole('status')).toBeNull();
  expect(visible(/secret of \/people/)).toBe(true);
});

it('stays in the shell when a second click goes back to the prefix it came from', async () => {
  const { shell, go, arrive } = await start(siblings, '/tickets');
  await go('/people');
  await go('/tickets/new');
  expectTheSameShell(shell, 'reader of /desk');
  expect(screen.getByRole('status').textContent).toContain('/desk/tickets/new');

  await arrive('/tickets/new');
  expectTheSameShell(shell, 'reader of /desk');
  expect(visible(/New ticket/)).toBe(true);
});

it('takes the layout the server sends ahead of the page in place of the old shell, with its own data', async () => {
  const { shell, go, respond, payload } = await start(siblings, '/tickets');
  await go('/people');
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({ start(controller) { stream = controller; } });
  const send = (line: unknown) => act(async () => stream.enqueue(new TextEncoder().encode(`${JSON.stringify(line)}\n`)));
  await respond(new Response(body, { headers: { 'Content-Type': 'application/x-ndjson' } }));
  expectTheSameShell(shell, 'reader of /desk');

  const page = payload('/people');
  await send({ ...page, kind: 'layout' });
  const early = currentShell();
  expect(early).not.toBe(shell);
  expect(within(early).getByText('reader of /office')).toBeTruthy();
  expect(within(early).getByRole('status').textContent).toBe('/office/people /people people /desk/tickets /office/people');
  expect(visible(/secret of/)).toBe(false);

  fireEvent.click(within(early).getByRole('button'));
  await send(page);
  expect(currentShell()).toBe(early);
  expect(within(early).getByRole('button').textContent).toBe('1');
  expect(visible(/secret of \/people/)).toBe(true);
});

it('puts the old shell back around the loading screen when the server redirects after its layouts', async () => {
  const { shell, go, respond, payload } = await start(siblings, '/tickets');
  await go('/people');
  const page = payload('/people');
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({ start(controller) { stream = controller; } });
  const send = (line: unknown) => act(async () => stream.enqueue(new TextEncoder().encode(`${JSON.stringify(line)}\n`)));
  await respond(new Response(body, { headers: { 'Content-Type': 'application/x-ndjson' } }));
  await send({ ...page, kind: 'layout' });
  expect(currentShell()).not.toBe(shell);

  await send({ kind: 'redirect', location: '/desk/tickets/new', version: '1' });
  expectTheSameShell(shell, 'reader of /desk');
  expect(screen.queryByText('reader of /office')).toBeNull();
  expect(within(shell).getByRole('status')).toBeTruthy();
});

it('waits for a layout in place of each one on screen before it takes those the server sends ahead', async () => {
  const Frame = ({ children }: { children?: ReactNode }) => <div data-testid="frame">{children}</div>;
  const { shell, go, respond, payload } = await start(siblings, '/tickets', { frame: Frame });
  await go('/people');
  expectTheSameShell(shell, 'reader of /desk');
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({ start(controller) { stream = controller; } });
  const send = (line: unknown) => act(async () => stream.enqueue(new TextEncoder().encode(`${JSON.stringify(line)}\n`)));
  await respond(new Response(body, { headers: { 'Content-Type': 'application/x-ndjson' } }));

  const page = payload('/people');
  await send({ ...page, kind: 'layout', segments: page.segments.slice(0, 2) });
  expectTheSameShell(shell, 'reader of /desk');
  await send({ ...page, kind: 'layout' });
  expect(currentShell()).not.toBe(shell);
  expect(screen.getAllByTestId('frame').at(-1)!.contains(currentShell())).toBe(true);
  expect(within(currentShell()).getByText('reader of /office')).toBeTruthy();
});

it('leaves the shell for the loading screen alone where the app has a layout of its own around one prefix', async () => {
  const Staff = ({ children }: { children?: ReactNode }) => <div data-testid="staff">{children}</div>;
  const { shell, go, arrive } = await start(siblings, '/tickets', { appFiles: { '/app/office/layout.tsx': Staff } });

  await go('/people');
  expect(screen.queryByRole('region', { name: 'shell' })).toBeNull();
  expect(screen.getByRole('status').textContent).toContain('/office/people /people');
  expect(screen.getByRole('main').contains(screen.getByRole('status'))).toBe(true);

  await arrive('/people');
  expect(screen.getByTestId('staff').contains(currentShell())).toBe(true);
  expect(currentShell()).not.toBe(shell);
});
