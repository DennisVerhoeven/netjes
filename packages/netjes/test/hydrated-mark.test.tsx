import { type ComponentProps, type ReactNode, StrictMode, Suspense, use, useEffect, useLayoutEffect } from 'react';
import { type Root, hydrateRoot } from 'react-dom/client';
import { renderToString } from 'react-dom/server';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ActionClient } from '../src/actions.tsx';
import { createModuleLoader } from '../src/modules.ts';
import type { PagePayload } from '../src/payload.ts';
import { RouterProvider } from '../src/router.tsx';

// The router puts a mark on <html> once it runs in the document. These tests hydrate a page the way the browser does:
// outside act(), on React's own scheduler, which commits the page in one task and runs its effects (useEffect) in a
// later one (before-ready.test.tsx has the clicks that come in between).

const MARK = vi.hoisted(() => 'data-netjes-hydrated');

/** Whether `<html>` had the mark each time a router registered as the action client. */
const markedAtRegistration = vi.hoisted((): boolean[] => []);

vi.mock('../src/actions.tsx', async (importOriginal) => {
  const actions = await importOriginal<typeof import('../src/actions.tsx')>();
  return {
    ...actions,
    setActionClient(next: ActionClient | null) {
      if (next) markedAtRegistration.push(document.documentElement.hasAttribute(MARK));
      return actions.setActionClient(next);
    },
  };
});

/** Runs in the commit that hydrates the page, before React runs any effect. */
let onCommit: () => void = () => {};

function Page() {
  useLayoutEffect(() => onCommit(), []);
  return <h1>Hello</h1>;
}

const modules = { '/app/page.tsx': async () => ({ default: Page }) };

/** Whether `<html>` had the mark when the effects of each part of the page ran, in their order. */
const markedAtEffect: [string, boolean][] = [];

function useNoted(name: string) {
  useEffect(() => void markedAtEffect.push([name, document.documentElement.hasAttribute(MARK)]), [name]);
}

function Listening() {
  useNoted('page');
  return <h1>Hello</h1>;
}

function Layout({ children }: { children: ReactNode }) {
  useNoted('layout');
  return <main>{children}</main>;
}

const never = new Promise<never>(() => {});
const inTheBrowser = () => typeof document !== 'undefined';

/** An app with a loading.tsx somewhere, for which React hydrates the page and each layout in passes of their own. */
const withLoading = { '/app/reports/loading.tsx': async () => ({ default: () => <p>Loading</p> }) };

const first: PagePayload = { kind: 'page', route: '/', page: 'app/page.tsx', segments: [], props: {}, params: {}, shared: null, status: 200, url: '/', version: 'v1' };

let root: Root | undefined;
let container: HTMLElement | undefined;
let actEnvironment: unknown;
const globals = globalThis as { IS_REACT_ACT_ENVIRONMENT?: unknown };

beforeEach(() => {
  actEnvironment = globals.IS_REACT_ACT_ENVIRONMENT;
  globals.IS_REACT_ACT_ENVIRONMENT = false;
  markedAtRegistration.length = 0;
  markedAtEffect.length = 0;
});

afterEach(() => {
  root?.unmount();
  container?.remove();
  root = container = undefined;
  onCommit = () => {};
  document.documentElement.removeAttribute(MARK);
  vi.restoreAllMocks();
  globals.IS_REACT_ACT_ENVIRONMENT = actEnvironment;
});

/** Renders the page to HTML as the server would (with no document), then hydrates it, outside act(). */
async function hydrate(files: Parameters<typeof createModuleLoader>[0] = modules, segments: PagePayload['segments'] = [], options: Partial<ComponentProps<typeof RouterProvider>> = {}) {
  const loader = createModuleLoader(files);
  const initial: PagePayload = { ...first, segments };
  const initialModules = await loader.loadRoute(initial);
  const app = <RouterProvider initial={initial} initialModules={initialModules} loader={loader} errorPage={null} {...options} />;
  const browserDocument = globalThis.document;
  vi.stubGlobal('document', undefined);
  let html: string;
  try {
    html = renderToString(app);
  } finally {
    vi.stubGlobal('document', browserDocument);
    vi.unstubAllGlobals();
  }
  container = document.createElement('div');
  container.innerHTML = html;
  document.body.append(container);
  window.history.replaceState(null, '', initial.url);
  root = hydrateRoot(container, app);
}

const marked = () => document.documentElement.getAttribute(MARK);

