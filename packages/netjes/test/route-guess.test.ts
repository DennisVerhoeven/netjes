import { expect, it } from 'vitest';
import { cases } from './fixtures/segments/cases.json';
import { guessSegments } from '../src/route-guess.ts';

for (const c of cases) it(c.name, () => {
  const files = [...c.files, ...(c.packages ?? []).flatMap(p => p.files.map(f => p.name + '/app/' + f))];
  const result = guessSegments(new URL(c.url, location.href), files, { ...c, mounts: c.mounts });
  expect(result?.page).toBe(c.status === 200 ? c.page : undefined);
  if (result) expect(result.segments.map(s => s.loading).filter(Boolean)).toEqual(c.segments.flatMap(s => 'loading' in s ? [s.loading] : []));
});

it('declines ambiguous routes, slots, interceptions, missing mounts and other apps', () => {
  const url = new URL('/x', location.href);
  for (const files of [['app/[a]/page.tsx','app/[b]/page.tsx'], ['app/@modal/x/page.tsx'], ['app/(.)x/page.tsx'], ['pkg/app/x/page.tsx']])
    expect(guessSegments(url, files, { mounts: { pkg: null } })).toBeUndefined();
  expect(guessSegments(url, ['app/x/page.tsx'], { basePath:'/app' })).toBeUndefined();
  expect(guessSegments(new URL('https://outside.test/x'), ['app/x/page.tsx'], {})).toBeUndefined();
});

it('matches a default locale without a prefix and an alternate under a base path', () => {
  const files = ['app/x/page.tsx'];
  for (const path of ['/site/x','/site/nl/x'])
    expect(guessSegments(new URL(path, location.href), files, {basePath:'/site',locale:'en',localeAlternates:{en:'/x',nl:'/nl/x'}})?.page).toBe(files[0]);
});
