import type { PagePayload, Params, SegmentRef } from './payload.ts';
import { appFiles, isGroup, isPrivate, isSlot, mountUrls, parse, routedFiles, segmentsFor } from './segments.ts';

type Context = Partial<Pick<PagePayload, 'basePath' | 'locale' | 'localeAlternates' | 'mounts'>> & {
  appDir?: string;
  localeParameter?: string;
  mountFolders?: Record<string, string>;
  packages?: readonly { name: string; pages?: string }[];
};

function compile(files: readonly string[], context: Context) {
  const root = context.appDir ?? 'app';
  const mounts = Object.entries(context.mounts ?? {}).flatMap(([name, url]) => {
    const folder = context.mountFolders && Object.hasOwn(context.mountFolders, name)
      ? context.mountFolders[name] : url?.slice(1);
    return folder === undefined ? [] : [{ name, folder, pages: context.packages?.find(p => p.name === name)?.pages ?? 'app' }];
  });
  const routed = routedFiles(files.map(f => f.replace(/^\//, '')), root, mounts);
  const app = appFiles(routed, root);
  const routes = routed.flatMap(({ id, path }) => {
    const parsed = parse(path, root);
    if (!parsed || parsed.name !== 'page' || parsed.folders.some(f => isPrivate(f) || isSlot(f) || f.startsWith('(.)'))) return [];
    const parts = parsed.folders.filter(f => !isGroup(f));
    const rank = parts.map(p => p.startsWith('[[...') ? '1' : p.startsWith('[...') ? '2' : p.startsWith('[') ? '3' : '5').join('') + '4';
    return [{ page: id, parts, rank, segments: segmentsFor(id, { ...app, slots: new Map() }, parsed.folders, root, {}) }];
  }).sort((a,b) => a.rank < b.rank ? 1 : a.rank === b.rank ? 0 : -1);
  return { routes, mounts };
}

const cache = new WeakMap<readonly string[], { key: string; compiled: ReturnType<typeof compile> }>();

export function guessSegments(url: URL, files: readonly string[], context: Context):
  { page: string; segments: SegmentRef[]; mounts?: PagePayload['mounts'] } | undefined {
  const base = context.basePath ?? '';
  // Older documents give only URLs. A missing group could hide a shared layout.
  if (context.mounts && !context.mountFolders) return;
  if (url.origin !== location.origin || (base && url.pathname !== base && !url.pathname.startsWith(base + '/'))) return;
  try {
    const path = url.pathname.slice(base.length).split('/').filter(Boolean).map(decodeURIComponent);
    const key = JSON.stringify([context.appDir, context.mounts, context.mountFolders, context.packages]);
    let index = cache.get(files);
    if (index?.key !== key) {
      index = { key, compiled: compile(files, context) };
      cache.set(files, index);
    }
    const { routes, mounts } = index.compiled;
    const prefix = path[0];
    const language = `[${context.localeParameter ?? 'lang'}]`;
    if (prefix && (prefix === context.locale || Object.hasOwn(context.localeAlternates ?? {}, prefix))
        && !routes.some(route => route.parts[0] === language)) path.shift();
    // A group is part of the layout identity but not of the mount URL. A
    // default locale can also be absent from the URL, even on a locale switch.
    const unprefixed = context.locale && mounts.length && prefix !== context.locale &&
      !Object.hasOwn(context.localeAlternates ?? {}, prefix ?? '') && (
        Object.entries(context.localeAlternates ?? {}).some(([locale, url]) => url.split('/')[1] !== locale) ||
        mounts.some(({ name, folder }) => {
          const parts = folder.split('/').filter(f => !isGroup(f));
          return parts[0] === language && context.mounts?.[name]?.split('/').filter(Boolean).length === parts.length - 1;
        })
      );
    let winner;
    for (const route of routes) {
      if (winner && winner.rank !== route.rank) break;
      const parts = unprefixed && route.parts[0] === language ? route.parts.slice(1) : route.parts;
      const last = parts.at(-1);
      const min = parts.length - (last?.startsWith('[[...') ? 1 : 0);
      if (path.length < min || (path.length > parts.length && !last?.includes('[...'))) continue;
      if (!parts.every((part,i) => part.startsWith('[') || part.toLowerCase() === path[i]?.toLowerCase())) continue;
      if (winner) return;
      winner = parts === route.parts ? route : { ...route, parts };
    }
    if (!winner || !mounts.length) return winner;
    const params: Params = {};
    winner.parts.forEach((part, i) => {
      if (part.startsWith('[') && !part.includes('...')) params[part.slice(1, -1)] = path[i]!;
    });
    const destination = unprefixed ? mounts.map(m => ({
      ...m, folder: m.folder.split('/').filter(f => !isGroup(f)).filter((f, i) => i !== 0 || f !== language).join('/'),
    })) : mounts;
    return { page: winner.page, segments: winner.segments, mounts: mountUrls(destination, params) };
  } catch {
    // Invalid escapes or conflicting convention files cannot block navigation.
    return;
  }
}
