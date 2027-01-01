import type { DocumentHead, InitialPayload, PageKind, Params, Placement, SegmentRef } from './payload.ts';
import { comparable, holds, type PlacedPaths } from './placement.ts';

/** What `renderDocument` renders a page with: what the server would send with it. */
export type RenderDocumentOptions = {
  /** The page's props, as its C# loader sends them. A Promise anywhere in them is a `Page.Defer` value. */
  props?: Record<string, unknown>;
  /** The route values, as `useParams()` returns them: a string per segment, an array per catch-all. Default none. */
  params?: Params;
  /** The page's URL, its path and query. Default `/`. */
  url?: string;
  /**
   * The props of each layout's C# layout loader, by the layout's file, such as `app/blog/layout.tsx`. A Promise in
   * them is a `Page.Defer` value. A layout that is not named here gets none.
   */
  layouts?: Record<string, Record<string, unknown>>;
  /** What the server sends as the shared props (`UseSharedProps`). Default `null`. */
  shared?: unknown;
  /**
   * The page's status. Default 200, or the status the server gives the file: 404 for a not-found file, 403 for a
   * forbidden one, 401 for an unauthorized one and 500 for an error or global-error one.
   */
  status?: number;
  /** A Content-Security-Policy nonce, which goes on every script and stylesheet, as for a policy with `{nonce}`. */
  nonce?: string;
  /** The `lang` of `<html>`. Default `en`, as `NetjesOptions.Lang`. */
  lang?: string;
  /** What `usePublicConfig()` reads, as the `Netjes:PublicConfig` section. */
  publicConfig?: Record<string, unknown>;
  /**
   * The page packages the app mounts, by npm name, each at its prefix as `MapPagePackage` takes it:
   * `{ '@acme/help-center': '/(marketing)/help' }`. Their files in the pages map go into the app's folders under the
   * prefix, so an app page in a package's folder renders inside the package's layouts, and the payload's `mounts` gives
   * each one's URL for the page's `params`. A package that `netjes({ packages })` does not list has its pages in `app`.
   */
  mounts?: Record<string, string>;
  /**
   * The second prefix of each package in `mounts` that has one, as `MapPagePackage` takes a `PagePackagePlacement`:
   * `{ '@acme/help-center': { prefix: '/(staff)/office', paths: ['/people'], except: ['/people/join'] } }`. A layout or a
   * not-found page around pages of both prefixes is at the one `url` is below.
   */
  placements?: Record<string, { prefix: string; paths: string[]; except?: string[] }>;
  /**
   * The page files, keyed `/app/...` as `import.meta.glob` keys them, and a page package's `/<npm name>/<its pages
   * folder>/...`. Default: the app's and the listed packages', from the `netjes()` plugin.
   */
  modules?: Record<string, () => Promise<unknown>>;
  /** Stops the render, which then rejects with the signal's reason: for a page that waits on a Promise that never settles. */
  signal?: AbortSignal;
  /**
   * The links to the app's metadata files (`favicon.ico`, `icon*`, `apple-icon*`, the manifest) the server would send,
   * which the document writes in its head. Default none.
   */
  head?: DocumentHead;
  /** The server's `NetjesOptions.SiteUrl`, the base relative metadata URLs resolve against. Default none. */
  siteUrl?: string;
};

/** The options {@link documentPayload} reads, with any Promise in the props already a placeholder. */
export type DocumentOptions = Omit<RenderDocumentOptions, 'modules' | 'signal'>;

/** The files renderDocument renders besides pages, with the kind and the status the server gives them. */
const BOUNDARIES = new Map<string, { kind: PageKind; status: number }>([
  ['not-found', { kind: 'notFound', status: 404 }],
  ['forbidden', { kind: 'forbidden', status: 403 }],
  ['unauthorized', { kind: 'unauthorized', status: 401 }],
  ['error', { kind: 'error', status: 500 }],
  ['global-error', { kind: 'error', status: 500 }],
]);

/** The files that make a folder a segment of the pages below it; the payload names the first four. */
const SEGMENT_FILES = ['layout', 'template', 'loading', 'error', 'not-found', 'forbidden', 'unauthorized'];

