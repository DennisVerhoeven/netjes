import { Activity, Component, type ReactElement, type ReactNode, type RefObject, Suspense, createContext, use, useEffect, useLayoutEffect, useRef } from 'react';
import { withheldError } from './errors.ts';
import { HeadContext, HeadTags, type FileMetadata, type Metadata, metadataWithFiles, resolveMetadata, resolveViewport, warnOnce } from './metadata.tsx';
import type { ErrorPageProps, LoadedSegment, RouteModules } from './modules.ts';
import type { PageKind, PagePayload, Params, SegmentRef } from './payload.ts';
import { folderOf } from './segments.ts';

export type { ErrorPageProps } from './modules.ts';

type WriteValue = (name: string, compute: (values: Readonly<Record<string, unknown>>) => unknown) => void;

export const ViewContext = createContext<{ payload: PagePayload; url: URL } | null>(null);
export const DestinationContext = createContext<Preview | null>(null);

/**
 * Tells the router that a part of the page is still to hydrate, and gives back the call that says it has. React hydrates
 * each Activity in a pass of its own, after the effects of what is around it, the router's included.
 */
export const HydratingContext = createContext<() => Done>(() => () => {});

/** Says that a part has hydrated, or that it was removed before it had, when an error page took its place. */
type Done = (removed?: boolean) => void;

/** Counts this component's content as a part in the commit that shows it, so before the router's effects. */
function usePart(): RefObject<Done | null> {
  const hydrating = use(HydratingContext);
  const done = useRef<Done | null>(null);
  useLayoutEffect(() => {
    const part = hydrating();
    done.current = part;
    return () => part(true);
  }, [hydrating]);
  return done;
}

/** What shows in place of content that threw: a part until its own effects have run. */
function Replacement({ children }: { children: ReactNode }): ReactNode {
  return <Hydrated done={usePart()}>{children}</Hydrated>;
}

/** The content of a part. In an Activity its effect runs in the pass that hydrates it, after those of the content. */
function Hydrated({ done, children }: { done: RefObject<Done | null>; children: ReactNode }): ReactNode {
  useEffect(() => done.current?.(), [done]);
  return children;
}

export type Preview = {
  mounts?: PagePayload['mounts'];
  placements?: PagePayload['placements'];
  write: WriteValue;
  url: URL;
  values: Readonly<Record<string, unknown>>;
  early?: { context: Pick<PagePayload, 'locale' | 'mounts' | 'placements'>; modules: RouteModules; segments: SegmentRef[]; params: Params; key: string; page: string };
  Loading: import("react").ComponentType;
} & KeptLayouts;

/** What stays on screen around a page that loads, as {@link keptLayouts} finds it. */
type KeptLayouts = {
  /** The segments on screen that stay around the loading screen. The content below them is hidden. */
  depth: number;
  /** Those the page that loads has too. Its own layouts, which the server can send ahead of it, take the place of the rest. */
  shared: number;
  /** How many of its segments the server has sent once it has a layout for each one on screen. */
  complete: number;
  /** The URL depth of its innermost layout among them, where one on screen is at another prefix. */
  layoutDepth?: number | undefined;
};

/**
 * Which segments on screen stay around a page that loads, and the loading file that shows inside them; undefined when none
 * does. The segments both pages have stay. A page package's layout can be at two prefixes: one file in two folders, and so
 * two segments. The one on screen then stands in for the other, with what it has, until the page is there.
 */
