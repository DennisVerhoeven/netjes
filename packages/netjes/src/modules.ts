import { guessSegments } from './route-guess.ts';
import type { ComponentType, ReactNode } from 'react';
import type { Metadata, Viewport } from './metadata.tsx';
import type { Params, SegmentRef } from './payload.ts';

export type PageComponent = ComponentType<Record<string, unknown>>;
/** The props every layout gets: its `children` and the route `params`. The loader's props and parallel route slots arrive as further props. */
export type LayoutProps = { children: ReactNode; params: Params };
export type LayoutComponent = ComponentType<LayoutProps & Record<string, unknown>>;
/**
 * The props of an `error.tsx`: what was thrown, and a way to try again.
 *
 * - `error.status` is the HTTP status of a server answer behind the error: the status of the error page the server
 *   rendered, or of a server action call that failed. An error thrown in the browser has none.
 * - `error.withheld` is true when the message is Netjes's stand-in for one it does not show: the server's reason
 *   phrase for an exception while error details are off, "Something went wrong" for a `Page.Defer` failure the server
 *   withheld or a thrown value that has no message, or Netjes's own text for a server action whose answer had no
 *   message. Render `error.message` only when `!error.withheld`.
 * - `error.stack` is the server's stack when error details are on, and undefined for a server error sent without one.
 * - `reset()` renders the segment again after an error a segment's boundary caught. On an error page the server
 *   rendered it loads the page from the server again (`router.refresh()`), and on the page the router's own boundary
 *   shows it does nothing: offer a link or a full reload there.
 */
export type ErrorPageProps = { error: Error & { status?: number; withheld?: boolean }; reset: () => void };

export type LoadedSegment = {
  id: string;
  /** The layout's `export const metadata`. */
  metadata?: Metadata;
  /** The layout's `export const viewport`. */
  viewport?: Viewport;
  Layout?: LayoutComponent;
  Template?: ComponentType<{ children: ReactNode }>;
  Loading?: ComponentType;
  Error?: ComponentType<ErrorPageProps>;
  /** Parallel routes: what each slot renders (null when it renders nothing for this page). */
  slots?: Record<string, ComponentType<{ params: Params }> | null>;
};

/** What `import.meta.glob` produces: root-relative paths (`/app/x/page.tsx`) to lazy imports. */
export type ModuleMap = Record<string, () => Promise<unknown>>;

export type RouteModules = { page: PageComponent | null; segments: LoadedSegment[]; pageMetadata?: Metadata; pageViewport?: Viewport };

export type ModuleLoader = {
  readonly hasLoading?: boolean;
  guess?(url: URL, payload: import('./payload.ts').PagePayload): ReturnType<typeof guessSegments>;
  load(file: string): Promise<ComponentType<never>>;
  /** A loaded module's `export const metadata`, if any. */
  metadataOf(file: string): Metadata | undefined;
  /** A loaded module's `export const viewport`, if any. */
  viewportOf(file: string): Viewport | undefined;
  loadRoute(route: { page: string | null; segments: readonly SegmentRef[] }): Promise<RouteModules>;
};

/** The server knows a page this client build does not: the app was redeployed or a page was just added. */
export class MissingModuleError extends Error {
  override name = 'MissingModuleError';
  readonly file: string;
  constructor(file: string) {
    super(`netjes: no module for ${file} in this build`);
    this.file = file;
  }
}

/**
 * A module's import failed in the browser: the network dropped the request, a deploy removed its chunk, or the module
 * threw while it ran. The browser's own error is its `cause`, and its message is in this one's: for a chunk that did
 * not load, that names only the chunk.
 */
export class ModuleLoadError extends Error {
  override name = 'ModuleLoadError';
  readonly file: string;
  constructor(file: string, cause: unknown) {
    super(`netjes: ${file} could not be loaded (${cause instanceof Error ? cause.message : String(cause)})`, { cause });
    this.file = file;
  }
}