const PAGE_EXTENSION = /\.(?:tsx|jsx)$/i;
/**
 * Stands in a file's folders where those of a package's outer prefix part from those of its inner one, as in the server's
 * route table. No file's path has a folder of this name.
 */
const APART = '.';
/** A folder that is in no URL: a route group, and {@link APART}. */
export const isGroup = (folder: string) => folder === APART || (folder.length > 2 && folder.startsWith('(') && folder.endsWith(')'));
export const isSlot = (folder: string) => folder.length > 1 && folder.startsWith('@');
export const isPrivate = (folder: string) => folder.startsWith('_');
/** UTF-16 code unit order, as the server's ordinal order. */
const ordinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);

/** "a", "a and b", "a, b and c". */
function list(items: readonly string[]): string {
  return items.length < 2 ? (items[0] ?? '') : `${items.slice(0, -1).join(', ')} and ${items.at(-1) ?? ''}`;
}

/**
 * A page package mounted at a prefix: the prefix's folders below the app directory (`''` for `/`), its pages folder, and
 * the folders of its second prefix with the pages there.
 */
type Mount = { name: string; folder: string; pages: string; placement?: (PlacedPaths & { folder: string }) | undefined };

/**
 * A file of the pages map the server routes: its id, its path in the app directory (a package's under its mount), and
 * its source, `app` or the package's name. A layout around pages of both of a package's prefixes is there for each, and
 * the path of a file that is kept {@link APART} says so.
 */
type RoutedFile = { id: string; path: string; source: string };

const PREFIX_SEGMENT = /^(?:[\p{L}\p{N}._~-]+|\[[A-Za-z_][A-Za-z0-9_]*\]|\([\p{L}\p{N}_-]+\))$/u;

const refusedInPrefix = (folder: string) => folder === '.' || folder === '..' || isPrivate(folder) || !PREFIX_SEGMENT.test(folder);

/** A prefix's folders below the app directory; throws for a prefix MapPagePackage refuses. */
function foldersOf(prefix: string, what: string): string {
  const folders = prefix === '/' ? [] : prefix.split('/').slice(1);
  // A parameter used twice, in any case, as MapPagePackage refuses it.
  const parameters = folders.filter((folder) => folder.startsWith('[')).map((folder) => folder.toLowerCase());
  if (!prefix.startsWith('/') || folders.some(refusedInPrefix) || new Set(parameters).size < parameters.length) {
    throw new Error(
      `netjes: renderDocument cannot ${what} at '${prefix}': write the prefix as MapPagePackage takes it, ` +
        "such as '/help', '/(marketing)/help' or '/[tenant]/help'.",
    );
  }
  return folders.join('/');
}

/** The mounts of `options.mounts` and `options.placements`, with their pages folders from the plugin's list. */
function mountsOf({ mounts = {}, placements = {} }: DocumentOptions, packages: readonly { name: string; pages: string }[]): Mount[] {
  const unmounted = Object.keys(placements).find((name) => !Object.hasOwn(mounts, name));
  if (unmounted) {
    throw new Error(`netjes: renderDocument has a placement for '${unmounted}', which it does not mount: pass its own prefix in mounts too.`);
  }
  return Object.entries(mounts).map(([name, prefix]) => ({
    name,
    folder: foldersOf(prefix, `mount '${name}'`),
    pages: packages.find((p) => p.name === name)?.pages ?? 'app',
    ...(Object.hasOwn(placements, name) ? { placement: placementOf(name, placements[name]!) } : {}),
  }));
}