export function keptLayouts(screen: readonly SegmentRef[], next: readonly SegmentRef[]): (KeptLayouts & { loading: string }) | undefined {
  const loadingBelow = (segments: number) => next.slice(segments).find((s) => s.loading)?.loading ?? next[segments - 1]?.loading;
  const draws = (segments: readonly SegmentRef[], from: number) => segments.findIndex((s, i) => i >= from && Boolean(s.layout ?? s.template));
  let shared = 0;
  while (shared < screen.length && screen[shared]?.id === next[shared]?.id) shared++;
  let [depth, reached] = [shared, shared];
  for (;;) {
    const [one, other] = [draws(screen, depth), draws(next, reached)];
    const [left, right] = [screen[one], next[other]];
    if (!left || !right || left.layout !== right.layout || left.template !== right.template) break;
    [depth, reached] = [one + 1, other + 1];
  }
  const inside = depth > shared ? loadingBelow(reached) : undefined;
  if (inside) return { loading: inside, depth, shared, complete: reached, layoutDepth: next.slice(0, reached).findLast((s) => s.layout)?.depth };
  const loading = loadingBelow(shared);
  return loading ? { loading, depth: shared, shared, complete: shared + 1 } : undefined;
}

function layer(child: ReactElement, preview: Preview | null | undefined, depth: number, id = ''): ReactElement {
  if (preview === undefined) return child;
  const active = depth === (preview?.early ? preview.shared : preview?.depth);
  const early = active && preview?.early;
  let branch = active && preview && <div data-netjes-loading="" aria-busy="true" tabIndex={-1}><preview.Loading /></div>;
  if (branch && !early && preview?.layoutDepth !== undefined) branch = <LayoutDepthContext value={preview.layoutDepth}>{branch}</LayoutDepthContext>;
  const next = early && branch ? wrap(branch, early.modules, early.segments, early.params, early.key, null, true) : branch;
  return <>
    <Branch key={id} hidden={active}>{child}</Branch>
    {early ? <Branch key={early.segments[0]!.id} preview={preview}>{next}</Branch> :
      next && <ErrorBoundary resetKey={preview} fallback={() => null}><PreviewContext preview={preview}>{next}</PreviewContext></ErrorBoundary>}
  </>;
}

// The address is known before any layout arrives. Only the server can supply route data.
export function PreviewContext({ children, preview }: { children: ReactNode; preview: Preview | null | undefined }) {
  const parent = use(ViewContext);
  return <DestinationContext value={preview ?? null}>
    <ViewContext value={preview && parent ? previewView(preview, parent.payload) : parent}>{children}</ViewContext>
  </DestinationContext>;
}

function previewView(preview: Preview, parent: PagePayload) {
  const { url, early } = preview;
  const { shared, version, basePath } = parent;
  const payload: PagePayload = {
    kind: 'page', route: null, page: early?.page ?? null, url: url.pathname + url.search,
    version, basePath: basePath ?? '', shared, props: {}, status: 200,
    params: early?.params ?? {}, segments: early?.segments ?? [],
    ...(preview.mounts ? { mounts: preview.mounts } : {}), ...(preview.placements ? { placements: preview.placements } : {}), ...early?.context,
  };
  return { url, payload };
}

// Keep the same component and context provider when a speculative layout becomes permanent.
function Branch({ children, hidden, preview }: { children: ReactNode; hidden?: boolean; preview?: Preview }) {
  const early = preview?.early;
  const done = usePart();
  return <Activity mode={hidden ? 'hidden' : 'visible'}>
    <Hydrated done={done}>
      <PreviewContext preview={preview}>
        <ErrorBoundary resetKey={early} fallback={error => {
          if (early) return null;
          throw error;
        }}>{children}</ErrorBoundary>
      </PreviewContext>
    </Hydrated>
  </Activity>;
}

type RouteTreeProps = {
  preview?: Preview | null | undefined;
  modules: RouteModules;
  /** The payload's segments, for their loader props; matched to `modules.segments` by position. */
  segments?: readonly SegmentRef[];
  props: Record<string, unknown>;
  params: Params;
  status: number;
  pageKind?: PageKind | undefined;
  /** Remounts the page and templates (not layouts) when it changes, so page state does not leak between URLs. */
  pageKey: string;
  /** What `reset` does on an error page the server chose: load the page again. */
  retry?: () => void;
  /** The error an error page (`pageKind` error) gets in place of the one the server's props describe: one caught here. */
  error?: ErrorPageProps['error'];
  /** Metadata from the C# loader. */
  metadata?: Metadata | undefined;
  fileMetadata?: readonly FileMetadata[] | undefined;
  localeAlternates?: Record<string, string> | undefined;
};

