import type { PagePayload, SegmentRef } from './payload.ts';
import { appFiles, isGroup, isPrivate, isSlot, parse, routedFiles, segmentsFor } from './segments.ts';

type Context = Partial<Pick<PagePayload, 'basePath' | 'locale' | 'localeAlternates' | 'mounts'>> & {
  appDir?: string;
  packages?: readonly { name: string; pages?: string }[];
};

function compile(files: readonly string[], context: Context) {
  const root = context.appDir ?? 'app';
  const mounts = Object.entries(context.mounts ?? {}).flatMap(([name, url]) => url === null ? [] : [{
    name, folder: url.replace(/^\/+|\/+$/g, ''), pages: context.packages?.find(p => p.name === name)?.pages ?? 'app',
  }]);
  const routed = routedFiles(files.map(f => f.replace(/^\//, '')), root, mounts);
  const app = appFiles(routed, root);
  return routed.flatMap(({ id, path }) => {
    const parsed = parse(path, root);
    if (!parsed || parsed.name !== 'page' || parsed.folders.some(f => isPrivate(f) || isSlot(f) || f.startsWith('(.)'))) return [];
    const parts = parsed.folders.filter(f => !isGroup(f));
    const rank = parts.map(p => p.startsWith('[[...') ? '1' : p.startsWith('[...') ? '2' : p.startsWith('[') ? '3' : '5').join('') + '4';
    return [{ page: id, parts, rank, segments: segmentsFor(id, { ...app, slots: new Map() }, parsed.folders, root, {}) }];
  }).sort((a,b) => a.rank < b.rank ? 1 : a.rank === b.rank ? 0 : -1);
}

const cache = new WeakMap<readonly string[], { key: string; routes: ReturnType<typeof compile> }>();

export function guessSegments(url: URL, files: readonly string[], context: Context): { page: string; segments: SegmentRef[] } | undefined {
  const base = context.basePath ?? '';
  if (url.origin !== location.origin || (base && url.pathname !== base && !url.pathname.startsWith(base + '/'))) return;
  try {
    const path = url.pathname.slice(base.length).split('/').filter(Boolean).map(decodeURIComponent);
    const key = JSON.stringify([context.appDir, context.mounts, context.packages]);
    let index = cache.get(files);
    if (index?.key !== key) {
      index = { key, routes: compile(files, context) };
      cache.set(files, index);
    }
    const prefix = path[0];
    if (prefix && (prefix === context.locale || Object.hasOwn(context.localeAlternates ?? {}, prefix))
        && !index.routes.some(route => route.parts[0] === '[lang]')) path.shift();
    let winner;
    for (const route of index.routes) {
      if (winner && winner.rank !== route.rank) break;
      const last = route.parts.at(-1);
      const min = route.parts.length - (last?.startsWith('[[...') ? 1 : 0);
      if (path.length < min || (path.length > route.parts.length && !last?.includes('[...'))) continue;
      if (!route.parts.every((part,i) => part.startsWith('[') || part.toLowerCase() === path[i]?.toLowerCase())) continue;
      if (winner) return;
      winner = route;
    }
    return winner;
  } catch {
    // Invalid escapes or conflicting convention files cannot block navigation.
    return;
  }
}