function placementOf(name: string, { prefix, paths, except = [] }: NonNullable<RenderDocumentOptions['placements']>[string]): Mount['placement'] {
  const folder = foldersOf(prefix, `put pages of '${name}'`);
  for (const path of [...paths, ...except]) {
    const [first, ...segments] = path.split('/');
    if (first !== '' || segments.length === 0 || segments.some((segment) => refusedInPrefix(segment) || /^[[(]/.test(segment))) {
      throw new Error(
        `netjes: renderDocument cannot place '${path}' of '${name}': write a path as the package links to it, '/' and whole ` +
          "literal segments, as in '/people' or '/settings/theme'.",
      );
    }
  }
  return { folder, paths, except };
}

/** The files the server routes: the app's where they are, and a mounted package's under its prefix's folders. */
export function routedFiles(files: readonly string[], appDir: string, mounts: readonly Mount[]): RoutedFile[] {
  const sources = mounts.map((mount) => {
    const start = `${mount.name}/${mount.pages}/`;
    const pages = mount.placement ? pagesOf(files.filter((id) => id.startsWith(start)).map((id) => id.slice(start.length)), mount.placement) : [];
    return { mount, start, pages, nested: nestedPrefixes(mount, pages) };
  });
  const routed = files.flatMap((id): RoutedFile[] => {
    if (id.startsWith(`${appDir}/`)) return [{ id, path: id, source: 'app' }];
    const source = sources.find(({ start }) => id.startsWith(start));
    if (!source) return [];
    const { mount, start, pages, nested } = source;
    const below = id.slice(start.length);
    return prefixesOf(below, mount, pages, nested).map((prefix) => ({
      id,
      path: [appDir, prefix, nested?.outer === prefix ? inTheOuter(below, nested) : below].filter(Boolean).join('/'),
      source: mount.name,
    }));
  });
  return sources
    .sort((a, b) => ordinal(a.mount.name, b.mount.name))
    .reduce((all, { mount, nested }) => (nested ? withTheOthersFiles(all, appDir, mount.name, nested) : all), routed);
}

const split = (path: string) => path.split('/').filter(Boolean);
const urlFolders = (folders: readonly string[]) => folders.filter((folder) => !isGroup(folder));
const startsWith = (folders: readonly string[], start: readonly string[]) => start.every((folder, i) => folder === folders[i]);
/** How many folders `a` and `b` start with together. */
const shared = (a: readonly string[], b: readonly string[]) => {
  const end = a.findIndex((folder, i) => folder !== b[i]);
  return end < 0 ? a.length : end;
};

/** The folder that an id of a segment, or a path, stands for. */
export const folderOf = (id: string) => id.split('/').filter((folder) => folder !== APART).join('/');

/**
 * A package's two prefixes of which one's folder is inside the other's: the folders from the outer to the inner one, and
 * how many of those the package has around every page of the inner one, as folders of its own.
 */
type Nested = { outer: string; inner: string; way: string[]; around: number };

function nestedPrefixes({ folder: first, placement }: Mount, pages: ReturnType<typeof pagesOf>): Nested | undefined {
  if (!placement) return undefined;
  const second = placement.folder;
  const secondInside = startsWith(split(second), split(first));
  if (!secondInside && !startsWith(split(first), split(second))) return undefined;
  const [outer, inner] = secondInside ? [first, second] : [second, first];
  const way = split(inner).slice(split(outer).length);
  const there = pages.filter(({ placed }) => placed === secondInside);
  return there.length > 0 ? { outer, inner, way, around: Math.min(...there.map(({ folders }) => shared(way, folders))) } : undefined;
}

/** The folders of a file, or those above its slot. */
function foldersAbove(file: string): string[] {
  const folders = file.split('/').slice(0, -1);
  const slot = folders.findIndex(isSlot);
  return slot < 0 ? folders : folders.slice(0, slot);
}

/**
 * A package's file below its outer prefix: kept {@link APART} from the inner one's from the first folder on the way there
 * that is not around all its pages.
 */
function inTheOuter(file: string, { way, around }: Nested): string {
  const folders = foldersAbove(file);
  if (folders.length <= around || !startsWith(folders, way.slice(0, around + 1))) return file;
  return parted(file, around);
}

const parted = (path: string, at: number) => [...path.split('/').slice(0, at), APART, ...path.split('/').slice(at)].join('/');

/**
 * Adds the files of the app and of other packages to the folders a package has {@link APART}. A segment file wraps the pages
 * of both prefixes in its folder, so it is there twice. A page is there once, with the package's files whose folder is
 * nearest above it: the inner prefix's when both are as near, unless it replaces a page of the outer one.
 */
function withTheOthersFiles(files: RoutedFile[], appDir: string, name: string, { outer, inner, around }: Nested): RoutedFile[] {
  const below = (path: string) => path.slice(appDir.length + 1);
  const isApart = ({ path }: RoutedFile) => path.split('/').includes(APART);
  const own = files.filter(({ source }) => source === name);
  const apart = own.filter(isApart).map(({ path }) => below(folderOf(path)));
  if (apart.length === 0) return files;
  const at = split(outer).length + around;
  const nearest = (folders: readonly string[][], page: readonly string[]) => Math.max(0, ...folders.map((folder) => shared(folder, page)));
  const outerFolders = apart.map(foldersAbove);
  const innerFolders = [split(inner), ...own.filter((file) => !isApart(file)).map(({ path }) => foldersAbove(below(path))).filter((folders) => startsWith(folders, split(inner)))];
  const replaced = new Set(apart.flatMap((file) => pageFolders(file)?.join('/') ?? []));
  return files.flatMap((file) => {
    const path = below(file.path);
    const folders = foldersAbove(path);
    if (file.source === name || isApart(file) || nearest(outerFolders, folders) <= at) return [file];
    const there = { ...file, path: `${appDir}/${parted(path, at)}` };
    const page = pageFolders(path);
    if (!page) return [file, there];
    const byTheInner = startsWith(folders, split(inner)) ? nearest(innerFolders, folders) : 0;
    return [replaced.has(page.join('/')) || nearest(outerFolders, folders) > byTheInner ? there : file];
  });
}

/** The folders of a package's pages, and whether each page is at the second prefix. */
function pagesOf(files: readonly string[], placement: PlacedPaths): { folders: string[]; placed: boolean }[] {
  return files.flatMap((file) => {
    const folders = pageFolders(file);
    return folders ? [{ folders, placed: holds(urlFolders(folders), placement) }] : [];
  });
}

/** The folders of a file of a package that is a page; null for any other, and for a slot's page. */
function pageFolders(file: string): string[] | null {
  const folders = file.split('/');
  const name = folders.pop() ?? '';
  return PAGE_EXTENSION.test(name) && name.replace(PAGE_EXTENSION, '') === 'page' && !folders.some((f) => isSlot(f) || isPrivate(f)) ? folders : null;
}

/**
 * The prefixes a file of a package is under, as the server's route table places it: a page under the one that has its
 * path, and any other file under each that has a page in its folder or below. Where one prefix is inside the other, a file
 * around all the pages of the inner one is around them from its folder at the outer one.
 */
function prefixesOf(file: string, { folder: first, placement }: Mount, pages: ReturnType<typeof pagesOf>, nested: Nested | undefined): string[] {
  if (!placement) return [first];
  const second = placement.folder;
  const page = pageFolders(file);
  if (page) return [holds(urlFolders(page), placement) ? second : first];
  const folders = foldersAbove(file);
  const around = pages.filter((p) => startsWith(p.folders, folders));
  if (around.length === 0) return [holds(urlFolders(folders), placement) ? second : first];
  if (around.every((p) => p.placed === around[0]!.placed)) return [around[0]!.placed ? second : first];
  const isAroundTheInner = nested && folders.length <= nested.around && startsWith(nested.way, folders);
  return [first, second].filter((prefix) => !(isAroundTheInner && prefix === nested.inner));
}

/** The one of a file's places that `url` is below, the deepest when several are, and else the first. */
function placeFor(places: readonly RoutedFile[], url: string, appDir: string): RoutedFile | undefined {
  const segments = (url.split(/[?#]/, 1)[0] ?? '').split('/').filter(Boolean).map(comparable);
  const depth = ({ path }: RoutedFile) => {
    const folders = urlFolders(parse(path, appDir)?.folders ?? []);
    return folders.every((folder, i) => (folder.startsWith('[') ? folder.includes('...') || i < segments.length : folder.toLowerCase() === segments[i])) ? folders.length : -1;
  };
  return places.reduce<RoutedFile | undefined>((best, place) => (best && depth(best) >= depth(place) ? best : place), undefined);
}

/**
 * Each mount's URL for these route values, as the server sends it: the literal segments as written and each value
 * encoded as one segment, or null when a value is missing, a list, empty, `.` or `..`.
 */
export function mountUrls(mounts: readonly Pick<Mount, 'name' | 'folder'>[], params: Params): Record<string, string | null> {
  // As the server encodes a value (Uri.EscapeDataString), which encodeURIComponent leaves these five unencoded.
  const encode = (value: string) => encodeURIComponent(value).replace(/[!'()*]/g, (c) => `%${c.charCodeAt(0).toString(16).toUpperCase()}`);
  return Object.fromEntries(
    mounts.map((mount) => {
      const segments: string[] = [];
      for (const folder of mount.folder.split('/').filter((f) => f && !isGroup(f))) {
        const value = folder.startsWith('[') ? params[folder.slice(1, -1)] : folder;
        if (typeof value !== 'string' || value === '' || value === '.' || value === '..') return [mount.name, null];
        segments.push(folder.startsWith('[') ? encode(value) : value);
      }
      return [mount.name, `/${segments.join('/')}`];
    }),
  );
}

/** The second prefixes of the mounts that have one, each with its URL for these route values; none when no mount has. */
export function placementUrls(mounts: readonly Mount[], params: Params): { placements?: Record<string, Placement> } {
  const placed = mounts.flatMap(({ name, placement }) => (placement ? [{ name, ...placement }] : []));
  if (placed.length === 0) return {};
  const urls = mountUrls(placed, params);
  return {
    placements: Object.fromEntries(placed.map(({ name, paths, except }) => [name, { url: urls[name] ?? null, paths: [...paths], except: [...except] }])),
  };
}

/** A file in the app directory: the folders below the directory and the file's name without its extension; null for any other file. */
export function parse(file: string, appDir: string): { folders: string[]; name: string } | null {
  if (!file.startsWith(`${appDir}/`) || !PAGE_EXTENSION.test(file)) return null;
  const folders = file.slice(appDir.length + 1).split('/');
  const name = (folders.pop() ?? '').replace(PAGE_EXTENSION, '');
  return { folders, name };
}

type AppFiles = {
  /** Each folder's convention files by name, by its path below the app directory (`''` for the directory itself). */
  folders: Map<string, Map<string, RoutedFile>>;
  /** The folders with parallel route slots, each with the first of its slots. */
  slots: Map<string, string>;
  /** Each folder's segment files and slot pages, by id, for {@link segmentFolder}. */
  contents: Map<string, string[]>;
};

/** The convention files the server routes: none in private folders, and the slots that pages and defaults make. */
export function appFiles(files: readonly RoutedFile[], appDir: string): AppFiles {
  const folders = new Map<string, Map<string, RoutedFile>>();
  const slots = new Map<string, string>();
  const contents = new Map<string, string[]>();
  const hold = (folder: string, id: string) => contents.set(folder, [...(contents.get(folder) ?? []), id]);
  for (const file of [...files].sort((a, b) => ordinal(a.id, b.id))) {
    const parsed = parse(file.path, appDir);
    if (!parsed || parsed.folders.some(isPrivate)) continue;
    const slot = parsed.folders.findIndex(isSlot);
    if (slot >= 0) {
      const parent = parsed.folders.slice(0, slot).join('/');
      if (parsed.name === 'page' || parsed.name === 'default') {
        if (!slots.has(parent)) slots.set(parent, folderOf([appDir, ...parsed.folders.slice(0, slot + 1)].join('/')));
        hold(parent, file.id);
      }
      continue;
    }
    const folder = parsed.folders.join('/');
    let conventions = folders.get(folder);
    if (!conventions) folders.set(folder, (conventions = new Map()));
    const other = conventions.get(parsed.name);
    // As the server, which refuses two sources' segment files in one folder.
    if (other && other.source !== file.source && parsed.name !== 'page') {
      throw new Error(`netjes: renderDocument has two ${parsed.name} files for ${folderOf([appDir, folder].filter(Boolean).join('/'))}: ${other.id} and ${file.id}.`);
    }
    if (!other) conventions.set(parsed.name, file);
    if (SEGMENT_FILES.includes(parsed.name)) hold(folder, file.id);
  }
  return { folders, slots, contents };
}

/** A folder a package has {@link APART} is the folder itself where the same files are in both: a layout of the app's. */
function segmentFolder(folder: string, { contents }: AppFiles): string {
  const itself = folderOf(folder);
  return String(contents.get(itself) ?? []) === String(contents.get(folder) ?? []) ? itself : folder;
}

/**
 * How many URL segments a layout's folders cover for these route values, as the server counts them: one per folder,
 * none for a route group, and a catch-all as many as its value has.
 */
function urlDepth(folders: readonly string[], params: Params): number {
  let depth = 0;
  for (const folder of folders.filter((name) => !isGroup(name))) {
    if (!folder.startsWith('[...') && !folder.startsWith('[[...')) {
      depth++;
      continue;
    }
    const value = params[folder.replace(/^[[\]]+|[[\]]+$/g, '').slice(3)];
    depth += (Array.isArray(value) ? value.join('/') : (value ?? '')).split('/').filter(Boolean).length;
  }
  return depth;
}

function slotError(page: string, where: string, slot: string): Error {
  return new Error(
    `netjes: renderDocument cannot render ${page}, which ${where} the parallel route slot ${slot}: the server chooses what a slot renders.`,
  );
}

/**
 * The folders above `folders` and the folder itself that are segments, outermost first, as the server sends them:
 * each folder with a segment file, its layout's props from `layouts` and, for a layout, the URL depth it covers.
 */
export function segmentsFor(page: string, app: AppFiles, folders: readonly string[], appDir: string, options: DocumentOptions): SegmentRef[] {
  const segments: SegmentRef[] = [];
  for (let end = 0; end <= folders.length; end++) {
    const path = folders.slice(0, end);
    const folder = path.join('/');
    const slot = app.slots.get(folder);
    if (slot) throw slotError(page, 'renders under', slot);
    const conventions = app.folders.get(folder);
    if (!conventions || !SEGMENT_FILES.some((name) => conventions.has(name))) continue;
    const segment: SegmentRef = { id: folder ? `${appDir}/${segmentFolder(folder, app)}` : appDir };
    for (const name of ['layout', 'template', 'loading', 'error'] as const) {
      const file = conventions.get(name)?.id;
      if (file) segment[name] = file;
    }
    if (segment.layout) {
      if (options.layouts && Object.hasOwn(options.layouts, segment.layout)) segment.props = options.layouts[segment.layout];
      segment.depth = urlDepth(path, options.params ?? {});
    }
    segments.push(segment);
  }
  return segments;
}

/** Every file renderDocument could render from these: the pages and the boundary files, in ordinal order. */
function renderable(files: readonly RoutedFile[], appDir: string): string[] {
  return files
    .filter((file) => {
      const parsed = parse(file.path, appDir);
      if (!parsed || parsed.folders.some((folder) => isPrivate(folder) || isSlot(folder))) return false;
      return parsed.name === 'page' || (BOUNDARIES.has(parsed.name) && (parsed.name !== 'global-error' || isRootGlobalError(file, parsed)));
    })
    .map(({ id }) => id)
    .filter((id, i, ids) => ids.indexOf(id) === i)
    .sort(ordinal);
}

/** The folders of the prefixes whose URL does not say them: those with a group or a parameter. */
function patternFolders(prefixes: readonly { name: string; folder: string }[]): Record<string, string> {
  return Object.fromEntries(
    prefixes.filter(({ folder }) => folder.split('/').some((f) => isGroup(f) || f.startsWith('['))).map(({ name, folder }) => [name, folder]),
  );
}

/** The global error page is the app's own, in the app directory itself; the server refuses one in a package. */
const isRootGlobalError = (file: RoutedFile, parsed: { folders: string[] }) => file.source === 'app' && parsed.folders.length === 0;

/**
 * The payload the server sends with the document of `page`, a file of the pages map named without its leading slash,
 * for the values in `options`: the route, kind, status and segments by the server's rules, and a build with no
 * stylesheets or scripts. The files of the page packages `options.mounts` names go under their prefixes, with their
 * pages folders from `packages`. Throws for a file it cannot render: one not in `files`, a layout, a page in a private
 * folder or under a parallel route slot, or a file of a package it does not mount.
 */
export function documentPayload(
  page: string,
  options: DocumentOptions,
  files: readonly string[],
  appDir: string,
  packages: readonly { name: string; pages: string }[] = [],
): InitialPayload {
  const paths = files.map((file) => file.replace(/^\//, ''));
  const mounts = mountsOf(options, packages);
  const routed = routedFiles(paths, appDir, mounts);
  if (!paths.includes(page)) {
    const hint = page.startsWith('/') && paths.includes(page.slice(1))
      ? `; name the file without the leading slash: ${page.slice(1)}.`
      : `. The files it can render are ${list(renderable(routed, appDir))}.`;
    throw new Error(`netjes: renderDocument has no ${page} in the pages map${hint}`);
  }
  const file = placeFor(routed.filter((routedFile) => routedFile.id === page), options.url ?? '/', appDir);
  const parsed = file && parse(file.path, appDir);
  if (!parsed) {
    const unmounted = packages.find((p) => page.startsWith(`${p.name}/`))?.name;
    throw new Error(
      unmounted
        ? `netjes: renderDocument cannot render ${page}, a file of the page package '${unmounted}', which it does not mount: ` +
            `pass its prefix as MapPagePackage takes it, as in mounts: { '${unmounted}': '/help' }.`
        : `netjes: renderDocument cannot render ${page}, which is not in the app's directory, ${appDir}, or in a mounted page package's pages.`,
    );
  }
  if (parsed.folders.some(isPrivate)) throw new Error(`netjes: renderDocument cannot render ${page}: a private folder is not routed.`);
  const slot = parsed.folders.findIndex(isSlot);
  if (slot >= 0) throw slotError(page, 'is in', [appDir, ...parsed.folders.slice(0, slot + 1)].join('/'));
  const boundary = BOUNDARIES.get(parsed.name);
  if ((parsed.name !== 'page' && !boundary) || (parsed.name === 'global-error' && !isRootGlobalError(file, parsed))) {
    throw new Error(
      `netjes: renderDocument renders a page or a not-found, error, forbidden, unauthorized or global-error file, not ${page}.`,
    );
  }

  // The global error page renders without any layout, the others inside the segments down to their own folder.
  const segments = parsed.name === 'global-error' ? [] : segmentsFor(page, appFiles(routed, appDir), parsed.folders, appDir, options);
  for (const file of Object.keys(options.layouts ?? {})) {
    if (!segments.some((segment) => segment.layout === file)) {
      const layouts = segments.flatMap((segment) => (segment.layout ? [segment.layout] : []));
      throw new Error(
        `netjes: renderDocument has props for ${file}, which is not a layout of ${page}. ` +
          (layouts.length > 0 ? `Its layouts are ${list(layouts)}.` : 'It has no layouts.'),
      );
    }
  }
  // An error boundary renders in place of the pages below its folder, so it is not wrapped in itself.
  for (const segment of segments) if (segment.error === page) delete segment.error;

  return {
    kind: 'page',
    route: parsed.name === 'page' ? `/${parsed.folders.filter((folder) => !isGroup(folder)).join('/')}` : null,
    page,
    ...(boundary ? { pageKind: boundary.kind } : {}),
    segments,
    props: options.props ?? {},
    params: options.params ?? {},
    shared: options.shared ?? null,
    status: options.status ?? boundary?.status ?? 200,
    url: options.url ?? '/',
    version: 'test',
    ...(mounts.length > 0 ? { mounts: mountUrls(mounts, options.params ?? {}) } : {}),
    ...placementUrls(mounts, options.params ?? {}),
    document: {
      ...(mounts.length ? { mountFolders: patternFolders(mounts) } : {}),
      ...(mounts.some((m) => m.placement) ? { placementFolders: patternFolders(mounts.flatMap(({ name, placement }) => (placement ? [{ name, folder: placement.folder }] : []))) } : {}),
      lang: options.lang ?? 'en',
      assets: { stylesheets: [], modulePreloads: [], scripts: [] },
      errorPage: null,
      ...(options.publicConfig ? { publicConfig: options.publicConfig } : {}),
      ...(options.nonce ? { nonce: options.nonce } : {}),
      ...(options.head ? { head: options.head } : {}),
      ...(options.siteUrl ? { siteUrl: options.siteUrl } : {}),
    },
  };
}