/** How many URL segments the layout rendering here covers: what useSelectedLayoutSegment(s) count from. */
export const LayoutDepthContext = createContext(0);

/**
 * URL depth of a segment folder when the server did not send it (special pages): its folders after the router root,
 * route groups not counted.
 */
function depthOf(segmentId: string): number {
  return folderOf(segmentId).split('/').slice(1).filter((folder) => !(folder.startsWith('(') && folder.endsWith(')'))).length;
}

type BoundaryProps = { resetKey: unknown; fallback: (error: unknown, reset: () => void) => ReactNode; children: ReactNode };

/** Catches render errors below it; resets when `resetKey` changes (a navigation) or `reset` is called. */
export class ErrorBoundary extends Component<BoundaryProps, { error: unknown; failed: boolean }> {
  override state = { error: null as unknown, failed: false };

  static getDerivedStateFromError(error: unknown) {
    return { error, failed: true };
  }

  override componentDidUpdate(previous: BoundaryProps) {
    if (previous.resetKey !== this.props.resetKey && this.state.failed) this.setState({ error: null, failed: false });
  }

  private readonly reset = () => this.setState({ error: null, failed: false });

  override render() {
    return this.state.failed ? <Replacement>{this.props.fallback(this.state.error, this.reset)}</Replacement> : this.props.children;
  }
}

/** What a boundary caught, as the Error `error.tsx` gets: an Error as it is, a string as its message, else a stand-in. */
export function asError(error: unknown): ErrorPageProps['error'] {
  if (error instanceof Error) return error;
  return typeof error === 'string' ? new Error(error) : withheldError();
}

/**
 * The error the server reported (props of the error page it rendered), as an Error for `error.tsx`: marked withheld
 * when the server says its message stands in for the exception's, and with the server's stack or none, never the
 * stack of the code here that built it.
 */
function serverError(props: Record<string, unknown>): ErrorPageProps['error'] {
  const error: ErrorPageProps['error'] = new Error(typeof props.message === 'string' ? props.message : 'Something went wrong');
  if (typeof props.status === 'number') error.status = props.status;
  if (props.withheld === true) error.withheld = true;
  // Defined rather than assigned, as an own property: Firefox keeps the stack in an accessor on Error.prototype.
  Object.defineProperty(error, 'stack', { value: typeof props.stack === 'string' ? props.stack : undefined, writable: true, configurable: true });
  return error;
}

function wrap(element: ReactElement, modules: RouteModules, segments: readonly SegmentRef[], params: Params,
  pageKey: string, preview?: Preview | null, partial = false): ReactElement {
  element = layer(element, preview, modules.segments.length);
  for (let i = modules.segments.length - 1; i >= 0; i--) {
    const { Layout, Template, Loading, Error: SegmentError, slots } = modules.segments[i]!;
    if (Loading) element = <Suspense fallback={<Loading />}>{element}</Suspense>;
    if (SegmentError) {
      const inner = element;
      element = (
        <ErrorBoundary resetKey={pageKey} fallback={(error, reset) => <SegmentError error={asError(error)} reset={reset} />}>
          {inner}
        </ErrorBoundary>
      );
    }
    if (Template) element = <Template key={pageKey}>{element}</Template>;
    if (Layout) {
      element = (
        // By its folder: a page package's layout at its other prefix is the same component, and starts anew there.
        <LayoutDepthContext key={modules.segments[i]!.id} value={segments[i]?.depth ?? depthOf(modules.segments[i]!.id)}>
          <Layout {...segments[i]?.props} {...slotElements(slots, params, segments[i]?.slotParams)} params={params}>
            {element}
          </Layout>
        </LayoutDepthContext>
      );
    }
    if (i !== 0 || !partial) element = layer(element, preview, i, modules.segments[i]!.id);
  }
  return element;
}

