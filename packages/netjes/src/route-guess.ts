import type { PagePayload, Params, SegmentRef } from './payload.ts';
import { appFiles, isGroup, isPrivate, isSlot, mountUrls, parse, placementUrls, routedFiles, segmentsFor } from './segments.ts';

type Context = Partial<Pick<PagePayload, 'basePath' | 'locale' | 'localeAlternates' | 'mounts' | 'placements'>> & {
  appDir?: string;
  localeParameter?: string;
  /** Accepted language prefixes when the first (default) language can omit its prefix. */
  unprefixedLocales?: string[];
  mountFolders?: Record<string, string>;
  placementFolders?: Record<string, string>;
  packages?: readonly { name: string; pages?: string }[];
};

function compile(files: readonly string[], context: Context) {
  const root = context.appDir ?? 'app';
  const folderOf = (folders: Record<string, string> | undefined, name: string, url: string | null) =>
    folders && Object.hasOwn(folders, name) ? folders[name] : url?.slice(1);
  const mounts = Object.entries(context.mounts ?? {}).flatMap(([name, url]) => {
    const folder = folderOf(context.mountFolders, name, url);
    const placed = context.placements && Object.hasOwn(context.placements, name) ? context.placements[name] : undefined;
    const second = placed && folderOf(context.placementFolders, name, placed.url);
    if (folder === undefined || (placed && second === undefined)) return [];
    return [{
      name, folder, pages: context.packages?.find(p => p.name === name)?.pages ?? 'app',
      ...(placed && second !== undefined ? { placement: { folder: second, paths: placed.paths, except: placed.except } } : {}),
    }];
  });
  const routed = routedFiles(files.map(f => f.replace(/^\//, '')), root, mounts);
  const app = appFiles(routed, root);
  const routes = routed.flatMap(({ id, path, source }) => {
    const parsed = parse(path, root);
    if (!parsed || parsed.name !== 'page' || parsed.folders.some(f => isPrivate(f) || isSlot(f) || f.startsWith('(.)'))) return [];
    const parts = parsed.folders.filter(f => !isGroup(f));
    const rank = parts.map(p => p.startsWith('[[...') ? '1' : p.startsWith('[...') ? '2' : p.startsWith('[') ? '3' : '5').join('') + '4';
    return [{ page: id, own: source === 'app', parts, rank, segments: segmentsFor(id, { ...app, slots: new Map() }, parsed.folders, root, {}) }];
  }).sort((a,b) => a.rank < b.rank ? 1 : a.rank > b.rank ? -1 : Number(b.own) - Number(a.own));
  return { routes, mounts };
}

const cache = new WeakMap<readonly string[], { key: string; compiled: ReturnType<typeof compile> }>();

export function guessSegments(url: URL, files: readonly string[], context: Context):
  { page: string; segments: SegmentRef[] } & Pick<PagePayload, 'mounts' | 'placements'> | undefined {
  const base = context.basePath ?? '';
  // Older documents give only URLs. A missing group could hide a shared layout.
  if ((context.mounts && !context.mountFolders) || (context.placements && !context.placementFolders)) return;
  if (url.origin !== location.origin || (base && url.pathname !== base && !url.pathname.startsWith(base + '/'))) return;
  try {
    const pathname = url.pathname.slice(base.length);
    // The server routes an empty segment and an escaped slash as they stand. Splitting and decoding would lose both.
    if (/\/\/|%2f/i.test(pathname)) return;
    const path = pathname.split('/').filter(Boolean).map(decodeURIComponent);
    const key = JSON.stringify([context.appDir, context.mounts, context.mountFolders, context.placements, context.placementFolders, context.packages]);
    let index = cache.get(files);
    if (index?.key !== key) {
      index = { key, compiled: compile(files, context) };
      cache.set(files, index);
    }
    const { routes, mounts } = index.compiled;
    // The server ignores case in the parameter's name and in a culture, which it then spells as configured.
    const isLanguage = (part?: string) => part?.toLowerCase() === `[${context.localeParameter ?? 'lang'}]`.toLowerCase();
    const sameCase = (value: string, names: readonly string[]) => names.find(n => n.toLowerCase() === value.toLowerCase());
    const unprefixed = context.unprefixedLocales && !sameCase(path[0] ?? '', context.unprefixedLocales);
    // The winner of routing, null when two routes tie. An app starts with a page of its own beside a package's only to replace it.
    const match = () => {
      let winner;
      for (const route of routes) {
        if (winner && (winner.rank !== route.rank || winner.own !== route.own)) break;
        const { parts } = route;
        const last = parts.at(-1);
        const min = parts.length - (last?.startsWith('[[...') ? 1 : 0);
        if (path.length < min || (path.length > parts.length && !last?.includes('[...'))) continue;
        if (!parts.every((part,i) => part.startsWith('[') || part.toLowerCase() === path[i]?.toLowerCase())) continue;
        if (winner) return null;
        winner = route;
      }
      return winner;
    };
    let winner = match();
    if (winner === null) return;
    // As the server does: an address that no page outside the language folder owns is asked again with the default language in front.
    const localized = unprefixed && (!winner || isLanguage(winner.parts[0]));
    if (localized) {
      path.unshift(context.unprefixedLocales![0]!);
      winner = match();
      if (!winner || !isLanguage(winner.parts[0])) return;
    }
    if (!winner || !mounts.length) return winner;
    const locales = context.unprefixedLocales ?? [context.locale ?? '', ...Object.keys(context.localeAlternates ?? {})];
    const params: Params = {};
    winner.parts.forEach((part, i) => {
      if (part.startsWith('[') && !part.includes('...')) params[part.slice(1, -1).toLowerCase()] = isLanguage(part) ? sameCase(path[i]!, locales) ?? path[i]! : path[i]!;
    });
    const at = (folder: string) => folder.split('/').filter(f => !isGroup(f)).map(f => f.startsWith('[') ? f.toLowerCase() : f)
      .filter((f, i) => !(localized && i === 0 && isLanguage(f))).join('/');
    const destination = mounts.map(m => ({ ...m, folder: at(m.folder), placement: m.placement && { ...m.placement, folder: at(m.placement.folder) } }));
    return { page: winner.page, segments: winner.segments, mounts: mountUrls(destination, params), ...placementUrls(destination, params) };
  } catch {
    // Invalid escapes or conflicting convention files cannot block navigation.
    return;
  }
}