describe('the hydrated mark on <html>', () => {
  it("does not mark <html> in the commit that hydrates the page, only once the router's effects have run", async () => {
    // A microtask queued in the commit runs before React's next task, where the effects run.
    const inTheCommit: boolean[] = [];
    onCommit = () => queueMicrotask(() => inTheCommit.push(document.documentElement.hasAttribute(MARK)));

    await hydrate();

    await vi.waitFor(() => expect(inTheCommit).toHaveLength(1));
    expect(inTheCommit).toEqual([false]);
    await vi.waitFor(() => expect(marked()).toBe(''));
  });

  it('sets the mark only after the router has registered as the action client', async () => {
    await hydrate();

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtRegistration).toEqual([false]);
  });

  it('comes after the effects of the page and its layouts in an app with a loading.tsx', async () => {
    await hydrate({ ...withLoading, '/app/page.tsx': async () => ({ default: Listening }), '/app/layout.tsx': async () => ({ default: Layout }) }, [{ id: 'app', layout: 'app/layout.tsx' }]);

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect).toEqual([['layout', false], ['page', false]]);
    expect(markedAtRegistration).toEqual([false]);
  });

  it('does not wait for a page inside a loading.tsx that is still waiting for its data', async () => {
    const Waiting = () => (inTheBrowser() ? use(never) : <h1>Hello</h1>);
    await hydrate(
      { '/app/page.tsx': async () => ({ default: Waiting }), '/app/layout.tsx': async () => ({ default: Layout }), '/app/loading.tsx': withLoading['/app/reports/loading.tsx'] },
      [{ id: 'app', layout: 'app/layout.tsx', loading: 'app/loading.tsx' }],
    );

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect).toEqual([['layout', false]]);
    // React keeps the server's HTML on screen while the page waits.
    expect(container?.textContent).toBe('Hello');
  });

  it.each([
    ['the error.tsx next to it', { error: 'app/error.tsx' }, 'Broken'],
    ['the built-in error page', {}, '500'],
  ])('comes when the page throws as it hydrates and %s takes its place', async (_, files, text) => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    const Throwing = () => {
      if (inTheBrowser()) throw new Error('only in the browser');
      return <h1>Hello</h1>;
    };
    const Broken = () => {
      useNoted('error page');
      return <p>Broken</p>;
    };
    await hydrate(
      { ...withLoading, '/app/page.tsx': async () => ({ default: Throwing }), '/app/layout.tsx': async () => ({ default: Layout }), '/app/error.tsx': async () => ({ default: Broken }) },
      [{ id: 'app', layout: 'app/layout.tsx', ...files }],
    );

    await vi.waitFor(() => expect(container?.textContent).toContain(text));
    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect.filter(([, early]) => early)).toEqual([]);
  });

  it('comes for a layout that shows something else than its children', async () => {
    const Closed = () => {
      useNoted('layout');
      return <p>Closed</p>;
    };
    await hydrate({ ...withLoading, '/app/page.tsx': async () => ({ default: Listening }), '/app/layout.tsx': async () => ({ default: Closed }) }, [{ id: 'app', layout: 'app/layout.tsx' }]);

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect).toEqual([['layout', false]]);
  });

  it("does not wait for a page inside a layout's own Suspense", async () => {
    const Streaming = ({ children }: { children: ReactNode }) => {
      useNoted('layout');
      return <Suspense fallback={<p>Loading</p>}>{children}</Suspense>;
    };
    const Waiting = () => (inTheBrowser() ? use(never) : <h1>Hello</h1>);
    await hydrate({ ...withLoading, '/app/page.tsx': async () => ({ default: Waiting }), '/app/layout.tsx': async () => ({ default: Streaming }) }, [{ id: 'app', layout: 'app/layout.tsx' }]);

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect).toEqual([['layout', false]]);
  });

  it("does not wait for a page inside the shell's own Suspense", async () => {
    const Waiting = ({ children }: { children: ReactNode }) => (inTheBrowser() ? use(never) : children);
    const shell = ({ children }: { children: ReactNode }) => <Suspense><Waiting>{children}</Waiting></Suspense>;
    await hydrate({ ...withLoading, '/app/page.tsx': async () => ({ default: Listening }) }, [], { shell });

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect).toEqual([]);
  });

  it('comes once the page has hydrated under StrictMode, where React runs effects twice', async () => {
    const shell = ({ children }: { children: ReactNode }) => <StrictMode>{children}</StrictMode>;
    await hydrate({ ...withLoading, '/app/page.tsx': async () => ({ default: Listening }), '/app/layout.tsx': async () => ({ default: Layout }) }, [{ id: 'app', layout: 'app/layout.tsx' }], { shell });

    await vi.waitFor(() => expect(marked()).toBe(''));
    expect(markedAtEffect.map(([name]) => name)).toContain('page');
    expect(markedAtEffect.find(([name]) => name === 'page')).toEqual(['page', false]);
  });

  it('takes the mark off when the router unmounts', async () => {
    await hydrate();
    await vi.waitFor(() => expect(marked()).toBe(''));

    root?.unmount();
    root = undefined;

    expect(marked()).toBeNull();
  });
});