/**
 * The page wrapped in its segments, outermost first. Per segment, as in the Next.js App Router:
 * layout > template > error boundary > Suspense (loading) > the next segment or the page. Layouts keep their state
 * while the page underneath changes; templates remount.
 */
export function RouteTree({ preview, modules, segments = [], props, params, status, pageKind, pageKey, retry, metadata, fileMetadata, localeAlternates, error }: RouteTreeProps): ReactElement {
  const Page = modules.page;
  const pageProps = pageKind === 'error' ? { ...props, error: error ?? serverError(props), reset: retry ?? (() => {}) } : props;
  let element: ReactElement = Page ? <Page key={pageKey} {...pageProps} /> : <BuiltInPage key={pageKey} status={status} props={props} />;
  element = wrap(element, modules, segments, params, pageKey, preview);
  const head = use(HeadContext);
  const layoutsMetadata = metadataWithFiles(modules.segments, fileMetadata);
  const hasMetadata = layoutsMetadata.some(Boolean) || Boolean(modules.pageMetadata) || Boolean(metadata) || Boolean(localeAlternates);
  const resolved = hasMetadata
    ? resolveMetadata(layoutsMetadata, modules.pageMetadata, metadata, { siteUrl: head.siteUrl, basePath: head.basePath, localeAlternates })
    : undefined;
  if (resolved?.icons && head.iconFiles) {
    warnOnce(
      'icons-and-files',
      'netjes: metadata.icons sets icon links, and the app has icon files at the root of app/ as well, so the head links both. Use one or the other.',
    );
  }
  // Always the head (every document has exactly one viewport tag, which the document itself no longer writes), and one
  // shape for every page: the layouts stay at the same place in the tree, so React keeps them mounted between pages.
  return (
    <>
      <HeadTags viewport={resolveViewport(modules.segments.map((segment) => segment.viewport), modules.pageViewport)} metadata={resolved} head={head} />
      {element}
    </>
  );
}

/**
 * Parallel routes: each slot as a prop of its layout, named like the folder without the @ (null renders nothing).
 * Each slot's element gets the slot page's own params when the server sent them (else the page's).
 */
function slotElements(slots: LoadedSegment['slots'], params: Params, slotParams: Record<string, Params> | undefined): Record<string, ReactElement | null> {
  if (!slots) return {};
  return Object.fromEntries(Object.entries(slots).map(([name, Slot]) => [name, Slot ? <Slot params={slotParams?.[name] ?? params} /> : null]));
}

/** Shown for 404s and errors when the app has no not-found or error page of its own. */
export function BuiltInPage({ status, props }: { status: number; props: Record<string, unknown> }) {
  const notFound = status === 404;
  const title = notFound ? 'This page could not be found' : 'Something went wrong';
  const message = !notFound && typeof props.message === 'string' ? props.message : null;
  const stack = !notFound && typeof props.stack === 'string' ? props.stack : null;
  return (
    <main style={{ fontFamily: 'system-ui, sans-serif', maxWidth: '42rem', margin: '12vh auto', padding: '0 1.5rem', lineHeight: 1.5 }}>
      <title>{`${status} · ${title}`}</title>
      <p style={{ fontSize: '3.5rem', fontWeight: 700, margin: 0 }}>{status}</p>
      <h1 style={{ fontSize: '1.5rem', margin: '0.25rem 0 1rem' }}>{title}</h1>
      {/* A message can take several lines, such as a compiler's code frame in development. */}
      {message && <p style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{message}</p>}
      {stack && <pre style={{ whiteSpace: 'pre-wrap', fontSize: '0.8rem', background: '#f4f4f5', padding: '1rem', borderRadius: 8 }}>{stack}</pre>}
      <p>
        <a href="/">Go to the home page</a>
      </p>
    </main>
  );
}