export type ModuleLoaderOptions = {
  appDir?: string;
  localeParameter?: string;
  /** Accepted language prefixes when the first (default) language can omit its prefix. */
  unprefixedLocales?: string[];
  mountFolders?: Record<string, string>;
  placementFolders?: Record<string, string>;
  packages?: readonly { name: string; pages: string }[];
  /**
   * Reject a failed import with a {@link ModuleLoadError} that names the app's file. The client entry turns it on. The
   * server leaves it off: an import that fails there is the app's code (a syntax error, a bad import, a module that
   * needs the browser), and its own message and stack are what the sidecar logs and the development error page shows.
   */
  nameFailedImports?: boolean;
};

function isComponent(value: unknown): value is ComponentType<never> {
  // Function components, classes, and the objects returned by memo/forwardRef/lazy.
  return typeof value === 'function' || (typeof value === 'object' && value !== null && '$$typeof' in value);
}

export function createModuleLoader(modules: ModuleMap, options: ModuleLoaderOptions = {}): ModuleLoader {
  const cache = new Map<string, Promise<ComponentType<never>>>();
  const metadata = new Map<string, Metadata>();
  const viewports = new Map<string, Viewport>();

  function load(file: string): Promise<ComponentType<never>> {
    const cached = cache.get(file);
    if (cached) return cached;
    const importer = modules[`/${file}`];
    if (!importer) return Promise.reject(new MissingModuleError(file));
    const loading = importer().then(
      (module) => {
        const component = typeof module === 'object' && module !== null && 'default' in module ? module.default : undefined;
        if (!isComponent(component)) throw new Error(`netjes: ${file} must have a default export that is a React component`);
        const exported = (module as { metadata?: unknown }).metadata;
        if (typeof exported === 'object' && exported !== null) metadata.set(file, exported as Metadata);
        const viewport = (module as { viewport?: unknown }).viewport;
        if (typeof viewport === 'object' && viewport !== null) viewports.set(file, viewport as Viewport);
        return component;
      },
      (error: unknown) => {
        throw options.nameFailedImports ? new ModuleLoadError(file, error) : error;
      },
    );
    cache.set(file, loading);
    loading.catch(() => cache.delete(file));
    return loading;
  }

  let files: string[] | undefined;
  let hasLoading: boolean | undefined;
  return {
    get hasLoading() {
      return hasLoading ??= (files ??= Object.keys(modules)).some(file => /\/loading\.(tsx|jsx)$/.test(file));
    },
    guess: (url, payload) => guessSegments(url, files ??= Object.keys(modules), { ...payload, ...options }),
    load,
    metadataOf: (file) => metadata.get(file),
    viewportOf: (file) => viewports.get(file),
    async loadRoute(route) {
      const optional = (file: string | undefined) => (file ? load(file) : Promise.resolve(undefined));
      const [page, segments] = await Promise.all([
        route.page ? load(route.page) : null,
        Promise.all(
          route.segments.map(async (segment) => {
            const [Layout, Template, Loading, Error] = await Promise.all(
              [segment.layout, segment.template, segment.loading, segment.error].map(optional),
            );
            const loaded: LoadedSegment = { id: segment.id };
            if (segment.slots) {
              const entries = await Promise.all(
                Object.entries(segment.slots).map(async ([name, file]) => [name, file ? await load(file) : null] as const),
              );
              loaded.slots = Object.fromEntries(entries) as NonNullable<LoadedSegment['slots']>;
            }
            const layoutMetadata = segment.layout ? metadata.get(segment.layout) : undefined;
            if (layoutMetadata) loaded.metadata = layoutMetadata;
            const layoutViewport = segment.layout ? viewports.get(segment.layout) : undefined;
            if (layoutViewport) loaded.viewport = layoutViewport;
            if (Layout) loaded.Layout = Layout as LayoutComponent;
            if (Template) loaded.Template = Template as LoadedSegment['Template'] & object;
            if (Loading) loaded.Loading = Loading as ComponentType;
            if (Error) loaded.Error = Error as ComponentType<ErrorPageProps>;
            return loaded;
          }),
        ),
      ]);
      const pageMetadata = route.page ? metadata.get(route.page) : undefined;
      const pageViewport = route.page ? viewports.get(route.page) : undefined;
      return {
        page: (page ?? null) as PageComponent | null,
        segments,
        ...(pageMetadata ? { pageMetadata } : {}),
        ...(pageViewport ? { pageViewport } : {}),
      };
    },
  };
}
