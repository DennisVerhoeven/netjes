/**
 * The pages a package has at a second prefix, as `MapPagePackage` takes them: those at and below `paths`, but not those at
 * and below `except`, which stay under the mount. Where both hold a path, the longest decides.
 */
export type PlacedPaths = { paths: readonly string[]; except: readonly string[] };

/**
 * A segment as routing compares it: decoded where it can be, as the server decodes a path, which leaves `%2F` as it is
 * (so `a%2Fb` and `a%252Fb` hold the same value), in any case.
 */
export function comparable(segment: string): string {
  try {
    return decodeURIComponent(segment.replace(/%2F/gi, '%252F')).toLowerCase();
  } catch {
    return segment.toLowerCase();
  }
}

/** Whether `href`, a link below the package's mount, is below the second prefix: `PagePackagePlacement.Covers` in C#. */
export function covers(href: string, placed: PlacedPaths): boolean {
  return holds((href.split(/[?#]/, 1)[0] ?? '').split('/').filter(Boolean).map(comparable), placed);
}

/** {@link covers} for the folders of a file, without route groups. */
export function holds(segments: readonly string[], { paths, except }: PlacedPaths): boolean {
  return depthIn(paths, segments) > depthIn(except, segments);
}

/** How many segments the longest of `paths` that holds `segments` has; 0 when none does. */
function depthIn(paths: readonly string[], segments: readonly string[]): number {
  let depth = 0;
  for (const path of paths) {
    const parts = path.split('/').slice(1);
    if (parts.length > depth && parts.every((part, i) => part.toLowerCase() === segments[i]?.toLowerCase())) depth = parts.length;
  }
  return depth;
}
